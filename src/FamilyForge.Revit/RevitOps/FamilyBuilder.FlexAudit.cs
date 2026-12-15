using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    public sealed partial class FamilyBuilder
    {
        private const double FlexToleranceMm = 0.5;
        private const int MaxFlexRows = 512;
        private bool _flexReportTruncated;

        private bool AddFlexRow(JObject row)
        {
            if (_rep.FlexChecks.Count < MaxFlexRows)
            {
                _rep.FlexChecks.Add(row);
                return true;
            }
            if (!_flexReportTruncated)
            {
                _flexReportTruncated = true;
                var message = $"Native flex reporting reached {MaxFlexRows} measurements. Remaining cases are unverified.";
                _rep.FlexChecks.Add(new JObject { ["type"] = "Remaining types", ["status"] = "unsupported", ["message"] = message });
                if (_spec.StrictParametric) _rep.Errors.Add(message);
                else _rep.Warnings.Add(message);
            }
            return false;
        }

        private void FlexFailure(string type, string sample, string message)
        {
            AddFlexRow(new JObject { ["type"] = type, ["sample"] = sample, ["status"] = "failed", ["message"] = message });
            if (_spec.StrictParametric) _rep.Errors.Add(message);
            else _rep.Warnings.Add(message);
        }

        private void MeasurePrimitiveType(TypeSpec type, string sample)
        {
            if (_flexReportTruncated) return;
            FamilySpec design = _beforeAutomaticDimensions ?? _spec;
            var resolver = new SpecResolver(design, type);
            using (var options = new Options { DetailLevel = ViewDetailLevel.Fine })
                foreach (var part in design.Solids)
                {
                    if (_flexReportTruncated) break;
                    var row = new JObject
                    {
                        ["type"] = type.Name, ["part"] = part.Id, ["sample"] = sample, ["toleranceMm"] = FlexToleranceMm,
                    };
                    string reason = null;
                    bool supported = part.Repeat == null && part.Rotate == null && !part.IsVoid &&
                        (part.Kind == SolidKinds.Box && part.Fillet == null ||
                         part.Kind == SolidKinds.Cylinder && part.InnerRadius == null ||
                         !_spec.StrictParametric && part.Kind == SolidKinds.Extrude && part.Thickness == null);
                    if (!supported)
                    {
                        row["status"] = "unsupported";
                        reason = "Native measurements are unavailable for this shape or placement.";
                    }
                    else
                    {
                        row["status"] = "failed";
                        try
                        {
                            var expected = resolver.Resolve(part);
                            var min = expected.Min.Zip(_templateOriginMm, (value, offset) => value + offset).ToArray();
                            var max = expected.Max.Zip(_templateOriginMm, (value, offset) => value + offset).ToArray();
                            row["expectedMinMm"] = new JArray(min);
                            row["expectedMaxMm"] = new JArray(max);
                            if (!_copyForms.TryGetValue(part.Id, out var forms) || forms.Count != 1 ||
                                !(forms[0] is Extrusion extrusion) || !extrusion.IsValidObject)
                                reason = "A single editable native extrusion could not be found for this part.";
                            else
                            {
                                var actual = MeasureExtrusion(extrusion, expected, options);
                                row["actualMinMm"] = new JArray(actual.min);
                                row["actualMaxMm"] = new JArray(actual.max);
                                if (WithinTolerance(min, actual.min) && WithinTolerance(max, actual.max))
                                {
                                    row["status"] = "passed";
                                    if (expected.Kind == SolidKinds.Extrude)
                                        row["message"] = "Overall bounds match. This does not verify the extrusion profile or attachment.";
                                }
                                else
                                    reason = $"Native position or dimensions differ from the specification by more than {FlexToleranceMm} mm.";
                            }
                        }
                        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                        catch (Exception e) { reason = $"Native measurement unavailable: {e.Message}"; }
                    }

                    if (reason != null)
                    {
                        row["message"] = reason;
                        if (_spec.StrictParametric)
                            _rep.Errors.Add($"Type '{type.Name}', part '{part.Id}': {reason}");
                    }
                    AddFlexRow(row);
                }
        }

        private static bool WithinTolerance(double[] expected, double[] actual) =>
            expected.Zip(actual, (a, b) => Math.Abs(a - b) <= FlexToleranceMm).All(match => match);

        private static IEnumerable<Solid> NativeSolids(GeometryElement geometry)
        {
            if (geometry == null) yield break;
            foreach (GeometryObject item in geometry)
            {
                if (item is Solid solid && solid.Faces.Size > 0 && solid.Volume > 1e-9) yield return solid;
                else if (item is GeometryInstance instance)
                    foreach (var child in NativeSolids(instance.GetInstanceGeometry())) yield return child;
            }
        }

        private static (double[] min, double[] max) MeasureExtrusion(Extrusion extrusion, ResolvedSolid expected, Options options)
        {
            var pieces = NativeSolids(extrusion.get_Geometry(options)).Take(2).ToArray();
            if (pieces.Length != 1)
                throw new InvalidOperationException("The extrusion does not contain exactly one measurable solid.");
            if (expected.Kind == SolidKinds.Extrude)
                return WorldBounds(pieces[0].GetBoundingBox());
            var faces = pieces[0].Faces.Cast<Face>().ToArray();
            var flats = faces.OfType<PlanarFace>().ToArray();
            var min = new double[3];
            var max = new double[3];
            if (expected.Kind == SolidKinds.Box)
            {
                if (flats.Length != faces.Length)
                    throw new InvalidOperationException("The native box has nonplanar faces.");
                for (int axis = 0; axis < 3; axis++)
                    (min[axis], max[axis]) = FaceExtents(flats, axis);
            }
            else
            {
                int axis = SpecResolver.AxisIndex(expected.Axis ?? "z");
                var curved = faces.OfType<CylindricalFace>().ToArray();
                if (curved.Length == 0 || curved.Length + flats.Length != faces.Length ||
                    curved.Any(f => !AxisNormal(f.Axis, axis)) || flats.Any(f => !AxisNormal(f.FaceNormal, axis)))
                    throw new InvalidOperationException("A straight cylindrical side and planar end faces could not be measured.");
                (min[axis], max[axis]) = FaceExtents(flats, axis);
                int[] cross = SpecResolver.OtherAxes(axis);
                foreach (int direction in cross)
                {
                    var side = curved[0];
                    if (curved.Any(f => Math.Abs(f.Origin[direction] - side.Origin[direction]) > 1e-6 ||
                                        Math.Abs(RadiusOf(f) - RadiusOf(side)) > 1e-6))
                        throw new InvalidOperationException("The native cylinder has inconsistent centres or radii.");
                    min[direction] = U.ToMm(side.Origin[direction] - RadiusOf(side));
                    max[direction] = U.ToMm(side.Origin[direction] + RadiusOf(side));
                }
            }
            return (min, max);
        }

        private static (double[] min, double[] max) WorldBounds(BoundingBoxXYZ bounds)
        {
            if (bounds == null) throw new InvalidOperationException("The native solid does not expose bounds.");
            var corners =
                from x in new[] { bounds.Min.X, bounds.Max.X }
                from y in new[] { bounds.Min.Y, bounds.Max.Y }
                from z in new[] { bounds.Min.Z, bounds.Max.Z }
                select bounds.Transform.OfPoint(new XYZ(x, y, z));
            var points = corners.ToArray();
            return (Enumerable.Range(0, 3).Select(axis => U.ToMm(points.Min(p => p[axis]))).ToArray(),
                Enumerable.Range(0, 3).Select(axis => U.ToMm(points.Max(p => p[axis]))).ToArray());
        }

        private static double RadiusOf(CylindricalFace face)
        {
            double radius = face.get_Radius(0).GetLength();
            if (Math.Abs(radius - face.get_Radius(1).GetLength()) > 1e-6)
                throw new InvalidOperationException("The native cylinder does not have a round section.");
            return radius;
        }

        private static bool AxisNormal(XYZ direction, int axis) =>
            Math.Abs(Math.Abs(direction.Normalize()[axis]) - 1) < 1e-7;

        private static (double min, double max) FaceExtents(IEnumerable<PlanarFace> faces, int axis)
        {
            var parallel = faces.Where(face => AxisNormal(face.FaceNormal, axis)).ToArray();
            if (!parallel.Any(face => face.FaceNormal[axis] < 0) || !parallel.Any(face => face.FaceNormal[axis] > 0))
                throw new InvalidOperationException("The native form has no pair of opposing planar faces.");
            return (U.ToMm(parallel.Min(face => face.Origin[axis])), U.ToMm(parallel.Max(face => face.Origin[axis])));
        }

        private void MeasureRangeSamples()
        {
            foreach (var sample in StrictParametric.RangeSamples(_beforeAutomaticDimensions ?? _spec))
            {
                if (_flexReportTruncated) break;
                using (var transaction = new Transaction(_doc, "FamilyForge flex QA"))
                {
                    QuietFailures.Attach(transaction);
                    try
                    {
                        if (transaction.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Revit did not start the measurement transaction.");
                        SetTypeValues(sample, first: false);
                        _doc.Regenerate();
                        MeasurePrimitiveType(sample, "range");
                    }
                    catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                    catch (Exception e) { FlexFailure(sample.Name, "range", $"Range sample '{sample.Name}' failed: {e.Message}"); }
                    finally
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded() &&
                            transaction.RollBack() != TransactionStatus.RolledBack)
                            throw new InvalidOperationException("Revit did not restore the original family values after flex QA.");
                    }
                }
            }
        }

        private void RequireMeasuredVariation()
        {
            foreach (var part in (_beforeAutomaticDimensions ?? _spec).Solids.Where(solid => !solid.IntentionalFixed))
            {
                var rows = _rep.FlexChecks.OfType<JObject>().Where(row => (string)row["part"] == part.Id &&
                    (string)row["status"] == "passed").ToArray();
                bool varies = rows.Length > 1 && rows.Skip(1).Any(row =>
                    !WithinTolerance(rows[0]["actualMinMm"].Values<double>().ToArray(), row["actualMinMm"].Values<double>().ToArray()) ||
                    !WithinTolerance(rows[0]["actualMaxMm"].Values<double>().ToArray(), row["actualMaxMm"].Values<double>().ToArray()));
                if (varies) continue;
                string message = $"Part '{part.Id}' has no measured native variation. Supply differing family types or valid parameter bounds.";
                _rep.Errors.Add(message);
                AddFlexRow(new JObject { ["type"] = "Variation", ["part"] = part.Id, ["status"] = "failed", ["message"] = message });
            }
        }
    }
}

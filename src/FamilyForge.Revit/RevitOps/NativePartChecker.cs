using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>Compares each resolved part with native solid geometry at the current test size.</summary>
    internal sealed class NativePartChecker
    {
        internal sealed class Part
        {
            public string Id, Group, Scope, Error;
            public bool Void, Hidden, Nested, ContainsRadialPatterns;
            public List<Solid> Solids = new List<Solid>();
        }

        private sealed class Shape
        {
            public Solid Solid;
            public double Volume;
            public XYZ Center;
            public bool? Visible, Void;

            public Shape(Solid solid, bool? visible = null, bool? isVoid = null)
            {
                Solid = solid;
                Volume = Math.Abs(solid.Volume);
                Center = solid.ComputeCentroid();
                Visible = visible;
                Void = isVoid;
            }
        }

        private sealed class Coverage
        {
            public int Passed, Failed, Unverified, Changes;
        }

        private readonly double _shortTolerance;
        private readonly double[] _origin;
        private readonly bool _cutVoids;
        private readonly Dictionary<string, Coverage> _coverage = new Dictionary<string, Coverage>(StringComparer.OrdinalIgnoreCase);

        public NativePartChecker(double shortTolerance, double[] origin, bool cutVoids)
        {
            _shortTolerance = shortTolerance;
            _origin = origin;
            _cutVoids = cutVoids;
        }

        public Dictionary<string, List<Part>> Resolve(FamilySpec spec)
        {
            var type = spec.Types[0];
            var resolver = new SpecResolver(spec, type);
            var parts = new List<Part>();
            foreach (var solid in spec.Solids)
            {
                try
                {
                    foreach (var copy in resolver.ResolveAll(solid))
                        parts.Add(Create(copy, solid.Id, "", !FamilyForge.Core.Spec.Visibility.IsOn(spec, type, solid.Visible)));
                }
                catch (Exception e) { parts.Add(new Part { Id = solid.Id, Group = solid.Id, Error = e.Message }); }
            }
            foreach (var nested in spec.Nested ?? new List<NestedSpec>())
            {
                try
                {
                    bool radial = nested.Spec?.Solids?.Any(s => s.Repeat?.IsCircular == true &&
                        !SpecResolver.TryNumber(s.Repeat.Count, out _)) == true;
                    var copies = Nested.ResolveAll(new FamilySpec { Nested = new List<NestedSpec> { nested } }, resolver);
                    foreach (var copy in copies)
                    {
                        string scope = copy.Id.Substring(0, copy.Id.IndexOf('/'));
                        var part = Create(copy, nested.Id, scope, copy.Hidden);
                        part.ContainsRadialPatterns = radial;
                        parts.Add(part);
                    }
                }
                catch (Exception e) { parts.Add(new Part { Id = nested.Id, Group = nested.Id, Error = e.Message, Nested = true }); }
            }

            if (_cutVoids)
            {
                foreach (var scope in parts.GroupBy(p => p.Scope))
                {
                    var voids = scope.Where(p => p.Void && p.Error == null).SelectMany(p => p.Solids).ToList();
                    foreach (var part in scope.Where(p => !p.Void && p.Error == null))
                    {
                        try
                        {
                            foreach (var cut in voids)
                                for (int i = part.Solids.Count - 1; i >= 0; i--)
                                {
                                    var solid = part.Solids[i];
                                    if (!BoxesOverlap(solid, cut)) continue;
                                    var result = BooleanOperationsUtils.ExecuteBooleanOperation(solid, cut, BooleanOperationsType.Difference);
                                    if (result == null || Math.Abs(result.Volume) <= 1e-12) part.Solids.RemoveAt(i);
                                    else part.Solids[i] = result;
                                }
                        }
                        catch (Exception e) { part.Error = "expected void cut could not be evaluated: " + e.Message; }
                    }
                }
            }
            return parts.GroupBy(p => p.Group, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        }

        private Part Create(ResolvedSolid resolved, string group, string scope, bool hidden)
        {
            var part = new Part { Id = resolved.Id, Group = group, Scope = scope, Void = resolved.IsVoid,
                Hidden = hidden && !resolved.IsVoid, Nested = resolved.Local != null };
            try
            {
                var local = resolved.Local ?? resolved;
                var solids = FamilyBuilder.ExpectedGeometry(local, _shortTolerance);
                Transform placement = Transform.CreateTranslation(U.P(_origin[0], _origin[1], _origin[2]));
                if (part.Nested)
                {
                    var at = resolved.NestAt;
                    placement = Transform.CreateTranslation(U.P(at[0] + _origin[0], at[1] + _origin[1], at[2] + _origin[2]));
                    if (Math.Abs(resolved.NestRotation) > 1e-9)
                        placement = placement.Multiply(Transform.CreateRotationAtPoint(XYZ.BasisZ, resolved.NestRotation * Math.PI / 180, XYZ.Zero));
                    if (resolved.NestRadialAxis >= 0 && Math.Abs(resolved.NestRadialDeg) > 1e-9)
                    {
                        placement = Transform.CreateTranslation(U.P(at[0] + _origin[0], at[1] + _origin[1], at[2] + _origin[2]))
                            .Multiply(Transform.CreateRotationAtPoint(U.Axis(resolved.NestRadialAxis), resolved.NestRadialDeg * Math.PI / 180, XYZ.Zero))
                            .Multiply(Transform.CreateRotationAtPoint(XYZ.BasisZ, resolved.NestRotation * Math.PI / 180, XYZ.Zero));
                    }
                }
                part.Solids = placement.IsIdentity ? solids : solids.Select(s => SolidUtils.CreateTransformed(s, placement)).ToList();
            }
            catch (Exception e) { part.Error = e.Message; }
            return part;
        }

        public void Check(string group, List<Part> parts, List<Element> elements, JArray previous, JArray expected,
            List<string> failures, List<string> unverified)
        {
            var native = new List<Shape>();
            bool unreadable = false;
            bool radialPatterns = parts.Any(p => p.ContainsRadialPatterns);
            foreach (var element in elements)
            {
                try
                {
                    bool? isVoid = element is GenericForm form ? (bool?)!form.IsSolid : null;
                    bool? visible = element is GenericForm ? (bool?)(element.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM)?.AsInteger() != 0) : null;
                    bool includeHidden = !(radialPatterns && element is FamilyInstance && !parts.Any(p => p.Hidden));
                    var shapes = element is GenericForm nativeForm && nativeForm.IsSolid
                        ? ReadPositiveForm(nativeForm, visible) : ReadSolids(element, includeHidden, visible, isVoid);
                    if (shapes.Count == 0) unreadable = true;
                    // A nested instance exposes the actual child solids. Its visible geometry also tells us which child parts are switched off.
                    if (element is FamilyInstance && parts.Any(p => p.Hidden))
                    {
                        var shown = ReadSolids(element, false, null, null);
                        foreach (var shape in shapes) shape.Visible = shown.Any(s => QuicklyMatches(shape, s));
                    }
                    native.AddRange(shapes);
                }
                catch { unreadable = true; }
            }

            bool unresolved = unreadable;
            var reportedMismatches = new HashSet<Shape>();
            foreach (var part in parts)
            {
                var oldItem = previous.FirstOrDefault(o => (string)o["id"] == part.Id);
                var newItem = expected.FirstOrDefault(o => (string)o["id"] == part.Id);
                bool changed = !JToken.DeepEquals(oldItem, newItem);
                var coverage = CoverageFor(part.Id, changed);
                string label = $"part '{part.Id}'";
                if (part.Error != null)
                {
                    unverified.Add($"{label} (expected shape: {part.Error})");
                    coverage.Unverified++;
                    unresolved = true;
                    continue;
                }
                if (part.Void && part.Nested)
                {
                    // The host exposes the cut result of a nested family, but does not expose its internal cutters.
                    unverified.Add(label + " (nested void; its cut result is checked on the associated solids)");
                    coverage.Unverified++;
                    continue;
                }
                try
                {
                    var wanted = part.Solids.Where(s => Math.Abs(s.Volume) > 1e-12).Select(s => new Shape(s)).ToList();
                    var candidates = native.Where(s => part.Void ? s.Void == true : s.Void != true)
                        .OrderBy(s => s.Visible.HasValue && s.Visible.Value == part.Hidden).ToList();
                    if (wanted.Count == 0 && parts.Count == 1 && candidates.Count > 0)
                    {
                        failures.Add($"{label} should be completely cut away at this size, but native geometry remains.");
                        coverage.Failed++;
                        continue;
                    }
                    var matches = MatchPieces(wanted, candidates, out bool uncertain);
                    if (matches == null && wanted.Count > 1)
                    {
                        var combined = Union(wanted);
                        if (combined != null) matches = MatchPieces(new List<Shape> { combined }, candidates, out uncertain);
                    }
                    if (matches == null && wanted.Count == 1)
                        matches = MatchSplitSolid(wanted[0], candidates, out uncertain);

                    if (matches == null)
                    {
                        if (unreadable || (part.Hidden && part.Nested))
                        {
                            unverified.Add(label + " (native solid geometry unavailable)");
                            coverage.Unverified++;
                            unresolved = true;
                        }
                        else
                        {
                            var nearest = wanted.Count == 0 ? null : candidates.OrderBy(s => s.Center.DistanceTo(wanted[0].Center)).FirstOrDefault();
                            string actual = nearest == null ? "no matching native solid" : "nearest native solid " + Describe(nearest);
                            if (nearest != null) reportedMismatches.Add(nearest);
                            failures.Add($"{label} does not match the resolved shape at this size. Expected " +
                                (wanted.Count == 0 ? "no solid" : Describe(wanted[0])) + $"; {actual}.");
                            coverage.Failed++;
                        }
                        continue;
                    }

                    foreach (var match in matches) native.Remove(match);
                    bool visibilityError = !part.Void && matches.Any(m => m.Visible.HasValue && m.Visible.Value == part.Hidden);
                    if (visibilityError)
                    {
                        failures.Add($"{label} has incorrect visibility at this size.");
                        coverage.Failed++;
                    }
                    else if (uncertain || (part.Hidden && matches.Any(m => !m.Visible.HasValue)))
                    {
                        unverified.Add(label + " (shape or visibility could not be fully measured)");
                        coverage.Unverified++;
                    }
                    else coverage.Passed++;
                }
                catch (Exception e)
                {
                    unverified.Add($"{label} (native comparison: {e.Message})");
                    coverage.Unverified++;
                    unresolved = true;
                }
            }
            if (radialPatterns) native.RemoveAll(s => s.Visible == false);
            var extra = native.Where(s => !reportedMismatches.Contains(s)).ToList();
            if (extra.Count > 0 && !unresolved)
                failures.Add($"Part group '{group}' contains {extra.Count} unmatched native solid(s) at this size, including {Describe(extra[0])}.");
            else if (unreadable && parts.Count == 0) unverified.Add($"part group '{group}' (native geometry unavailable)");
        }

        private Coverage CoverageFor(string id, bool changed)
        {
            if (!_coverage.TryGetValue(id, out var value)) _coverage[id] = value = new Coverage();
            if (changed) value.Changes++;
            return value;
        }

        public void RecordSymbol(string id, bool changed, bool? passed)
        {
            var coverage = CoverageFor(id, changed);
            if (passed == true) coverage.Passed++;
            else if (passed == false) coverage.Failed++;
            else coverage.Unverified++;
        }

        public void AddReport(BuildReport report)
        {
            foreach (var kv in _coverage.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                var c = kv.Value;
                report.FlexPartChecks.Add($"{kv.Key}: {c.Passed} passed, {c.Failed} failed, {c.Unverified} unverified; {c.Changes} expected shape or visibility changes.");
                if (c.Changes == 0 && c.Passed + c.Failed + c.Unverified > 1) report.FlexFixedParts.Add(kv.Key);
                if (c.Unverified > 0) report.FlexUnverifiedParts.Add(kv.Key);
            }
        }

        private static List<Shape> ReadSolids(Element element, bool includeHidden, bool? visible, bool? isVoid)
        {
            var result = new List<Shape>();
            void Read(GeometryElement geometry)
            {
                if (geometry == null) return;
                foreach (var obj in geometry)
                {
                    if (obj is GeometryInstance instance) Read(instance.GetInstanceGeometry());
                    else if (obj is Solid solid && solid.Faces.Size > 0 && Math.Abs(solid.Volume) > 1e-12)
                        result.Add(new Shape(solid, visible, isVoid));
                }
            }
            Read(element.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = includeHidden }));
            return result;
        }

        private static List<Shape> ReadPositiveForm(GenericForm form, bool? visible)
        {
            // A Revit GeomCombination exposes the actual cut result. Asking its individual member for hidden geometry
            // returns the uncut input solid, even after a successful Cut Geometry operation.
            var combinations = form.Combinations.Cast<GeomCombination>().Where(c => c.IsValidObject).ToList();
            if (combinations.Count > 0)
            {
                var result = new List<Shape>();
                foreach (var combination in combinations)
                {
                    var cut = ReadSolids(combination, true, visible, false);
                    int positiveMembers = combination.AllMembers.Cast<CombinableElement>().OfType<GenericForm>().Count(member => member.IsSolid);
                    if (positiveMembers <= 1) result.AddRange(cut);
                    else
                    {
                        // A shared combination can contain several solid parts. Intersect the cut result with the
                        // original member so each part is still verified independently.
                        var original = ReadSolids(form, true, visible, false);
                        foreach (var member in original)
                            foreach (var shape in cut.Where(s => BoxesOverlap(s.Solid, member.Solid)))
                            {
                                var piece = BooleanOperationsUtils.ExecuteBooleanOperation(shape.Solid, member.Solid, BooleanOperationsType.Intersect);
                                if (piece != null && Math.Abs(piece.Volume) > 1e-12) result.Add(new Shape(piece, visible, false));
                            }
                    }
                }
                return result;
            }
            if (visible != false)
            {
                var shown = ReadSolids(form, false, visible, false);
                if (shown.Count > 0) return shown;
            }
            return ReadSolids(form, true, visible, false);
        }

        private const double CubicFeetToMm3 = 304.8 * 304.8 * 304.8;
        private static double VolumeTolerance(double volume) => SolidMatchTolerance.VolumeTolerance(volume * CubicFeetToMm3) / CubicFeetToMm3;

        private static bool QuicklyMatches(Shape expected, Shape actual) =>
            SolidMatchTolerance.SummaryMatches(expected.Volume * CubicFeetToMm3, actual.Volume * CubicFeetToMm3,
                U.ToMm(expected.Center.DistanceTo(actual.Center)));

        private static bool? Matches(Shape expected, Shape actual)
        {
            if (!QuicklyMatches(expected, actual)) return false;
            try
            {
                var intersection = BooleanOperationsUtils.ExecuteBooleanOperation(expected.Solid, actual.Solid, BooleanOperationsType.Intersect);
                double common = intersection == null ? 0 : Math.Abs(intersection.Volume);
                double e = expected.Volume * CubicFeetToMm3, a = actual.Volume * CubicFeetToMm3, overlap = common * CubicFeetToMm3;
                if (SolidMatchTolerance.IntersectionMatches(e, a, overlap, false)) return true;
                if (SolidMatchTolerance.IntersectionMatches(e, a, overlap, true) && BoundsMatch(expected.Solid, actual.Solid)) return true;
            }
            catch
            {
                // Coincident curved faces can make the Boolean kernel fail. Check the actual surfaces below.
            }
            try
            {
                bool? forward = BoundaryMatches(expected.Solid, actual.Solid);
                if (forward == false) return false;
                bool? reverse = BoundaryMatches(actual.Solid, expected.Solid);
                if (reverse == false) return false;
                return forward == true && reverse == true ? (bool?)true : null;
            }
            catch { return null; }
        }

        private static bool BoundsMatch(Solid expected, Solid actual)
        {
            var e = MeshBounds(expected); var a = MeshBounds(actual);
            double tolerance = U.Mm(SolidMatchTolerance.PositionMm);
            return Math.Abs(e.Min.X - a.Min.X) <= tolerance && Math.Abs(e.Max.X - a.Max.X) <= tolerance &&
                Math.Abs(e.Min.Y - a.Min.Y) <= tolerance && Math.Abs(e.Max.Y - a.Max.Y) <= tolerance &&
                Math.Abs(e.Min.Z - a.Min.Z) <= tolerance && Math.Abs(e.Max.Z - a.Max.Z) <= tolerance;
        }

        private static bool? BoundaryMatches(Solid source, Solid target)
        {
            var faces = target.Faces.Cast<Face>().ToList();
            var edges = target.Edges.Cast<Edge>().Select(edge => edge.AsCurve()).ToList();
            double tolerance = U.Mm(SolidMatchTolerance.PositionMm);
            bool uncertain = false, sampled = false;
            bool CheckPoint(XYZ point)
            {
                sampled = true;
                bool measured = false, projectionFailed = false;
                foreach (var face in faces)
                {
                    try
                    {
                        var hit = face.Project(point);
                        if (hit == null) continue;
                        measured = true;
                        if (hit.XYZPoint.DistanceTo(point) <= tolerance) return true;
                    }
                    catch { projectionFailed = true; }
                }
                foreach (var edge in edges)
                {
                    try
                    {
                        double distance = edge.Distance(point);
                        measured = true;
                        if (distance <= tolerance) return true;
                    }
                    catch { projectionFailed = true; }
                }
                // A failed projection is missing evidence, rather than proof that a surface is far away.
                if (!measured || projectionFailed) { uncertain = true; return true; }
                return false;
            }
            foreach (Face face in source.Faces)
            {
                // Sample points on the analytical face, including irregular trimmed faces. Mesh vertices may
                // be approximations of a curved surface, so project them back to the source face first.
                bool faceSampled = false;
                var points = face.Triangulate().Vertices;
                int stride = Math.Max(1, points.Count / 32);
                for (int i = 0; i < points.Count; i += stride)
                {
                    IntersectionResult hit;
                    try { hit = face.Project(points[i]); }
                    catch { continue; }
                    if (hit == null) continue;
                    faceSampled = true;
                    if (!CheckPoint(hit.XYZPoint)) return false;
                }
                var bounds = face.GetBoundingBox();
                foreach (double u in new[] { 0.25, 0.5, 0.75 })
                    foreach (double v in new[] { 0.25, 0.5, 0.75 })
                    {
                        var uv = new UV(bounds.Min.U + u * (bounds.Max.U - bounds.Min.U), bounds.Min.V + v * (bounds.Max.V - bounds.Min.V));
                        if (!face.IsInside(uv)) continue;
                        faceSampled = true;
                        if (!CheckPoint(face.Evaluate(uv))) return false;
                    }
                if (!faceSampled) uncertain = true;
            }
            // Exact edge samples supplement face samples at holes, thin details and curved seams.
            foreach (Edge edge in source.Edges)
            {
                var curve = edge.AsCurve();
                if (!curve.IsBound) { uncertain = true; continue; }
                foreach (double t in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
                    if (!CheckPoint(curve.Evaluate(t, true))) return false;
            }
            return sampled && !uncertain ? (bool?)true : null;
        }

        private static List<Shape> MatchPieces(List<Shape> wanted, List<Shape> available, out bool uncertain)
        {
            uncertain = false;
            var candidates = available.ToList();
            var result = new List<Shape>();
            foreach (var piece in wanted)
            {
                Shape match = null, possible = null;
                foreach (var candidate in candidates.Where(c => QuicklyMatches(piece, c)))
                {
                    var same = Matches(piece, candidate);
                    if (same == true) { match = candidate; break; }
                    if (!same.HasValue) possible = candidate;
                }
                if (match == null) { match = possible; uncertain |= possible != null; }
                if (match == null) return null;
                candidates.Remove(match);
                result.Add(match);
            }
            return result;
        }

        private static Shape Union(List<Shape> pieces)
        {
            try
            {
                var solid = pieces[0].Solid;
                foreach (var piece in pieces.Skip(1)) solid = BooleanOperationsUtils.ExecuteBooleanOperation(solid, piece.Solid, BooleanOperationsType.Union);
                return new Shape(solid);
            }
            catch { return null; }
        }

        private static List<Shape> MatchSplitSolid(Shape wanted, List<Shape> candidates, out bool uncertain)
        {
            uncertain = false;
            if (candidates.Count < 2) return null;
            var contained = new List<Shape>();
            foreach (var actual in candidates.Where(c => c.Volume < wanted.Volume && BoxesOverlap(c.Solid, wanted.Solid)))
            {
                try
                {
                    var common = BooleanOperationsUtils.ExecuteBooleanOperation(actual.Solid, wanted.Solid, BooleanOperationsType.Intersect);
                    if (common != null && actual.Volume - Math.Abs(common.Volume) <= VolumeTolerance(actual.Volume)) contained.Add(actual);
                }
                catch { }
            }
            if (contained.Count < 2 || Math.Abs(contained.Sum(s => s.Volume) - wanted.Volume) > VolumeTolerance(wanted.Volume)) return null;
            var combined = Union(contained);
            if (combined == null) return null;
            bool? same = Matches(wanted, combined);
            uncertain = !same.HasValue;
            return same == false ? null : contained;
        }

        private static (XYZ Min, XYZ Max) Box(Solid solid)
        {
            var box = solid.GetBoundingBox();
            var points = new List<XYZ>();
            foreach (double x in new[] { box.Min.X, box.Max.X })
                foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    foreach (double z in new[] { box.Min.Z, box.Max.Z }) points.Add(box.Transform.OfPoint(new XYZ(x, y, z)));
            return (new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)), new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        }

        private static bool BoxesOverlap(Solid a, Solid b)
        {
            var x = Box(a); var y = Box(b);
            return x.Min.X < y.Max.X && x.Max.X > y.Min.X && x.Min.Y < y.Max.Y && x.Max.Y > y.Min.Y && x.Min.Z < y.Max.Z && x.Max.Z > y.Min.Z;
        }

        private static (XYZ Min, XYZ Max) MeshBounds(Solid solid)
        {
            var points = solid.Faces.Cast<Face>().SelectMany(face => face.Triangulate().Vertices).ToList();
            return (new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
                new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        }

        private static string Describe(Shape shape)
        {
            string size = "";
            try
            {
                var (min, max) = MeshBounds(shape.Solid);
                size = $"{U.ToMm(max.X - min.X):0.##} × {U.ToMm(max.Y - min.Y):0.##} × {U.ToMm(max.Z - min.Z):0.##} mm, ";
            }
            catch { }
            return $"{size}centre ({U.ToMm(shape.Center.X):0.##}, {U.ToMm(shape.Center.Y):0.##}, {U.ToMm(shape.Center.Z):0.##}) mm, volume {shape.Volume * CubicFeetToMm3:0.##} mm³";
        }
    }
}

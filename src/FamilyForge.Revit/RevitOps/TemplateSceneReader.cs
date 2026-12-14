using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>Reads transient family documents on Revit's API thread. Only JSON leaves the reader.</summary>
    internal sealed class TemplateSceneReader
    {
        internal const int Schema = 1;
        private const int MaxElementsPerLayer = 100;
        private const int MaxFaces = 120;
        private const int MaxCurvePoints = 256;
        private const int MaxTriangles = 12000;
        private const int MaxTracePoints = 16000;
        private const double NativeTolerance = 1e-6;

        private readonly Document _document;
        private readonly XYZ _origin;
        private readonly CancellationToken _cancellation;
        private readonly List<string> _notes = new List<string>();
        private readonly List<Plane> _originPlanes = new List<Plane>();
        private readonly JArray _hostFaces = new JArray();
        private int _triangles;
        private int _tracePoints;

        private TemplateSceneReader(Document document, XYZ origin, CancellationToken cancellation)
        {
            _document = document;
            _origin = origin;
            _cancellation = cancellation;
        }

        internal static JObject Read(Document doc, TemplateMetadata metadata, XYZ buildOrigin, CancellationToken cancellation) =>
            new TemplateSceneReader(doc, buildOrigin, cancellation).ReadScene(metadata);

        private JObject ReadScene(TemplateMetadata metadata)
        {
            _cancellation.ThrowIfCancellationRequested();
            var hosts = new JArray();
            var references = new JArray();
            var openings = new JArray();
            var dimensions = new JArray();
            var parameters = new JArray();
            var controls = new JArray();

            bool hosted = metadata.Placement == "wall based" || metadata.Placement == "ceiling based" ||
                metadata.Placement == "floor based" || metadata.Placement == "roof based" ||
                metadata.Placement == "face based" || metadata.Placement == "curtain panel";
            ReadLayer(Elements<HostObject>(), "host geometry", host => ReadHost(host, hosts));

            ReadLayer(Elements<ReferencePlane>(), "reference planes", rp => ReadReferencePlane(rp, references));
            if (metadata.Placement == "face based" && hosts.Count == 0)
                ReadItem("face template reference solid", () => ReadFaceTemplateSubstrate(hosts));
            if (hosted && hosts.Count == 0)
                Note("Revit did not expose identifiable host geometry for this template. Host geometry is unavailable.");

            ReadLayer(Elements<CurveElement>().OfType<ModelCurve>().Where(c => c.IsReferenceLine), "reference lines",
                curve => ReadReferenceLine(curve, references));
            ReadLayer(Elements<SketchPlane>(), "sketch work planes", sketch => ReadSketchPlane(sketch, references));
            if (references.Count > 0)
                Note("Reference planes use display extents on the native plane. Reference lines are tessellated from the native curve.");

            var levels = new List<Level>();
            ReadLayer(Elements<Level>(), "levels", level =>
            {
                ReadLevel(level, references);
                levels.Add(level);
            });

            ReadLayer(Elements<Opening>(), "openings", opening => ReadOpening(opening, openings));
            if (openings.Count == 0 && (metadata.BuiltInCategory == "OST_Doors" || metadata.BuiltInCategory == "OST_Windows"))
                Note("Revit did not expose an opening boundary for the template. Opening or cutting behavior is unverified.");

            ReadLayer(Elements<Dimension>().Where(d => !(d is SpotDimension)), "dimensions",
                dimension => ReadDimension(dimension, dimensions));
            ReadItem("family parameters", () => ReadParameters(parameters));
            ReadLayer(Elements<Control>(), "placement controls", control => ReadControl(control, controls));

            var result = new JObject
            {
                ["schema"] = Schema,
                ["units"] = "mm",
                ["origin"] = new JArray(0, 0, 0),
                ["originInDocumentMm"] = PointMm(_origin),
                ["host"] = hosts,
                ["hostFaces"] = _hostFaces,
                ["references"] = references,
                ["openings"] = openings,
                ["dimensions"] = dimensions,
                ["parameters"] = parameters,
                ["controls"] = controls
            };
            XYZ nativeOrigin = null;
            ReadItem("insertion origin", () => nativeOrigin = NativeInsertionOrigin(levels));
            if (nativeOrigin != null) result["insertionOrigin"] = Point(nativeOrigin);
            else Note("Revit did not expose an unambiguous native insertion point. The origin marker shows the FamilyForge build origin.");
            result["notes"] = new JArray(_notes);
            _cancellation.ThrowIfCancellationRequested();
            return result;
        }

        private IEnumerable<T> Elements<T>() where T : Element
        {
            using (var elements = new FilteredElementCollector(_document).OfClass(typeof(T)).WhereElementIsNotElementType())
                foreach (T item in elements)
                {
                    _cancellation.ThrowIfCancellationRequested();
                    yield return item;
                }
        }

        private void ReadLayer<T>(IEnumerable<T> items, string label, Action<T> read)
        {
            ReadItem(label, () =>
            {
                foreach (var item in Bounded(items, label))
                    ReadItem(label, () => read(item));
            });
        }

        private IEnumerable<T> Bounded<T>(IEnumerable<T> items, string label)
        {
            using (var it = items.GetEnumerator())
            {
                int count = 0;
                while (it.MoveNext())
                {
                    _cancellation.ThrowIfCancellationRequested();
                    if (count == MaxElementsPerLayer)
                    {
                        Note($"The {label} layer reached its inspection limit of {MaxElementsPerLayer} elements.");
                        yield break;
                    }
                    count++;
                    yield return it.Current;
                }
            }
        }

        private void ReadItem(string layer, Action action)
        {
            _cancellation.ThrowIfCancellationRequested();
            try { action(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { Note($"Some {layer} could not be read from this Revit template."); }
            catch (InvalidOperationException) { Note($"Some {layer} could not be read from this Revit template."); }
            catch (ArgumentException) { Note($"Some {layer} could not be read from this Revit template."); }
        }

        private void Note(string note)
        {
            if (!_notes.Contains(note)) _notes.Add(note);
        }

        private void ReadHost(HostObject host, JArray hosts)
        {
            var triangles = new JArray();
            string id = Id(host);
            using (var options = new Options { DetailLevel = ViewDetailLevel.Fine })
                ReadGeometry(host.get_Geometry(options), id, triangles, 0);
            if (triangles.Count == 0) return;

            var entry = new JObject { ["id"] = id, ["label"] = Label(host), ["triangles"] = triangles };
            ReadItem("host thickness parameters", () =>
            {
                double? thickness = HostThickness(host);
                if (thickness.HasValue && Finite(thickness.Value) && thickness.Value > 0) entry["thicknessMm"] = Mm(thickness.Value);
            });
            hosts.Add(entry);
        }

        private void ReadFaceTemplateSubstrate(JArray hosts)
        {
            // Stock face templates may expose their reference block as anonymous native extrusion geometry.
            // Require a single candidate and a solid ending on the same horizontal defines-origin datum.
            var candidates = Elements<GenericForm>().OfType<Extrusion>()
                .Where(form => form.IsSolid && form.Category == null).Take(2).ToList();
            if (candidates.Count != 1) return;
            var placement = _originPlanes.Where(p => Math.Abs(p.Normal.Z) > 1 - NativeTolerance).Take(2).ToList();
            if (placement.Count != 1) return;

            var substrate = candidates[0];
            using (var options = new Options { DetailLevel = ViewDetailLevel.Fine })
            {
                var geometry = substrate.get_Geometry(options);
                if (geometry == null) return;
                var solids = geometry.OfType<Solid>().Where(s => s.Faces.Size > 0).Take(2).ToList();
                if (solids.Count != 1 || !TrySubstrateThickness(solids[0], placement[0], out double thickness)) return;

                var triangles = new JArray();
                string id = Id(substrate);
                ReadGeometry(geometry, id, triangles, 0);
                if (triangles.Count == 0) return;
                hosts.Add(new JObject
                {
                    ["id"] = id,
                    ["label"] = "Native face template reference solid",
                    ["source"] = "native-template-reference-solid",
                    ["triangles"] = triangles,
                    ["thicknessMm"] = Mm(thickness)
                });
                Note("The face template's native reference solid is shown. Faces encountered when placing a family in a project can differ.");
            }
        }

        private static bool TrySubstrateThickness(Solid solid, Plane placement, out double thickness)
        {
            thickness = 0;
            var bounds = solid.GetBoundingBox();
            if (bounds == null || !Finite(bounds.Min) || !Finite(bounds.Max)) return false;
            var offsets = new List<double>(8);
            for (int i = 0; i < 8; i++)
            {
                var corner = new XYZ(
                    (i & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                    (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                    (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
                offsets.Add((bounds.Transform.OfPoint(corner) - placement.Origin).DotProduct(placement.Normal));
            }
            if (offsets.Any(n => !Finite(n))) return false;
            double low = offsets.Min(), high = offsets.Max();
            thickness = high - low;
            if (thickness <= U.Mm(1) || Math.Min(Math.Abs(low), Math.Abs(high)) > NativeTolerance) return false;
            return solid.Faces.Cast<Face>().OfType<PlanarFace>().Any(face =>
                Math.Abs(face.FaceNormal.DotProduct(placement.Normal)) > 1 - NativeTolerance &&
                Math.Abs((face.Origin - placement.Origin).DotProduct(placement.Normal)) < NativeTolerance &&
                face.Area > NativeTolerance);
        }

        private double? HostThickness(HostObject host)
        {
            if (host is Wall wall) return wall.Width;
            BuiltInParameter parameter;
            if (host is Ceiling) parameter = BuiltInParameter.CEILING_THICKNESS_PARAM;
            else if (host is Floor) parameter = BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM;
            else if (host is RoofBase) parameter = BuiltInParameter.ROOF_ATTR_THICKNESS_PARAM;
            else return null;
            var value = host.get_Parameter(parameter);
            if (value == null || !value.HasValue)
                value = _document.GetElement(host.GetTypeId())?.get_Parameter(parameter);
            return value?.StorageType == StorageType.Double && value.HasValue ? (double?)value.AsDouble() : null;
        }

        private void ReadGeometry(GeometryElement geometry, string hostId, JArray triangles, int depth)
        {
            if (geometry == null) return;
            if (depth > 8)
            {
                Note("Nested host geometry exceeded the inspection depth.");
                return;
            }
            foreach (var item in geometry)
            {
                _cancellation.ThrowIfCancellationRequested();
                if (_triangles == MaxTriangles)
                {
                    Note($"Host mesh inspection stopped at {MaxTriangles} triangles.");
                    return;
                }
                if (item is Solid solid)
                {
                    foreach (Face face in solid.Faces)
                    {
                        _cancellation.ThrowIfCancellationRequested();
                        if (_triangles == MaxTriangles) break;
                        ReadItem("host mesh faces", () => AddMesh(face.Triangulate(), triangles));
                        if (face is PlanarFace planar)
                            ReadItem("host face boundaries", () => AddHostFace(hostId, planar));
                    }
                }
                else if (item is Mesh mesh) AddMesh(mesh, triangles);
                else if (item is GeometryInstance instance) ReadGeometry(instance.GetInstanceGeometry(), hostId, triangles, depth + 1);
            }
        }

        private void AddMesh(Mesh mesh, JArray triangles)
        {
            if (mesh == null) return;
            for (int i = 0; i < mesh.NumTriangles; i++)
            {
                _cancellation.ThrowIfCancellationRequested();
                if (_triangles == MaxTriangles)
                {
                    Note($"Host mesh inspection stopped at {MaxTriangles} triangles.");
                    return;
                }
                MeshTriangle triangle = mesh.get_Triangle(i);
                XYZ a = triangle.get_Vertex(0), b = triangle.get_Vertex(1), c = triangle.get_Vertex(2);
                if (!Finite(a) || !Finite(b) || !Finite(c)) continue;
                AddVertex(a, triangles);
                AddVertex(b, triangles);
                AddVertex(c, triangles);
                _triangles++;
            }
        }

        private void AddVertex(XYZ docPoint, JArray output)
        {
            var p = docPoint - _origin;
            output.Add(Mm(p.X));
            output.Add(Mm(p.Y));
            output.Add(Mm(p.Z));
        }

        private void AddHostFace(string hostId, PlanarFace face)
        {
            if (_hostFaces.Count == MaxFaces)
            {
                Note($"Host face boundary inspection stopped at {MaxFaces} faces.");
                return;
            }
            var loops = face.GetEdgesAsCurveLoops();
            if (loops.Count != 1) return; // Do not offer an incomplete face polygon across an opening.
            var points = new List<XYZ>();
            foreach (Curve edge in loops[0])
            {
                _cancellation.ThrowIfCancellationRequested();
                if (!edge.IsBound) return;
                var vertices = edge.Tessellate();
                if (points.Count + vertices.Count > MaxCurvePoints)
                {
                    Note("A host face boundary exceeded the tessellation limit.");
                    return;
                }
                foreach (var p in vertices)
                    if (points.Count == 0 || points[points.Count - 1].DistanceTo(p) > NativeTolerance)
                        points.Add(p);
            }
            if (points.Count < 3 || points.Any(p => !Finite(p)) || !Finite(face.FaceNormal)) return;
            var path = Points(points);
            if (path.Count < 3) return;
            _hostFaces.Add(new JObject
            {
                ["id"] = $"{hostId}:face:{_hostFaces.Count}",
                ["hostId"] = hostId,
                ["label"] = "Planar host face",
                ["points"] = path,
                ["normal"] = Vector(face.FaceNormal)
            });
        }

        private void ReadReferencePlane(ReferencePlane reference, JArray output)
        {
            Plane plane = reference.GetPlane();
            var definesOrigin = reference.get_Parameter(BuiltInParameter.DATUM_PLANE_DEFINES_ORIGIN);
            bool origin = definesOrigin?.StorageType == StorageType.Integer && definesOrigin.AsInteger() != 0;
            if (origin) _originPlanes.Add(plane);

            var entry = Trace(reference, "plane", PlaneOutline(reference.BubbleEnd, reference.FreeEnd, plane.Normal));
            entry["normal"] = Vector(plane.Normal);
            entry["definesOrigin"] = origin;
            output.Add(entry);
        }

        private void ReadReferenceLine(ModelCurve reference, JArray output)
        {
            var entry = Trace(reference, "line", CurvePoints(reference.GeometryCurve));
            if (reference.SketchPlane != null) entry["workPlaneId"] = Id(reference.SketchPlane);
            output.Add(entry);
        }

        private void ReadSketchPlane(SketchPlane sketch, JArray output)
        {
            Plane plane = sketch.GetPlane();
            var tangent = plane.XVec * U.Mm(500);
            var entry = Trace(sketch, "plane", PlaneOutline(plane.Origin - tangent, plane.Origin + tangent, plane.Normal));
            entry["normal"] = Vector(plane.Normal);
            entry["workPlane"] = true;
            output.Add(entry);
        }

        private void ReadLevel(Level level, JArray output)
        {
            double elevation = level.ProjectElevation;
            var center = new XYZ(_origin.X, _origin.Y, elevation);
            var halfSpan = XYZ.BasisX * U.Mm(500);
            var entry = Trace(level, "level", new[] { center - halfSpan, center + halfSpan });
            entry["elevationMm"] = Mm(elevation - _origin.Z);
            output.Add(entry);
        }

        private static IEnumerable<XYZ> PlaneOutline(XYZ start, XYZ end, XYZ normal)
        {
            var span = end - start;
            if (span.GetLength() <= NativeTolerance) return Array.Empty<XYZ>();
            double halfDepth = Math.Max(U.Mm(150), Math.Min(U.Mm(2000), span.GetLength() / 4));
            var side = normal.CrossProduct(span).Normalize() * halfDepth;
            return new[] { start - side, end - side, end + side, start + side, start - side };
        }

        private XYZ NativeInsertionOrigin(IReadOnlyList<Level> levels)
        {
            if (_originPlanes.Count == 2 && !_originPlanes.Any(p => Math.Abs(p.Normal.Z) > NativeTolerance))
            {
                var atOrigin = levels.Where(l => Math.Abs(l.ProjectElevation) < NativeTolerance).Take(2).ToList();
                var level = levels.Count == 1 ? levels[0] : atOrigin.Count == 1 ? atOrigin[0] : null;
                if (level != null) _originPlanes.Add(Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.BasisZ * level.ProjectElevation));
            }
            if (_originPlanes.Count < 3) return null;

            var a = _originPlanes[0];
            var b = _originPlanes.FirstOrDefault(p => a.Normal.CrossProduct(p.Normal).GetLength() > NativeTolerance);
            if (b == null) return null;
            var ab = a.Normal.CrossProduct(b.Normal);
            var c = _originPlanes.FirstOrDefault(p => Math.Abs(ab.DotProduct(p.Normal)) > NativeTolerance);
            if (c == null) return null;

            var numerator = b.Normal.CrossProduct(c.Normal) * a.Normal.DotProduct(a.Origin) +
                            c.Normal.CrossProduct(a.Normal) * b.Normal.DotProduct(b.Origin) +
                            ab * c.Normal.DotProduct(c.Origin);
            var intersection = numerator / ab.DotProduct(c.Normal);
            return Finite(intersection) && _originPlanes.All(p => Math.Abs((intersection - p.Origin).DotProduct(p.Normal)) < NativeTolerance)
                ? intersection : null;
        }

        private void ReadOpening(Opening opening, JArray output)
        {
            if (opening.IsRectBoundary)
            {
                // The API provides just the two defining corners of a rectangular opening.
                var corners = opening.BoundaryRect;
                if (corners?.Count == 2 && opening.Host is Wall wall && Math.Abs(wall.Orientation.Z) < NativeTolerance)
                {
                    XYZ a = corners[0], b = corners[1];
                    var c = new XYZ(b.X, b.Y, a.Z);
                    var d = new XYZ(a.X, a.Y, b.Z);
                    if (a.DistanceTo(c) > NativeTolerance && a.DistanceTo(d) > NativeTolerance)
                    {
                        AddOpeningTrace(output, Trace(opening, "opening", new[] { a, c, b, d, a }));
                        return;
                    }
                }
                Note("A rectangular opening exposes only opposite corners. Its full boundary is unavailable.");
                return;
            }

            int index = 0;
            var boundary = opening.BoundaryCurves;
            if (boundary == null)
            {
                Note("Revit did not expose the boundary curves of an opening.");
                return;
            }
            foreach (Curve curve in boundary)
            {
                _cancellation.ThrowIfCancellationRequested();
                if (index == MaxElementsPerLayer)
                {
                    Note("An opening reached its boundary curve inspection limit.");
                    break;
                }
                var entry = Trace(opening, "opening", CurvePoints(curve));
                entry["id"] = $"{Id(opening)}:{index++}";
                if (!AddOpeningTrace(output, entry)) break;
            }
        }

        private bool AddOpeningTrace(JArray output, JObject entry)
        {
            if (output.Count == MaxElementsPerLayer)
            {
                Note("The opening layer reached its boundary curve inspection limit.");
                return false;
            }
            if (((JArray)entry["points"]).Count > 1) output.Add(entry);
            return true;
        }

        private void ReadDimension(Dimension dimension, JArray output)
        {
            var nativeShape = dimension.DimensionShape;
            string shape = nativeShape.ToString();
            var entry = Trace(dimension, "dimension", CurvePoints(dimension.Curve));
            entry["shape"] = shape;
            if (nativeShape == DimensionShape.Unknown)
            {
                entry["label"] = "Reference constraint";
                output.Add(entry);
                return;
            }
            entry["label"] = shape;
            ReadItem("dimension labels", () => entry["label"] = Text(dimension.FamilyLabel?.Definition?.Name ?? shape));
            entry["text"] = Text(dimension.ValueString);
            if (dimension.Value is double value && Finite(value))
            {
                if (nativeShape == DimensionShape.Angular) entry["valueDegrees"] = Math.Round(value * 180 / Math.PI, 5);
                else if (shape == "Linear" || shape == "Radial" || shape == "Diameter" || shape == "ArcLength") entry["valueMm"] = Mm(value);
            }
            if (dimension.NumberOfSegments > 1)
            {
                entry["text"] = dimension.AreSegmentsEqual
                    ? "EQ"
                    : Text(string.Join(" / ", dimension.Segments.Cast<DimensionSegment>().Take(16).Select(s => Text(s.ValueString))));
            }
            output.Add(entry);
        }

        private void ReadParameters(JArray output)
        {
            var manager = _document.FamilyManager;
            var current = manager.CurrentType;
            foreach (var parameter in Bounded(manager.GetParameters(), "family parameters"))
            {
                ReadItem("family parameters", () =>
                {
                    string text = parameter.StorageType == StorageType.String
                        ? current?.AsString(parameter)
                        : current?.AsValueString(parameter);
                    output.Add(new JObject
                    {
                        ["id"] = U.IdValue(parameter.Id).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["label"] = Text(parameter.Definition.Name),
                        ["text"] = Text(text),
                        ["readOnly"] = parameter.IsReadOnly || parameter.IsDeterminedByFormula
                    });
                });
            }
        }

        private void ReadControl(Control control, JArray output)
        {
            output.Add(new JObject
            {
                ["id"] = Id(control),
                ["label"] = control.Shape.ToString(),
                ["point"] = Finite(control.Origin) ? Point(control.Origin) : null,
                ["view"] = Text(control.View?.Name)
            });
        }

        private IEnumerable<XYZ> CurvePoints(Curve curve)
        {
            if (curve == null || !curve.IsBound) return Array.Empty<XYZ>();
            var points = curve.Tessellate();
            if (points.Count <= MaxCurvePoints) return points;
            Note("A native curve exceeded the tessellation limit. Its full outline is unavailable.");
            return Array.Empty<XYZ>();
        }

        private JObject Trace(Element element, string kind, IEnumerable<XYZ> points) => new JObject
        {
            ["id"] = Id(element),
            ["label"] = Label(element),
            ["kind"] = kind,
            ["points"] = Points(points)
        };

        private JArray Points(IEnumerable<XYZ> points)
        {
            var valid = points.Where(Finite).ToList();
            if (_tracePoints + valid.Count > MaxTracePoints)
            {
                Note($"Template outlines reached their inspection limit of {MaxTracePoints} vertices.");
                return new JArray();
            }
            _tracePoints += valid.Count;
            return new JArray(valid.Select(Point));
        }

        private JArray Point(XYZ point) => PointMm(point - _origin);
        private static JArray PointMm(XYZ p) => new JArray(Mm(p.X), Mm(p.Y), Mm(p.Z));
        private static JArray Vector(XYZ p) => new JArray(p.X, p.Y, p.Z);
        private static double Mm(double feet) => Math.Round(U.ToMm(feet), 5);
        private static string Id(Element element) => U.IdValue(element.Id).ToString(System.Globalization.CultureInfo.InvariantCulture);
        private static string Label(Element element) => Text(string.IsNullOrWhiteSpace(element.Name) ? element.GetType().Name : element.Name);
        private static string Text(string value) => value?.Length > 512 ? value.Substring(0, 512) : value;
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static bool Finite(XYZ value) => value != null && Finite(value.X) && Finite(value.Y) && Finite(value.Z);
}
}

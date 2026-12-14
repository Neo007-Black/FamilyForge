using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public static partial class SpecEdits
    {
        private const double EditContactTolerance = 0.001; // mm, the two spec positions must agree
        private const double PossibleContact = 0.5;      // mm, the native builder's face tolerance

        /// <summary>Apply a local Review edit to a copy, or reject the entire operation.</summary>
        public static FamilySpec ApplyGeometryEdit(FamilySpec spec, JObject edit)
        {
            if (spec == null || edit == null) throw new FormatException("A design and a geometry edit are required.");
            try { return EditGeometry(spec, edit); }
            catch (Exception e) when (e is ArgumentException || e is ArithmeticException ||
                                      e is JsonException || e is InvalidOperationException)
            {
                throw new FormatException($"The geometry edit could not be applied: {e.Message}", e);
            }
        }

        private static FamilySpec EditGeometry(FamilySpec spec, JObject edit)
        {
            if (spec.EditExisting || TwoD.Is2D(spec))
                throw new FormatException("Direct geometry edits are available for new 3D family designs.");

            var work = spec.Clone();
            RequireValid(work);
            string action = EditText(edit["action"], "action");
            if (action != "move" && action != "resize" && action != "rotate" && action != "alignLock")
                throw new FormatException("Choose Move, Resize, Rotate, or Align and lock.");
            var parts = GeometryParts(work, edit["parts"]);
            var selected = new HashSet<string>(parts.Select(part => part.Id), StringComparer.OrdinalIgnoreCase);
            int axis = action == "move" ? -1 : EditAxis(edit["axis"]);
            int face = action == "resize" || action == "alignLock" ? EditFace(edit["face"]) : -1;
            var shift = action == "move" ? EditOffset(edit["offset"]) : new double[3];
            double delta = action == "resize" ? ReadEditNumber(edit["delta"], "delta") : 0;
            double angle = action == "rotate" ? ReadEditNumber(edit["angle"], "angle") : 0;
            if (action == "rotate" && Math.Abs(angle) != 90 && Math.Abs(angle) != 180)
                throw new FormatException("Rotate supports 90° or 180° turns in either direction.");

            var typeStates = CreateEditStates(work, selected);
            var attachments = ConnectorAttachments(work, typeStates);
            string plane = action == "alignLock" ? EditPlane(work, edit["plane"], axis) : null;
            if (plane != null && work.Mode != SpecModes.Parametric)
                throw new FormatException("Align and lock requires Parametric mode.");
            CheckPlacementDependencies(work, typeStates, selected);

            var offsets = new Dictionary<(string plane, int axis, double shift), string>();
            foreach (var part in parts)
            {
                if (action == "rotate")
                {
                    RotateBox(part, axis, angle, attachments);
                    continue;
                }

                var bounds = BoxBounds(part);
                if (action == "move")
                {
                    for (int k = 0; k < 3; k++)
                        for (int f = 0; f < 2; f++)
                            SetOffsetBound(work, part, k, f, shift[k], offsets);
                }
                else if (action == "resize")
                    SetOffsetBound(work, part, axis, face, delta, offsets);
                else
                {
                    var old = bounds[axis][face];
                    if (old.Type == JTokenType.String && Same((string)old, plane)) continue;
                    if (!Angles.IsPlainNumber(old))
                        throw new FormatException($"'{part.Id}' already has a driven face. Move or resize it to preserve its constraint.");
                    bounds[axis][face] = new JValue(plane);
                    FollowAlignedFace(work, attachments, part.Id, axis, face, old, plane);
                }
            }
            if (action == "move" || action == "resize")
                FollowOffsetFaces(work, attachments, shift, axis, face, delta, offsets);

            RequireValid(work);
            var updated = CreateEditStates(work, selected);
            CheckPlacementDependencies(work, updated, selected);
            CheckConnectorContinuity(work, attachments, ConnectorAttachments(work, updated));

            if (work.Mode == SpecModes.Parametric && (action == "move" || action == "resize"))
                VerifyNativeExpressionLocks(work, parts, action, axis, face, shift, delta);
            return work;
        }

        private static void RequireValid(FamilySpec copy)
        {
            var validation = SpecValidator.Validate(copy);
            if (!validation.Ok) throw new FormatException(string.Join("\n", validation.Errors.Take(4)));
        }

        private static string EditText(JToken token, string name)
        {
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token) || ((string)token).Length > 256)
                throw new FormatException($"Geometry edit needs a valid '{name}'.");
            return ((string)token).Trim();
        }

        private static double ReadEditNumber(JToken token, string name)
        {
            if (token?.Type != JTokenType.Integer && token?.Type != JTokenType.Float)
                throw new FormatException($"Geometry edit '{name}' must be a number.");
            double value = token.Value<double>();
            if (!(Math.Abs(value) <= 1000000))
                throw new FormatException($"Geometry edit '{name}' is outside the supported range.");
            return value;
        }

        private static double[] EditOffset(JToken token)
        {
            if (!(token is JArray offsets) || offsets.Count != 3)
                throw new FormatException("Move needs three numeric offsets in millimetres.");
            return offsets.Select(value => ReadEditNumber(value, "offset")).ToArray();
        }

        private static int EditAxis(JToken token)
        {
            string axis = EditText(token, "axis");
            if (axis.Length != 1 || !"xyz".Contains(axis)) throw new FormatException("Choose the x, y, or z axis.");
            return "xyz".IndexOf(axis[0]);
        }

        private static int EditFace(JToken token)
        {
            string face = EditText(token, "face");
            if (face == "min") return 0;
            if (face == "max") return 1;
            throw new FormatException("Choose the minimum or maximum face.");
        }

        private static List<SolidSpec> GeometryParts(FamilySpec spec, JToken token)
        {
            if (!(token is JArray picks) || picks.Count == 0 || picks.Count > 40)
                throw new FormatException("Select between 1 and 40 parts.");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<SolidSpec>();
            foreach (var pick in picks)
            {
                if (!(pick is JObject item)) throw new FormatException("Invalid geometry part.");
                string id = EditText(item["id"], "id");
                if (item["nestedId"] != null && item["nestedId"].Type != JTokenType.Null &&
                    (item["nestedId"].Type != JTokenType.String || (string)item["nestedId"] != ""))
                    throw new FormatException($"'{id}' belongs to a nested family. Edit the nested design separately.");
                if (!ids.Add(id)) throw new FormatException($"'{id}' was selected more than once.");
                var part = spec.Solids.FirstOrDefault(box => Same(box.Id, id));
                if (part == null) throw new FormatException($"No editable part '{id}' exists.");
                if (part.Kind != SolidKinds.Box || part.IsVoid || part.Repeat != null || part.Rotate != null)
                    throw new FormatException($"'{id}' must be a single, unrotated solid box for this edit.");
                parts.Add(part);
            }
            return parts;
        }

        private static List<JToken>[] BoxBounds(SolidSpec part) => new[] { part.X, part.Y, part.Z };

        private static string EditPlane(FamilySpec spec, JToken token, int axis)
        {
            string requested = EditText(token, "plane");
            var name = spec.Planes.Select(p => p.Name).Concat(new[]
            {
                BuiltInPlanes.CenterLR, BuiltInPlanes.CenterFB, BuiltInPlanes.RefLevel, BuiltInPlanes.PlacementSide,
            }).FirstOrDefault(candidate => Same(candidate, requested));
            if (name == null || SpecValidator.PlaneAxisOf(spec, name) != "xyz"[axis].ToString() ||
                (name == BuiltInPlanes.PlacementSide && spec.TemplateKind != "wall based"))
                throw new FormatException("Choose a declared reference plane on the same axis as the face.");
            return name;
        }

        private static void RotateBox(SolidSpec part, int axis, double angle, IList<ConnectorAttachment> connectors)
        {
            var bounds = BoxBounds(part);
            if (part.Fillet != null || !bounds.SelectMany(value => value).All(Angles.IsPlainNumber))
                throw new FormatException($"'{part.Id}' needs plain numeric bounds and square edges for a fixed turn.");
            if (connectors.Any(a => a?.Solid == part.Id))
                throw new FormatException($"'{part.Id}' carries a connector. Its connector direction cannot yet turn with the box.");
            if (Math.Abs(angle) == 180) return; // A plain rectangular box is invariant under a half turn about its centre.
            var axes = SpecResolver.OtherAxes(axis);
            var a = bounds[axes[0]];
            var b = bounds[axes[1]];
            double minA = Angles.NumberOf(a[0]), maxA = Angles.NumberOf(a[1]);
            double minB = Angles.NumberOf(b[0]), maxB = Angles.NumberOf(b[1]);
            double centreA = (minA + maxA) / 2, centreB = (minB + maxB) / 2;
            double halfA = (maxA - minA) / 2, halfB = (maxB - minB) / 2;
            a[0] = new JValue(centreA - halfB); a[1] = new JValue(centreA + halfB);
            b[0] = new JValue(centreB - halfA); b[1] = new JValue(centreB + halfA);
        }

        private static void SetOffsetBound(FamilySpec spec, SolidSpec part, int axis, int face, double shift,
            Dictionary<(string plane, int axis, double shift), string> offsets)
        {
            if (shift == 0) return;
            var bounds = BoxBounds(part)[axis];
            bounds[face] = OffsetCoordinate(spec, bounds[face], axis, shift, offsets);
        }

        private static JToken OffsetCoordinate(FamilySpec spec, JToken value, int axis, double shift,
            Dictionary<(string plane, int axis, double shift), string> offsets)
        {
            if (shift == 0) return value;
            string named = value.Type == JTokenType.String ? ((string)value).Trim() : null;
            if (named == null || SpecValidator.PlaneAxisOf(spec, named) == null) return AddConstant(value, shift);
            if (SpecValidator.PlaneAxisOf(spec, named) != "xyz"[axis].ToString())
                throw new FormatException($"'{named}' is on a different axis.");
            var source = spec.Planes.FirstOrDefault(p => Same(p.Name, named));
            if (spec.Mode != SpecModes.Parametric) return AddConstant(source?.Offset ?? new JValue(0), shift);
            if (Math.Abs(shift) < SpecValidator.MinSize)
                throw new FormatException($"Moving a face bound to '{named}' requires at least {SpecValidator.MinSize} mm so Revit can dimension the offset.");

            var key = (source?.Name ?? named, axis, shift);
            if (!offsets.TryGetValue(key, out string offset))
            {
                string seed = $"FF Review {"XYZ"[axis]} Offset";
                offset = seed;
                for (int i = 2; spec.Planes.Any(p => Same(p.Name, offset)) || spec.Parameters.Any(p => Same(p.Name, offset)); i++)
                    offset = $"{seed} {i}";
                spec.Parameters.Add(new ParamSpec { Name = offset, Kind = ParamKinds.Length, Value = new JValue(Math.Abs(shift)) });
                string sign = shift > 0 ? "+" : "-";
                spec.Planes.Add(new PlaneSpec
                {
                    Name = offset, Axis = "xyz"[axis].ToString(),
                    Offset = new JValue($"({EditExpression(source?.Offset ?? new JValue(0))}) {sign} [{offset}]"),
                });
                spec.Dimensions.Add(new DimSpec { From = key.Item1, To = offset, Param = offset });
                offsets.Add(key, offset);
            }
            return new JValue(offset);
        }

        private static JToken AddConstant(JToken token, double offset)
        {
            if (Angles.IsPlainNumber(token)) return new JValue(Angles.NumberOf(token) + offset);
            string sign = offset > 0 ? "+" : "-";
            return new JValue($"({EditExpression(token)}) {sign} {Math.Abs(offset).ToString("R", CultureInfo.InvariantCulture)}");
        }

        private static string EditExpression(JToken token) => token.Type == JTokenType.String
            ? ((string)token).Trim()
            : token.Value<double>().ToString("R", CultureInfo.InvariantCulture);

        private static void VerifyNativeExpressionLocks(FamilySpec spec, IEnumerable<SolidSpec> parts, string action,
            int axis, int face, double[] shift, double delta)
        {
            var resolvers = spec.Types.Select(t => new SpecResolver(spec, t)).ToList();
            foreach (var part in parts)
            {
                var axes = BoxBounds(part);
                for (int k = 0; k < 3; k++)
                    for (int f = 0; f < 2; f++)
                    {
                        if (action == "move" ? shift[k] == 0 : (axis != k || face != f || delta == 0)) continue;
                        var value = axes[k][f];
                        if (value.Type != JTokenType.String) continue;
                        string text = (string)value;
                        if (resolvers[0].IsPlane(text) || !Expr.Identifiers(text).Any()) continue;
                        double first = resolvers[0].Bound(value);
                        if (resolvers.Any(r => !(r.Bound(value) * (first < 0 ? -1 : 1) >= SpecValidator.MinSize - 1e-6)))
                            throw new FormatException($"The edited face of '{part.Id}' would lose its native formula constraint. Use an offset that keeps it at least {SpecValidator.MinSize} mm on one side of the reference plane for every type.");
                    }
            }
        }

        private sealed class EditTypeState
        {
            public SpecResolver Resolver;
            public Dictionary<string, ResolvedSolid> Selected;
            public List<ResolvedSolid> Other;
        }

        private static List<EditTypeState> CreateEditStates(FamilySpec spec, HashSet<string> ids)
        {
            return spec.Types.Select(type =>
            {
                var resolver = new SpecResolver(spec, type);
                return new EditTypeState
                {
                    Resolver = resolver,
                    Selected = spec.Solids.Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id, resolver.Resolve, StringComparer.OrdinalIgnoreCase),
                    Other = spec.Solids.Where(s => !ids.Contains(s.Id)).SelectMany(resolver.ResolveAll).ToList(),
                };
            }).ToList();
        }

        private static void CheckPlacementDependencies(FamilySpec spec, IEnumerable<EditTypeState> states, HashSet<string> ids)
        {
            foreach (var component in (spec.Nested ?? new List<NestedSpec>()).SelectMany(n => n.Fallback == null ? new[] { n } : new[] { n, n.Fallback }))
            {
                if (component.Placements.Any(placement => placement.OnFace != null && ids.Contains(placement.OnFace)) ||
                    states.Any(state => Nested.Spots(component, state.Resolver)
                        .Any(spot => state.Selected.Values.Any(box => Contains(box, spot.at, PossibleContact)))))
                    throw new FormatException($"Nested component '{component.Id}' may depend on the selected geometry. Edit the assembly as a whole.");
            }
            foreach (var state in states)
            {
                foreach (var cut in state.Other.Where(s => s.IsVoid))
                {
                    var range = Extents(cut);
                    if (state.Selected.Values.Any(part => Overlap(Extents(part), range, 3)))
                        throw new FormatException($"Void '{cut.Id}' overlaps the selected geometry. Edit the cut and its host together.");
                }
                foreach (var symbol in Visibility.ResolveAll(spec, state.Resolver))
                {
                    var range = SymbolExtents(symbol);
                    if (state.Selected.Values.Any(part => Overlap(Extents(part), range, 2)))
                        throw new FormatException("A plan symbol overlaps the selected geometry. This edit cannot safely update that symbol.");
                }
            }
        }

        private static (double[] min, double[] max) Extents(ResolvedSolid part)
        {
            if (part.RotAxis < 0 || Math.Abs(part.RotDeg) < 1e-9) return (part.Min, part.Max);
            var corners = from x in new[] { part.Min[0], part.Max[0] }
                          from y in new[] { part.Min[1], part.Max[1] }
                          from z in new[] { part.Min[2], part.Max[2] }
                          select SpecResolver.RotatePoint3D(new[] { x, y, z }, part.RotAxis, part.RotAbout, part.RotDeg);
            var points = corners.ToList();
            var axes = Enumerable.Range(0, 3);
            return (axes.Select(axis => points.Min(p => p[axis])).ToArray(), axes.Select(axis => points.Max(p => p[axis])).ToArray());
        }

        private static (double[] min, double[] max) SymbolExtents(ResolvedSymbol symbol)
        {
            if (symbol.Points?.Count > 0)
                return (new[] { symbol.Points.Min(p => p[0]), symbol.Points.Min(p => p[1]) },
                        new[] { symbol.Points.Max(p => p[0]), symbol.Points.Max(p => p[1]) });
            return (symbol.Center.Select(v => v - symbol.Radius).ToArray(), symbol.Center.Select(v => v + symbol.Radius).ToArray());
        }

        private static bool Overlap((double[] min, double[] max) a, (double[] min, double[] max) b, int axes) =>
            Enumerable.Range(0, axes).All(k => a.min[k] <= b.max[k] + PossibleContact && a.max[k] >= b.min[k] - PossibleContact);

        private static bool Contains(ResolvedSolid box, double[] point, double tolerance)
        {
            var bounds = Extents(box);
            return Enumerable.Range(0, 3).All(k => point[k] >= bounds.min[k] - tolerance && point[k] <= bounds.max[k] + tolerance);
        }

        private sealed class ConnectorAttachment
        {
            public string Solid;
            public int Axis;
            public int Face;
            public bool Matches(ConnectorAttachment other) => other != null && other.Solid == Solid && other.Axis == Axis && other.Face == Face;
        }

        private static List<ConnectorAttachment> ConnectorAttachments(FamilySpec spec, IEnumerable<EditTypeState> states)
        {
            var connectors = spec.Connectors ?? new List<ConnectorSpec>();
            var attachments = new List<ConnectorAttachment>();
            foreach (var connector in connectors)
            {
                string label = $"Connector '{connector.Id ?? connector.Domain}'";
                var choices = new List<ConnectorAttachment>();
                foreach (var state in states)
                {
                    var resolved = Connectors.Resolve(connector, state.Resolver, label);
                    var relevant = state.Selected.Values.Where(box => Contains(box, resolved.At, PossibleContact)).ToList();
                    if (relevant.Count == 0) { choices.Add(null); continue; }

                    int axis = resolved.Axis, face = resolved.Dir[axis] > 0 ? 1 : 0;
                    var onFace = relevant.Where(box => IsOnFace(box, resolved, face, EditContactTolerance)).ToList();
                    bool alternative = relevant.Count != 1 || state.Other.Any(box => !box.IsVoid &&
                        (box.Kind == SolidKinds.Box && box.RotAxis < 0
                            ? IsOnFace(box, resolved, face, PossibleContact)
                            : Contains(box, resolved.At, PossibleContact)));
                    if (onFace.Count != 1 || alternative || !IsFaceCentre(onFace[0], resolved))
                        throw new FormatException($"{label} does not have a unique centered attachment to the selected box.");
                    choices.Add(new ConnectorAttachment { Solid = onFace[0].SourceId, Axis = axis, Face = face });
                }
                var first = choices[0];
                if (choices.Any(choice => first == null ? choice != null : !first.Matches(choice)))
                    throw new FormatException($"{label} changes its attachment between family types.");
                attachments.Add(first);
            }
            return attachments;
        }

        private static bool IsOnFace(ResolvedSolid box, ResolvedConnector connector, int face, double tolerance)
        {
            int axis = connector.Axis;
            var range = face == 0 ? box.Min : box.Max;
            return Math.Abs(Math.Abs(connector.Dir[axis]) - 1) <= 1e-9 &&
                   Math.Abs(range[axis] - connector.At[axis]) <= tolerance && Contains(box, connector.At, tolerance);
        }

        private static bool IsFaceCentre(ResolvedSolid box, ResolvedConnector connector) =>
            SpecResolver.OtherAxes(connector.Axis).All(k => Math.Abs((box.Min[k] + box.Max[k]) / 2 - connector.At[k]) <= EditContactTolerance);

        private static void FollowOffsetFaces(FamilySpec spec, IList<ConnectorAttachment> connectors, double[] move,
            int axis, int face, double delta, Dictionary<(string plane, int axis, double shift), string> offsets)
        {
            for (int i = 0; i < connectors.Count; i++)
            {
                var attachment = connectors[i];
                if (attachment == null) continue;
                var at = spec.Connectors[i].At;
                if (axis < 0)
                {
                    for (int k = 0; k < 3; k++) at[k] = OffsetCoordinate(spec, at[k], k, move[k], offsets);
                    continue;
                }
                double shift = axis == attachment.Axis ? (face == attachment.Face ? delta : 0) : delta / 2;
                at[axis] = OffsetCoordinate(spec, at[axis], axis, shift, offsets);
            }
        }

        private static void FollowAlignedFace(FamilySpec spec, IList<ConnectorAttachment> connectors, string id,
            int axis, int face, JToken old, string plane)
        {
            for (int i = 0; i < connectors.Count; i++)
            {
                var attachment = connectors[i];
                if (attachment?.Solid != id) continue;
                var at = spec.Connectors[i].At;
                if (axis == attachment.Axis)
                {
                    if (face != attachment.Face) continue;
                    if (!Angles.IsPlainNumber(at[axis]))
                        throw new FormatException("The attached connector already has a coordinate formula. Align its geometry with a numeric resize instead.");
                    at[axis] = new JValue(plane);
                }
                else
                {
                    var target = spec.Planes.FirstOrDefault(p => Same(p.Name, plane))?.Offset ?? new JValue(0);
                    string text = at[axis].Type == JTokenType.String ? ((string)at[axis]).Trim() : null;
                    var current = text != null && SpecValidator.PlaneAxisOf(spec, text) != null
                        ? spec.Planes.FirstOrDefault(p => Same(p.Name, text))?.Offset ?? new JValue(0)
                        : at[axis];
                    at[axis] = new JValue($"({EditExpression(current)}) + (({EditExpression(target)}) - ({EditExpression(old)})) / 2");
                }
            }
        }

        private static void CheckConnectorContinuity(FamilySpec spec, IList<ConnectorAttachment> before, IList<ConnectorAttachment> after)
        {
            for (int i = 0; i < before.Count; i++)
                if (before[i] == null ? after[i] != null : !before[i].Matches(after[i]))
                    throw new FormatException($"The edit would change the attachment of connector '{spec.Connectors[i].Id ?? spec.Connectors[i].Domain}'.");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>A planar face of a curved part that should stay on a reference plane: the part's id, the axis and the plane.</summary>
    public class FlexLock
    {
        public string SolidId;
        public int Axis;
        public string Plane;
    }

    /// <summary>
    /// Makes extrusion outlines, box sides, revolves, blends, sweeps and swept blends flex in Parametric mode. Their planar faces sit where the spec puts them:
    /// a loft section's z, a revolve profile's flat steps (h shared by two neighbouring points) and the ends of a straight sweep
    /// segment. Where such a value is an expression of parameters (e.g. "Height - 40"), a driven reference plane is added for it
    /// (a hidden formula parameter dimensions it from the centre plane or the level), and the value is replaced by the plane's name.
    /// The builder then locks those faces to their planes, so the part follows the parameters like an extrusion does.
    /// Radii and profile shapes stay as built.
    /// </summary>
    public static class Flex
    {
        public const string Prefix = "FF ";

        /// <summary>Returns a prepared copy (the input is not changed) and the faces to lock.</summary>
        public static FamilySpec Prepare(FamilySpec input, out List<FlexLock> locks,
            IEnumerable<(string id, PlacementSpec placement)> additionalPlacements = null)
        {
            locks = new List<FlexLock>();
            if (input == null || input.Mode != SpecModes.Parametric) return input;
            var spec = input.Clone();
            var resolvers = spec.Types.DefaultIfEmpty().Select(type => new SpecResolver(spec, type)).ToList();
            var made = new Dictionary<string, string>(); // "axis|expression" → plane name

            foreach (var s in spec.Solids)
            {
                if (s.Repeat != null) continue; // copies can't share one set of planes
                var slots = Slots(s);
                foreach (var (axis, token, set, tag) in slots)
                {
                    string plane = PlaneFor(spec, resolvers, s.Id, axis, token, tag, made);
                    if (plane == null) continue;
                    set(new JValue(plane));
                    if (!locks.Any(l => l.SolidId == s.Id && l.Axis == axis && l.Plane == plane))
                        locks.Add(new FlexLock { SolidId = s.Id, Axis = axis, Plane = plane });
                }
                // Box faces, cylinder/polygon ends and extrusion depths: an expression becomes a driven plane too.
                // The builder already locks those faces when they name a plane, so no FlexLock is added for them.
                foreach (var (axis, token, set, tag) in BoundSlots(s))
                {
                    string plane = PlaneFor(spec, resolvers, s.Id, axis, token, tag, made);
                    if (plane != null && plane != token.Value<string>().Trim()) set(new JValue(plane));
                }
                if ((s.Kind == SolidKinds.Cylinder || s.Kind == SolidKinds.Polygon) && s.Rotate == null && s.Center != null)
                {
                    var axes = SpecResolver.OtherAxes(SpecResolver.AxisIndex(s.Axis));
                    for (int i = 0; i < Math.Min(axes.Length, s.Center.Count); i++)
                    {
                        var position = s.Center[i];
                        if (position?.Type != JTokenType.String) continue;
                        string name = position.Value<string>().Trim();
                        // Reuse planes that already have a labelled dimension. Otherwise drive the
                        // cylinder's own centre plane from the original offset expression.
                        if (spec.Dimensions.Any(d => string.Equals(d.From, name, StringComparison.OrdinalIgnoreCase)
                                                  || string.Equals(d.To, name, StringComparison.OrdinalIgnoreCase))) continue;
                        var existing = spec.Planes.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                        int axis = axes[i];
                        string plane = PlaneFor(spec, resolvers, s.Id, axis, existing?.Offset ?? position, $"centre {"xyz"[axis]}", made);
                        if (plane != null) s.Center[i] = new JValue(plane);
                    }
                }
            }
            // Point-based nested assemblies need driven insertion planes as well as driven child dimensions.
            var placements = (spec.Nested ?? new List<NestedSpec>())
                .SelectMany(n => (n.Placements ?? new List<PlacementSpec>()).Select(p => (id: n.Id, placement: p)))
                .Concat(additionalPlacements ?? Enumerable.Empty<(string id, PlacementSpec placement)>());
            foreach (var (id, placement) in placements)
                {
                    if (placement.Along != null || placement.Repeat != null || placement.At == null) continue;
                    for (int axis = 0; axis < Math.Min(3, placement.At.Count); axis++)
                    {
                        var token = placement.At[axis];
                        if (token?.Type != JTokenType.String) continue;
                        string name = token.Value<string>().Trim();
                        var existing = spec.Planes.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                        bool constrained = spec.Dimensions.Any(d => d.From == name || d.To == name)
                            || spec.Equalities.Any(eq => eq.Contains(name));
                        if (constrained) continue;
                        string plane = PlaneFor(spec, resolvers, id, axis, existing?.Offset ?? token, $"insertion {"xyz"[axis]}", made);
                        if (plane != null) placement.At[axis] = new JValue(plane);
                    }
                }
            return spec;
        }

        /// <summary>The values of a part that place one of its planar faces, with a setter to replace them.</summary>
        private static List<(int axis, JToken token, Action<JToken> set, string tag)> Slots(SolidSpec s)
        {
            var list = new List<(int, JToken, Action<JToken>, string)>();
            switch (s.Kind)
            {
                case SolidKinds.Loft:
                {
                    var secs = s.Sections != null && s.Sections.Count > 0 ? s.Sections : new List<LoftSection> { s.Bottom, s.Top };
                    for (int i = 0; i < secs.Count; i++)
                    {
                        var sec = secs[i];
                        if (sec?.Z == null) continue;
                        list.Add((2, sec.Z, t => sec.Z = t, i == 0 ? "bottom" : i == secs.Count - 1 ? "top" : $"step {i + 1}"));
                    }
                    break;
                }
                case SolidKinds.Revolve:
                {
                    if (s.Profile == null) break;
                    int ax = SpecResolver.AxisIndex(string.IsNullOrEmpty(s.Axis) ? "z" : s.Axis);
                    int n = s.Profile.Count;
                    // A flat step: two neighbouring points with the same h. Every point that uses that h is replaced together.
                    var flat = new HashSet<string>();
                    for (int i = 0; i < n; i++)
                    {
                        var a = s.Profile[i]; var b = s.Profile[(i + 1) % n];
                        if (a == null || b == null || a.Count < 2 || b.Count < 2) continue;
                        if (JToken.DeepEquals(a[1], b[1])) flat.Add(a[1].ToString(Newtonsoft.Json.Formatting.None));
                    }
                    int k = 0;
                    foreach (var key in flat)
                    {
                        k++;
                        var points = s.Profile.Where(p => p != null && p.Count > 1 && p[1].ToString(Newtonsoft.Json.Formatting.None) == key).ToList();
                        list.Add((ax, points[0][1], t => { foreach (var p in points) p[1] = t; }, $"level {k}"));
                    }
                    break;
                }
                case SolidKinds.Extrude:
                {
                    // One outline: every straight edge along a drawing axis is a flat side face. Where its position is a plane
                    // name or a parameter expression, that face is locked to a driven plane, so the outline flexes.
                    if (s.Profile == null || s.Profile.Count < 3 || s.Thickness != null || s.Rotate != null) break;
                    var uv = SpecResolver.PlaneAxes(string.IsNullOrEmpty(s.Plane) ? "xy" : s.Plane);
                    int n = s.Profile.Count;
                    for (int c = 0; c < 2; c++)
                    {
                        var keys = new List<string>();
                        for (int i = 0; i < n; i++)
                        {
                            var a = s.Profile[i]; var b = s.Profile[(i + 1) % n];
                            if (a == null || b == null || a.Count < 2 || b.Count < 2) continue;
                            if (!JToken.DeepEquals(a[c], b[c])) continue;
                            string key = a[c].ToString(Newtonsoft.Json.Formatting.None);
                            if (!keys.Contains(key)) keys.Add(key);
                        }
                        int k = 0;
                        foreach (var key in keys)
                        {
                            k++;
                            int cc = c;
                            var points = s.Profile.Where(p => p != null && p.Count > cc && p[cc].ToString(Newtonsoft.Json.Formatting.None) == key).ToList();
                            list.Add((uv[c], points[0][cc], t => { foreach (var p in points) p[cc] = t; }, $"edge {"xyz"[uv[c]]}{k}"));
                        }
                    }
                    break;
                }
                case SolidKinds.Sweep:
                case SolidKinds.SweptBlend:
                {
                    if (s.Path == null || s.Path.Count < 2) break;
                    if (s.Kind == SolidKinds.SweptBlend && s.Path.Count != 2) break; // an arc has no flat end along an axis
                    AddEnd(list, s.Path[0], s.Path[1], "start");
                    AddEnd(list, s.Path[s.Path.Count - 1], s.Path[s.Path.Count - 2], "end");
                    break;
                }
            }
            return list;
        }

        /// <summary>Faces the builder locks by name: box sides, the ends of cylinders and polygons, and an extrusion's depth.</summary>
        private static List<(int axis, JToken token, Action<JToken> set, string tag)> BoundSlots(SolidSpec s)
        {
            var list = new List<(int, JToken, Action<JToken>, string)>();
            if (s.Rotate != null) return list;   // turned parts are not locked
            switch (s.Kind)
            {
                case SolidKinds.Box:
                    string[] names = { "left", "right", "front", "back", "bottom", "top" };
                    var bounds = new[] { s.X, s.Y, s.Z };
                    for (int ax = 0; ax < 3; ax++)
                    {
                        var b = bounds[ax];
                        if (b == null || b.Count < 2) continue;
                        for (int i = 0; i < 2; i++) { int k = i; list.Add((ax, b[k], t => b[k] = t, names[ax * 2 + k])); }
                    }
                    break;
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                case SolidKinds.Extrude:
                    if (s.Range == null || s.Range.Count < 2) break;
                    int axis = s.Kind == SolidKinds.Extrude ? SpecResolver.NormalAxis(string.IsNullOrEmpty(s.Plane) ? "xy" : s.Plane) : SpecResolver.AxisIndex(string.IsNullOrEmpty(s.Axis) ? "z" : s.Axis);
                    for (int i = 0; i < 2; i++) { int k = i; list.Add((axis, s.Range[k], t => s.Range[k] = t, k == 0 ? "start" : "end")); }
                    break;
            }
            return list;
        }

        /// <summary>The end of a straight, axis-aligned path segment: its face is flat, across that axis.</summary>
        private static void AddEnd(List<(int, JToken, Action<JToken>, string)> list, List<JToken> end, List<JToken> next, string tag)
        {
            if (end == null || next == null || end.Count < 3 || next.Count < 3) return;
            var differ = Enumerable.Range(0, 3).Where(i => !JToken.DeepEquals(end[i], next[i])).ToList();
            if (differ.Count != 1) return;
            int axis = differ[0];
            list.Add((axis, end[axis], t => end[axis] = t, tag));
        }

        private static string PlaneFor(FamilySpec spec, IList<SpecResolver> resolvers, string id, int axis, JToken token, string tag, Dictionary<string, string> made)
        {
            if (token == null || token.Type != JTokenType.String) return null; // numbers stay fixed
            string text = token.Value<string>().Trim();
            if (resolvers[0].IsPlane(text)) return text;                      // already a plane: just lock it
            if (SpecResolver.TryNumber(token, out _)) return null;
            if (!spec.Parameters.Any(p => SpecResolver.IsNumericKind(p.Kind) && text.IndexOf(p.Name, StringComparison.OrdinalIgnoreCase) >= 0))
                return null;                                                  // no parameter in it: nothing to follow
            string key = axis + "|" + text;
            if (made.TryGetValue(key, out var existing)) return existing;
            double[] positions;
            try { positions = resolvers.Select(r => r.Eval(token, allowPlanes: false)).ToArray(); }
            catch (FormatException) { return null; }
            double value = positions[0];
            double direction = value < 0 ? -1 : 1;
            // A labelled distance cannot collapse or change sides of its datum when the family type changes.
            if (positions.Any(position => !(position * direction >= SpecValidator.MinSize - 1e-6) || double.IsInfinity(position)))
                return null;

            string axisName = "xyz"[axis].ToString();
            string basePlane = axis == 0 ? BuiltInPlanes.CenterLR : axis == 1 ? BuiltInPlanes.CenterFB : BuiltInPlanes.RefLevel;
            string name = Unique(spec, $"{Prefix}{id} {tag}");
            // Above or right of the base plane the gap is the value itself; below or left it is its negative.
            string formula = value >= 0 ? text : $"-({text})";
            spec.Parameters.Add(new ParamSpec { Name = name, Kind = ParamKinds.Length, Formula = formula });
            spec.Planes.Add(new PlaneSpec { Name = name, Axis = axisName, Offset = new JValue(text) });
            spec.Dimensions.Add(new DimSpec { From = basePlane, To = name, Param = name });
            made[key] = name;
            return name;
        }

        private static string Unique(FamilySpec spec, string name)
        {
            string n = name; int i = 2;
            while (spec.Parameters.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)) ||
                   spec.Planes.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)))
                n = $"{name} {i++}";
            return n;
        }
    }
}

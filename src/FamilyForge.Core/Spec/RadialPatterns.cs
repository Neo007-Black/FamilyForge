using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Count domains for radial patterns. Older Revit APIs cannot reliably create a full-circle last-anchored array.</summary>
    public static class RadialPatterns
    {
        public const int MaxCount = 200;
        public const int NativeMinimum = 3;

        public static IReadOnlyList<int> Counts(FamilySpec spec, RepeatSpec repeat)
        {
            var counts = new SortedSet<int>();
            var roots = ParametricDesign.Roots(spec, new[] { repeat.Count });
            var inputs = spec.Parameters.Where(p => roots.Contains(p.Name)).ToList();
            void Add(TypeSpec type)
            {
                try
                {
                    int n = (int)Math.Round(new SpecResolver(spec, type).Eval(repeat.Count, false));
                    if (n >= 1 && n <= MaxCount) counts.Add(n);
                }
                catch (FormatException) { }
            }
            foreach (var type in spec.Types)
            {
                Add(type);
                foreach (var input in inputs)
                {
                    if (!FlexTestValues.TryValue(type, input, out double current)) continue;
                    foreach (double value in FlexTestValues.Candidates(spec, input, current))
                    {
                        var probe = new TypeSpec { Name = type.Name, Values = new Dictionary<string, JToken>(type.Values, StringComparer.OrdinalIgnoreCase) };
                        probe.Values[input.Name] = FlexTestValues.Token(input, value);
                        Add(probe);
                    }
                }
            }
            // Continuous inputs can yield integer counts between sampled sizes. A lookup-only domain has exact rows.
            bool lookupOnly = inputs.Count > 0 && inputs.All(p => (spec.Lookups ?? new List<LookupSpec>())
                .Any(l => string.Equals(l.Key, p.Name, StringComparison.OrdinalIgnoreCase)));
            if (counts.Count > 0 && !lookupOnly)
                return Enumerable.Range(counts.Min, counts.Max - counts.Min + 1).ToList();
            return counts.ToList();
        }

        public static double MemberAngle(double total, int count) =>
            Math.Abs(Math.Abs(total) - 360) < 1e-6 ? total / count : (count > 1 ? total / (count - 1) : 0);

        /// <summary>Expressions for a member's rotated host insertion, including a moving bolt-circle radius or center.</summary>
        public static PlacementSpec OrientedPlacement(FamilySpec host, PlacementSpec placement, double degrees)
        {
            int axis = SpecResolver.AxisIndex(placement.Repeat.Axis);
            int[] uv = SpecResolver.OtherAxes(axis);
            double rad = (axis == 1 ? -degrees : degrees) * Math.PI / 180;
            double c = Math.Cos(rad), s = Math.Sin(rad);
            var at = Enumerable.Range(0, 3).Select(i => placement.At != null && i < placement.At.Count
                ? placement.At[i].DeepClone() : new JValue(0)).ToList();
            var center = placement.Repeat.Center?.Count == 3 ? placement.Repeat.Center : new List<JToken> { 0, 0, 0 };
            JToken Formula(params (JToken token, double factor)[] items)
            {
                double constant = 0;
                var terms = new List<string>();
                foreach (var (token, factor) in items)
                {
                    if (Math.Abs(factor) < 1e-9) continue;
                    JToken value = token;
                    if (token.Type == JTokenType.String)
                    {
                        string name = token.Value<string>();
                        if (BuiltInPlanes.TryGet(name, out _)) value = new JValue(0);
                        else value = host.Planes.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Offset ?? token;
                    }
                    if (SpecResolver.TryNumber(value, out double number)) constant += factor * number;
                    else if (Math.Abs(factor - 1) < 1e-9) terms.Add($"({value})");
                    else if (Math.Abs(factor + 1) < 1e-9) terms.Add($"-({value})");
                    else terms.Add($"({value}) * {factor.ToString("0.#########", CultureInfo.InvariantCulture)}");
                }
                if (terms.Count == 0) return new JValue(Math.Round(constant, 9));
                if (Math.Abs(constant) > 1e-9) terms.Add(constant.ToString("0.#########", CultureInfo.InvariantCulture));
                return new JValue(string.Join(" + ", terms));
            }
            var a = at[uv[0]]; var b = at[uv[1]];
            var x = center[uv[0]]; var y = center[uv[1]];
            at[uv[0]] = Formula((a, c), (b, -s), (x, 1 - c), (y, s));
            at[uv[1]] = Formula((a, s), (b, c), (x, -s), (y, 1 - c));
            return new PlacementSpec { At = at };
        }

        /// <summary>Rotate a component's local geometry before loading it. This is used when older Revit cannot
        /// rotate a level-based nested instance around a horizontal axis. The original dimension expressions remain live.</summary>
        public static FamilySpec OrientedComponent(FamilySpec input, string axis, double degrees)
        {
            var spec = input.Clone();
            if (Math.Abs(degrees) < 1e-9) return spec;
            int ax = SpecResolver.AxisIndex(axis);
            double angle = ax == 1 ? -degrees : degrees;
            double rad = angle * Math.PI / 180, c = Math.Cos(rad), s = Math.Sin(rad);
            string Text(JToken token) =>
                token?.Type == JTokenType.String && BuiltInPlanes.TryGet(token.Value<string>(), out _) ? "0" :
                (spec.Planes.FirstOrDefault(p => token?.Type == JTokenType.String &&
                    string.Equals(p.Name, token.Value<string>(), StringComparison.OrdinalIgnoreCase))?.Offset ?? token)?.ToString() ?? "0";
            string Number(double n) => n.ToString("0.#########", CultureInfo.InvariantCulture);
            JToken Coordinate(JToken a, JToken b, double f, double g)
            {
                if (Math.Abs(f) < 1e-9 && Math.Abs(g - 1) < 1e-9) return new JValue(Text(b));
                if (Math.Abs(f - 1) < 1e-9 && Math.Abs(g) < 1e-9) return new JValue(Text(a));
                return new JValue($"({Text(a)}) * {Number(f)} + ({Text(b)}) * {Number(g)}");
            }
            foreach (var solid in spec.Solids)
            {
                if ((solid.Kind == SolidKinds.Cylinder || solid.Kind == SolidKinds.Polygon || solid.Kind == SolidKinds.Revolve) &&
                    SpecResolver.AxisIndex(solid.Axis ?? "z") == ax && solid.Rotate == null)
                {
                    var center = solid.Center ?? new List<JToken> { 0, 0 };
                    solid.Center = new List<JToken> { Coordinate(center[0], center[1], c, -s), Coordinate(center[0], center[1], s, c) };
                    if (solid.Kind == SolidKinds.Polygon)
                        solid.Rotation = new JValue($"({Text(solid.Rotation)}) + {Number(angle)}");
                    if (solid.Kind == SolidKinds.Revolve && solid.Angle != null)
                        solid.Angle = solid.Angle.Select(a => (JToken)new JValue($"({Text(a)}) + {Number(angle)}")).ToList();
                }
                else if (solid.Rotate == null)
                    solid.Rotate = new RotateSpec { Axis = axis, About = new List<JToken> { 0, 0, 0 }, Angle = degrees };
                else if (string.Equals(solid.Rotate.Axis, axis, StringComparison.OrdinalIgnoreCase) &&
                    (solid.Rotate.About == null || solid.Rotate.About.All(t => SpecResolver.TryNumber(t, out double v) && Math.Abs(v) < 1e-9)))
                    solid.Rotate.Angle = new JValue($"({Text(solid.Rotate.Angle)}) + {Number(degrees)}");
                else throw new FormatException($"Part '{solid.Id}' has a different existing rotation. Model a radial seed in the component's local coordinates.");
            }
            return spec;
        }

        /// <summary>Keep an axial profile and its sketch plane at the nested origin. Drive all original offsets
        /// through the insertion of the nested profile rather than translating its constrained sketch.</summary>
        public static FamilySpec CenterProfileComponents(FamilySpec input, string axis)
        {
            if (input.Mode != SpecModes.Parametric || input.Solids.Any(s => s.IsVoid) ||
                (input.Nested != null && input.Nested.Count > 0)) return input;
            int ax = SpecResolver.AxisIndex(axis);
            int[] uv = SpecResolver.OtherAxes(ax);
            var spec = input.Clone();
            var resolver = new SpecResolver(spec, spec.Types.FirstOrDefault());
            JToken Expression(JToken token)
            {
                if (token == null) return new JValue(0);
                if (token.Type != JTokenType.String) return token.DeepClone();
                string name = token.Value<string>();
                if (BuiltInPlanes.TryGet(name, out _)) return new JValue(0);
                return spec.Planes.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Offset.DeepClone()
                    ?? token.DeepClone();
            }
            bool AtOrigin(JToken token) => SpecResolver.TryNumber(Expression(token), out double number) && Math.Abs(number) < 1e-9;
            foreach (var solid in spec.Solids.ToList())
            {
                if ((solid.Kind != SolidKinds.Polygon && solid.Kind != SolidKinds.Cylinder && solid.Kind != SolidKinds.Revolve) ||
                    SpecResolver.AxisIndex(solid.Axis ?? "z") != ax || solid.Rotate != null ||
                    solid.Repeat != null)
                    continue;

                var center = solid.Center?.Count == 2 ? solid.Center : new List<JToken> { 0, 0 };
                bool moveAxis = (solid.Kind == SolidKinds.Polygon || solid.Kind == SolidKinds.Cylinder) && solid.Range?.Count == 2 &&
                    !solid.Range.All(AtOrigin);
                JToken start = null, end = null;
                if (moveAxis)
                {
                    // ExtrusionLoops uses the lesser bound as the sketch plane.
                    bool forward = resolver.Bound(solid.Range[0]) <= resolver.Bound(solid.Range[1]);
                    start = solid.Range[forward ? 0 : 1];
                    end = solid.Range[forward ? 1 : 0];
                    moveAxis = !AtOrigin(start);
                }
                if (!moveAxis && center.All(AtOrigin)) continue;

                var at = new List<JToken> { 0, 0, 0 };
                for (int i = 0; i < 2; i++) at[uv[i]] = center[i].DeepClone();
                solid.Center = new List<JToken> { 0, 0 };
                if (moveAxis)
                {
                    at[ax] = start.DeepClone();
                    JToken a = Expression(start), b = Expression(end);
                    JToken depth = SpecResolver.TryNumber(a, out double av) && SpecResolver.TryNumber(b, out double bv)
                        ? new JValue(bv - av) : new JValue($"({b}) - ({a})");
                    solid.Range = new List<JToken> { 0, depth };
                }
                var child = HardwareNesting.Seed(spec, solid);
                child.Spec.Shared = false;
                child.Placements[0].At = at;
                if (spec.Nested == null) spec.Nested = new List<NestedSpec>();
                spec.Nested.Add(child);
                spec.Solids.Remove(solid);
            }
            return spec;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>A sketch coordinate to constrain. A straight horizontal/vertical run shares a plane;
    /// the remaining coordinates constrain individual vertices, including the ends of sloped edges.</summary>
    public sealed class ProfileSketchCoordinate
    {
        public int Vertex { get; set; }
        public int Coordinate { get; set; }
        public bool AlongEdge { get; set; }
        public string Expression { get; set; }
    }

    public sealed class ProfileSketchLoop
    {
        public List<string[]> Points { get; } = new List<string[]>();
        public List<ProfileSketchCoordinate> Constraints { get; } = new List<ProfileSketchCoordinate>();
        /// <summary>Radius formula for an arc from Points[index] to the next point.</summary>
        public Dictionary<int, string> Arcs { get; } = new Dictionary<int, string>();
    }

    public sealed class ProfileSketchCircle
    {
        public string[] Center { get; set; }
        public string Radius { get; set; }
    }

    /// <summary>Original, formula-driven profile coordinates in the two world axes of a native sketch.</summary>
    public sealed class ProfileSketchPlan
    {
        public int[] Axes { get; private set; }
        public List<ProfileSketchLoop> Loops { get; } = new List<ProfileSketchLoop>();
        public List<ProfileSketchCircle> Circles { get; } = new List<ProfileSketchCircle>();
        public string RevolutionAxis { get; private set; }

        public static string Formula(FamilySpec spec, JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "0";
            if (SpecResolver.TryNumber(token, out double number)) return Number(number);
            string name = token.ToString().Trim();
            if (BuiltInPlanes.TryGet(name, out _)) return "0";
            var plane = spec.Planes.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return plane == null ? name : Formula(spec, plane.Offset);
        }

        public static string Number(double number) => number.ToString("0.############", CultureInfo.InvariantCulture);

        public static string Sum(string a, string b)
        {
            if (a == "0") return b;
            if (b == "0") return a;
            if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double av) &&
                double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double bv)) return Number(av + bv);
            return $"({a}) + ({b})";
        }

        public static bool IsDriven(FamilySpec spec, string formula) =>
            Expr.Identifiers(formula).Any(n => spec.Parameters.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)));

        public bool IsDriven(FamilySpec spec) => Loops.SelectMany(l => l.Points).SelectMany(p => p).Any(f => IsDriven(spec, f)) ||
            Loops.SelectMany(l => l.Arcs.Values).Any(f => IsDriven(spec, f)) ||
            Circles.Any(c => IsDriven(spec, c.Radius) || c.Center.Any(f => IsDriven(spec, f))) ||
            (RevolutionAxis != null && IsDriven(spec, RevolutionAxis));

        /// <summary>Translate the formula-driven sketch to the reviewed family template origin.</summary>
        public ProfileSketchPlan Translate(double[] origin)
        {
            for (int i = 0; i < 2; i++)
            {
                string offset = Number(origin[Axes[i]]);
                if (offset == "0") continue;
                foreach (var loop in Loops)
                {
                    foreach (var point in loop.Points) point[i] = Sum(point[i], offset);
                    foreach (var constraint in loop.Constraints.Where(c => c.Coordinate == i))
                        constraint.Expression = Sum(constraint.Expression, offset);
                }
                foreach (var circle in Circles)
                {
                    circle.Center = (string[])circle.Center.Clone();
                    circle.Center[i] = Sum(circle.Center[i], offset);
                }
                if (i == 0 && RevolutionAxis != null) RevolutionAxis = Sum(RevolutionAxis, offset);
            }
            return this;
        }

        public static ProfileSketchPlan ForSolid(FamilySpec spec, SolidSpec solid, double wallShift = 0)
        {
            if (solid.Kind == SolidKinds.Revolve)
            {
                int ax = SpecResolver.AxisIndex(solid.Axis ?? "z"), radial = SpecResolver.OtherAxes(ax)[0];
                var plan = new ProfileSketchPlan { Axes = new[] { radial, ax } };
                string center = Formula(spec, solid.Center?.FirstOrDefault());
                plan.RevolutionAxis = Sum(center, radial == 1 ? Number(wallShift) : "0");
                if (solid.Profile?.Count >= 3)
                    plan.AddLoop(solid.Profile.Select(p => new[] { Sum(plan.RevolutionAxis, Formula(spec, p[0])),
                        Sum(Formula(spec, p[1]), ax == 1 ? Number(wallShift) : "0") }));
                else if (solid.Radius != null && solid.Bend != null)
                    plan.AddCircles(spec, solid.Radius, solid.InnerRadius, new[] { Sum(plan.RevolutionAxis, Formula(spec, solid.Bend)),
                        Sum(Formula(spec, solid.Range?.FirstOrDefault()), ax == 1 ? Number(wallShift) : "0") });
                else return null;
                return plan;
            }
            if (solid.Kind == SolidKinds.Cylinder)
            {
                var plan = new ProfileSketchPlan { Axes = SpecResolver.OtherAxes(SpecResolver.AxisIndex(solid.Axis ?? "z")) };
                plan.AddCircles(spec, solid.Radius, solid.InnerRadius, plan.WorldPoint(spec, solid.Center, wallShift));
                return plan;
            }
            if (solid.Kind == SolidKinds.Box && solid.Fillet != null && solid.X?.Count == 2 && solid.Y?.Count == 2)
            {
                var plan = new ProfileSketchPlan { Axes = new[] { 0, 1 } };
                string l = Formula(spec, solid.X[0]), r = Formula(spec, solid.X[1]);
                string b = Sum(Formula(spec, solid.Y[0]), Number(wallShift)), t = Sum(Formula(spec, solid.Y[1]), Number(wallShift));
                string f = Formula(spec, solid.Fillet);
                plan.AddRoundedLoop(spec, new[] { new[] { l, b, f }, new[] { r, b, f }, new[] { r, t, f }, new[] { l, t, f } });
                return plan;
            }
            if (solid.Kind != SolidKinds.Extrude || !HasPoints(solid.Profile, solid.Thickness == null ? 3 : 2) ||
                (solid.Holes != null && solid.Holes.Any(h => !HasPoints(h, 3)))) return null;
            var result = new ProfileSketchPlan { Axes = SpecResolver.PlaneAxes(solid.Plane ?? "xy") };
            var outer = solid.Profile.Select(p => result.WorldVertex(spec, p, wallShift)).ToList();
            if (solid.Thickness != null) outer = SheetOutline(spec, outer, Formula(spec, solid.Thickness),
                solid.Bend == null ? Multiply(Formula(spec, solid.Thickness), "1.5") : Formula(spec, solid.Bend));
            result.AddRoundedLoop(spec, outer);
            foreach (var hole in solid.Holes ?? new List<List<List<JToken>>>())
                result.AddRoundedLoop(spec, hole.Select(p => result.WorldVertex(spec, p, wallShift)));
            return result;
        }

        public static ProfileSketchPlan ForLoftSection(FamilySpec spec, LoftSection section, double wallShift = 0)
        {
            if (section == null) return null;
            var result = new ProfileSketchPlan { Axes = new[] { 0, 1 } };
            if (section.Profile?.Count >= 3)
            {
                if (!HasPoints(section.Profile, 3)) return null;
                result.AddRoundedLoop(spec, section.Profile.Select(p => result.WorldVertex(spec, p, wallShift)));
            }
            else if (section.Radius != null)
                result.AddCircles(spec, section.Radius, null, new[]
                { Formula(spec, section.Center?.ElementAtOrDefault(0)), Sum(Formula(spec, section.Center?.ElementAtOrDefault(1)), Number(wallShift)) });
            else if (section.Size?.Count == 2)
            {
                string x = Formula(spec, section.Center?.ElementAtOrDefault(0)), y = Sum(Formula(spec, section.Center?.ElementAtOrDefault(1)), Number(wallShift));
                string w = Formula(spec, section.Size[0]), h = Formula(spec, section.Size[1]);
                string left = Sum(x, $"-({w}) / 2"), right = Sum(x, $"({w}) / 2");
                string bottom = Sum(y, $"-({h}) / 2"), top = Sum(y, $"({h}) / 2");
                result.AddLoop(new[] { new[] { left, bottom }, new[] { right, bottom }, new[] { right, top }, new[] { left, top } });
            }
            else return null;
            return result;
        }

        /// <summary>A sweep section in local profile coordinates, mapped into a principal world plane at its path point.</summary>
        public static ProfileSketchPlan ForSweepSection(FamilySpec spec, LoftSection section, JToken innerRadius,
            List<JToken> pathPoint, int[] axes, int[] signs, double wallShift = 0)
        {
            if (section == null || pathPoint?.Count != 3) return null;
            var result = new ProfileSketchPlan { Axes = axes };
            var center = axes.Select(a => Sum(Formula(spec, pathPoint[a]), a == 1 ? Number(wallShift) : "0")).ToArray();
            string Signed(string value, int sign) => sign == 1 ? value : $"-({value})";
            string[] World(string u, string v) => new[] { Sum(center[0], Signed(u, signs[0])), Sum(center[1], Signed(v, signs[1])) };
            if (section.Profile?.Count >= 3)
            {
                if (!HasPoints(section.Profile, 3)) return null;
                result.AddRoundedLoop(spec, section.Profile.Select(p => World(Formula(spec, p[0]), Formula(spec, p[1]))
                    .Concat(new[] { Formula(spec, p.ElementAtOrDefault(2)) }).ToArray()));
            }
            else if (section.Radius != null)
                result.AddCircles(spec, section.Radius, innerRadius, center);
            else if (section.Size?.Count == 2)
            {
                string w = Formula(spec, section.Size[0]), h = Formula(spec, section.Size[1]);
                result.AddLoop(new[] { World($"-({w}) / 2", $"-({h}) / 2"), World($"({w}) / 2", $"-({h}) / 2"),
                    World($"({w}) / 2", $"({h}) / 2"), World($"-({w}) / 2", $"({h}) / 2") });
            }
            return result.Loops.Count + result.Circles.Count > 0 ? result : null;
        }

        private string[] WorldPoint(FamilySpec spec, List<JToken> point, double wallShift) => new[]
        {
            Sum(Formula(spec, point[0]), Axes[0] == 1 ? Number(wallShift) : "0"),
            Sum(Formula(spec, point[1]), Axes[1] == 1 ? Number(wallShift) : "0")
        };

        private string[] WorldVertex(FamilySpec spec, List<JToken> point, double wallShift) =>
            WorldPoint(spec, point, wallShift).Concat(new[] { Formula(spec, point.ElementAtOrDefault(2)) }).ToArray();

        private void AddCircles(FamilySpec spec, JToken radius, JToken innerRadius, string[] center)
        {
            Circles.Add(new ProfileSketchCircle { Center = center, Radius = Formula(spec, radius) });
            if (innerRadius != null && innerRadius.Type != JTokenType.Null)
                Circles.Add(new ProfileSketchCircle { Center = center, Radius = Formula(spec, innerRadius) });
        }

        private static bool HasPoints(List<List<JToken>> points, int minimum) => points?.Count >= minimum && points.All(p => p != null && p.Count >= 2);

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool Constant(string formula, out double value) => double.TryParse(formula, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        private static string Negate(string a) => Constant(a, out double v) ? Number(-v) : $"-({a})";
        private static string Subtract(string a, string b) => Same(a, b) ? "0" : Sum(a, Negate(b));
        private static string Multiply(string a, string b)
        {
            if (a == "0" || b == "0") return "0";
            if (a == "1") return b;
            if (b == "1") return a;
            if (Constant(a, out double av) && Constant(b, out double bv)) return Number(av * bv);
            return $"({a}) * ({b})";
        }
        private static string Divide(string a, string b)
        {
            if (a == "0") return "0";
            if (b == "1") return a;
            if (Constant(a, out double av) && Constant(b, out double bv)) return Number(av / bv);
            return $"({a}) / ({b})";
        }
        private static string Sqrt(string a) => Constant(a, out double v) ? Number(Math.Sqrt(v)) : $"sqrt({a})";
        private static double Evaluate(SpecResolver resolver, string formula) => resolver.Eval(new JValue(formula));
        private static string Dot(string[] a, string[] b) => Sum(Multiply(a[0], b[0]), Multiply(a[1], b[1]));

        private static string[] Direction(SpecResolver resolver, string[] from, string[] to)
        {
            string dx = Subtract(to[0], from[0]), dy = Subtract(to[1], from[1]);
            if (dx == "0") return new[] { "0", Number(Math.Sign(Evaluate(resolver, dy))) };
            if (dy == "0") return new[] { Number(Math.Sign(Evaluate(resolver, dx))), "0" };
            string length = Sqrt(Sum(Multiply(dx, dx), Multiply(dy, dy)));
            return new[] { Divide(dx, length), Divide(dy, length) };
        }

        private static string[] Offset(string[] p, string[] direction, string length) =>
            new[] { Sum(p[0], Multiply(direction[0], length)), Sum(p[1], Multiply(direction[1], length)) };

        /// <summary>Generate the same tangent points as Curves.Fillet2D, as formulas rather than fixed coordinates.</summary>
        private void AddRoundedLoop(FamilySpec spec, IEnumerable<string[]> vertices)
        {
            var input = vertices.ToList();
            if (input.Count > 1 && input[0].Take(2).SequenceEqual(input.Last().Take(2), StringComparer.OrdinalIgnoreCase)) input.RemoveAt(input.Count - 1);
            var resolver = new SpecResolver(spec, spec.Types.FirstOrDefault());
            var points = new List<string[]>();
            var arcs = new Dictionary<int, string>();
            int Append(string[] p)
            {
                if (points.Count == 0 || !p.SequenceEqual(points.Last(), StringComparer.OrdinalIgnoreCase)) points.Add(p);
                return points.Count - 1;
            }
            for (int i = 0; i < input.Count; i++)
            {
                var p = input[i];
                string radius = p.ElementAtOrDefault(2) ?? "0";
                if (Evaluate(resolver, radius) <= 0) { Append(p.Take(2).ToArray()); continue; }
                var a = Direction(resolver, p, input[(i + input.Count - 1) % input.Count]);
                var b = Direction(resolver, p, input[(i + 1) % input.Count]);
                string dot = Dot(a, b);
                double angleDot = Evaluate(resolver, dot);
                if (angleDot < -1 + 1e-8) { Append(p.Take(2).ToArray()); continue; }
                if (angleDot >= 1 - 1e-8) throw new FormatException("a rounded profile folds back on itself");
                string tangent = Multiply(radius, Sqrt(Divide(Sum("1", dot), Subtract("1", dot))));
                int start = Append(Offset(p, a, tangent));
                Append(Offset(p, b, tangent));
                arcs[start] = radius;
            }
            AddLoop(points, arcs);
        }

        /// <summary>Formula form of Curves.Thicken, including inside/outside bend radii.</summary>
        private static List<string[]> SheetOutline(FamilySpec spec, List<string[]> center, string thickness, string bend)
        {
            var resolver = new SpecResolver(spec, spec.Types.FirstOrDefault());
            string half = Divide(thickness, "2");
            var directions = Enumerable.Range(0, center.Count - 1).Select(i => Direction(resolver, center[i], center[i + 1])).ToList();
            var left = new List<string[]>(); var right = new List<string[]>();
            for (int i = 0; i < center.Count; i++)
            {
                var p = center[i];
                string[] normal;
                string offset = half, lr = "0", rr = "0";
                if (i == 0 || i == center.Count - 1)
                {
                    var d = directions[i == 0 ? 0 : directions.Count - 1];
                    normal = new[] { Negate(d[1]), d[0] };
                }
                else
                {
                    var a = directions[i - 1]; var b = directions[i];
                    normal = new[] { Negate(Sum(a[1], b[1])), Sum(a[0], b[0]) };
                    offset = Divide(half, Sum("1", Dot(a, b)));
                    string cross = Subtract(Multiply(a[0], b[1]), Multiply(a[1], b[0]));
                    double turn = Evaluate(resolver, cross);
                    string radius = Evaluate(resolver, p.ElementAtOrDefault(2) ?? "0") > 0 ? p[2] : bend;
                    if (Math.Abs(turn) > 1e-9 && Evaluate(resolver, radius) > 0)
                    {
                        lr = turn > 0 ? Subtract(radius, half) : Sum(radius, half);
                        rr = turn > 0 ? Sum(radius, half) : Subtract(radius, half);
                    }
                }
                left.Add(Offset(p, normal, offset).Concat(new[] { lr }).ToArray());
                right.Add(Offset(p, normal, Negate(offset)).Concat(new[] { rr }).ToArray());
            }
            right.Reverse(); left.AddRange(right);
            return left;
        }

        private void AddLoop(IEnumerable<string[]> points, Dictionary<int, string> arcs = null)
        {
            var loop = new ProfileSketchLoop();
            foreach (var p in points)
                if (loop.Points.Count == 0 || !p.SequenceEqual(loop.Points.Last(), StringComparer.OrdinalIgnoreCase)) loop.Points.Add(p);
            if (loop.Points.Count > 1 && loop.Points[0].SequenceEqual(loop.Points.Last(), StringComparer.OrdinalIgnoreCase))
                loop.Points.RemoveAt(loop.Points.Count - 1);
            int count = loop.Points.Count;
            if (arcs != null) foreach (var arc in arcs) loop.Arcs[arc.Key] = arc.Value;
            for (int coordinate = 0; coordinate < 2; coordinate++)
            {
                var covered = new bool[count];
                for (int i = 0; i < count; i++)
                {
                    string expression = loop.Points[i][coordinate];
                    int next = (i + 1) % count;
                    if (covered[i] || covered[next] || loop.Arcs.ContainsKey(i) || !Same(expression, loop.Points[next][coordinate])) continue;
                    loop.Constraints.Add(new ProfileSketchCoordinate { Vertex = i, Coordinate = coordinate, Expression = expression, AlongEdge = true });
                    covered[i] = covered[next] = true;
                }
                // A long flat edge can be split into multiple sketch segments. Constrain any additional vertex
                // as well so every coordinate remains located even without inferred collinearity.
                for (int i = 0; i < count; i++)
                    if (!covered[i]) loop.Constraints.Add(new ProfileSketchCoordinate { Vertex = i, Coordinate = coordinate,
                        Expression = loop.Points[i][coordinate] });
            }
            Loops.Add(loop);
        }

        /// <summary>Keep a dimensional datum outside the signed coordinate range, including known types and size probes.</summary>
        public double Datum(FamilySpec spec, int coordinate)
        {
            var expressions = Loops.SelectMany(l => l.Points).Select(p => p[coordinate]).Distinct().ToList();
            expressions.AddRange(Circles.Select(c => c.Center[coordinate]));
            if (coordinate == 0 && RevolutionAxis != null) expressions.Add(RevolutionAxis);
            var roots = ParametricDesign.Roots(spec, expressions.Select(e => (JToken)new JValue(e)));
            double min = 0;
            void Include(TypeSpec type)
            {
                var resolver = new SpecResolver(spec, type);
                foreach (string expression in expressions)
                    try { min = Math.Min(min, resolver.Eval(new JValue(expression))); } catch (FormatException) { }
            }
            foreach (var type in spec.Types)
            {
                Include(type);
                foreach (var parameter in spec.Parameters.Where(p => roots.Contains(p.Name)))
                {
                    if (!FlexTestValues.TryValue(type, parameter, out double value)) continue;
                    foreach (double candidate in FlexTestValues.Candidates(spec, parameter, value))
                    {
                        var probe = new TypeSpec { Name = type.Name, Values = new Dictionary<string, JToken>(type.Values, StringComparer.OrdinalIgnoreCase) };
                        probe.Values[parameter.Name] = FlexTestValues.Token(parameter, candidate);
                        Include(probe);
                    }
                }
            }
            return Math.Min(-1000, min - 500);
        }
    }
}

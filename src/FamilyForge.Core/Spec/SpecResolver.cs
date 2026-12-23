using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Evaluates a spec for one type: parameter values, formulas, plane offsets and bounds, all in mm.</summary>
    public sealed class SpecResolver
    {
        private readonly FamilySpec _spec;
        private readonly TypeSpec _type;
        private readonly Dictionary<string, double> _values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Root, string Message)> _formulaIssues = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PlaneSpec> _planes;
        private readonly Dictionary<string, double> _planeCache = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _planeStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string TypeName { get; }
        public IReadOnlyDictionary<string, double> Values => _values;
        public IReadOnlyDictionary<string, (string Root, string Message)> FormulaIssues => _formulaIssues;

        public SpecResolver(FamilySpec spec, TypeSpec type = null)
        {
            _spec = spec;
            _type = type;
            TypeName = type?.Name ?? "(default)";
            _planes = new Dictionary<string, PlaneSpec>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in spec.Planes ?? new List<PlaneSpec>())
                if (!string.IsNullOrWhiteSpace(p.Name) && !_planes.ContainsKey(p.Name)) _planes[p.Name] = p;

            var parameters = spec.Parameters ?? new List<ParamSpec>();
            var formulas = parameters.Where(p => IsFormulaKind(p.Kind) && !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Formula))
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var p in parameters)
                if (IsFormulaKind(p.Kind) && !string.IsNullOrWhiteSpace(p.Name) && !formulas.ContainsKey(p.Name))
                {
                    if (TryNumber(p.Value, out double d)) _values[p.Name] = d;
                    else if (p.Kind == ParamKinds.YesNo) _values[p.Name] = BooleanValue(p.Value);
                }
            if (type?.Values != null)
                foreach (var kv in type.Values)
                    if (!formulas.ContainsKey(kv.Key))
                    {
                        if (TryNumber(kv.Value, out double d)) _values[kv.Key] = d;
                        else if (parameters.Any(p => p.Kind == ParamKinds.YesNo && string.Equals(p.Name, kv.Key, StringComparison.OrdinalIgnoreCase)))
                            _values[kv.Key] = BooleanValue(kv.Value);
                    }
            Lookups.Apply(spec, type, _values);
            foreach (var name in formulas.Keys) _values.Remove(name);
            var active = new List<string>();
            double? Calculate(string name)
            {
                if (!formulas.TryGetValue(name, out var f) || _values.ContainsKey(name)) return Lookup(name);
                if (_formulaIssues.TryGetValue(name, out var issue)) throw new FormulaDependencyException(issue.Root, issue.Message);
                int cycle = active.FindIndex(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
                if (cycle >= 0) throw new FormulaDependencyException(f.Name, "Circular formula dependency: " + string.Join(" -> ", active.Skip(cycle).Concat(new[] { f.Name })));
                active.Add(f.Name);
                try
                {
                    var syntax = FormulaSyntax.Parse(f.Formula);
                    foreach (var dependency in FormulaSyntax.Identifiers(syntax).Distinct(StringComparer.OrdinalIgnoreCase))
                        if (!Calculate(dependency).HasValue) throw new FormatException($"Unknown or nonnumeric parameter '{dependency}'");
                    double v = Expr.Evaluate(syntax, Calculate);
                    if (f.Kind == ParamKinds.YesNo) v = v != 0 ? 1 : 0;
                    _values[f.Name] = v;
                    return v;
                }
                catch (FormulaDependencyException e) { _formulaIssues[f.Name] = (e.Root, e.Message); throw; }
                catch (FormatException e) { _formulaIssues[f.Name] = (f.Name, e.Message); throw new FormulaDependencyException(f.Name, e.Message); }
                finally { active.RemoveAt(active.Count - 1); }
            }
            foreach (var f in formulas.Values)
                try { Calculate(f.Name); } catch (FormulaDependencyException) { /* reported by the validator */ }
        }

        private sealed class FormulaDependencyException : FormatException
        {
            public string Root { get; }
            public FormulaDependencyException(string root, string message) : base(message) { Root = root; }
        }

        private static double BooleanValue(JToken value)
        {
            string text = value?.ToString().Trim().ToLowerInvariant();
            return text == "no" || text == "false" || text == "off" || text == "0" ? 0 : 1;
        }

        public static bool IsNumericKind(string kind) =>
            kind == ParamKinds.Length || kind == ParamKinds.Angle || kind == ParamKinds.Number || kind == ParamKinds.Integer;

        public static bool IsFormulaKind(string kind) => IsNumericKind(kind) || kind == ParamKinds.YesNo;

        public double? Lookup(string name) => _values.TryGetValue(name, out double v) ? v : (double?)null;

        internal bool IsVisible(string parameter) => !string.IsNullOrEmpty(parameter) && Lookup(parameter).HasValue
            ? Lookup(parameter).Value != 0 : Visibility.IsOn(_spec, _type, parameter);

        public bool IsPlane(string name) => name != null && (_planes.ContainsKey(name) || BuiltInPlanes.TryGet(name, out _));

        public string PlaneAxis(string name)
        {
            if (BuiltInPlanes.TryGet(name, out string a)) return a;
            return _planes.TryGetValue(name, out var p) ? p.Axis : null;
        }

        public double PlaneOffset(string name)
        {
            if (BuiltInPlanes.TryGet(name, out _)) return 0;
            if (_planeCache.TryGetValue(name, out double c)) return c;
            if (!_planes.TryGetValue(name, out var p)) throw new FormatException($"Unknown plane '{name}'");
            if (!_planeStack.Add(name)) throw new FormatException($"Plane '{name}' refers to itself");
            try
            {
                double v = Eval(p.Offset, allowPlanes: false);
                _planeCache[name] = v;
                return v;
            }
            finally { _planeStack.Remove(name); }
        }

        /// <summary>A bound is a plane name, a number, or an expression of parameters.</summary>
        public double Bound(JToken t)
        {
            if (t != null && t.Type == JTokenType.String)
            {
                string s = t.Value<string>().Trim();
                if (IsPlane(s)) return PlaneOffset(s);
            }
            return Eval(t, allowPlanes: false);
        }

        public double Eval(JToken t, bool allowPlanes = true)
        {
            if (t == null || t.Type == JTokenType.Null) throw new FormatException("Missing value");
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return t.Value<double>();
            if (t.Type == JTokenType.String)
            {
                string s = t.Value<string>().Trim();
                if (allowPlanes && IsPlane(s)) return PlaneOffset(s);
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                return Expr.Eval(s, Lookup);
            }
            throw new FormatException($"Expected a number or expression, got {t.Type}");
        }

        public static bool TryNumber(JToken t, out double d)
        {
            d = 0;
            if (t == null) return false;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) { d = t.Value<double>(); return true; }
            if (t.Type == JTokenType.Boolean) { d = t.Value<bool>() ? 1 : 0; return true; }
            if (t.Type == JTokenType.String)
                return double.TryParse(t.Value<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
            return false;
        }

        // ---------- Resolved geometry ----------

        /// <summary>The solid and its repeated copies (ids "id", "id#2", "id#3", …).</summary>
        public List<ResolvedSolid> ResolveAll(SolidSpec s)
        {
            var first = Resolve(s);
            var list = new List<ResolvedSolid> { first };
            if (s.Repeat == null) return list;
            int count = (int)Math.Round(Eval(s.Repeat.Count));
            if (count < 1 || count > 200) throw new FormatException("'repeat.count' must be 1-200");
            if (s.Repeat.IsCircular)
            {
                var (ax, center, stepDeg) = CircularRepeatParams(s.Repeat, $"Solid '{s.Id}'");
                for (int k = 1; k < count; k++)
                {
                    var copy = Resolve(s);
                    copy.Id = $"{s.Id}#{k + 1}";
                    copy.RotateAround(ax, center, stepDeg * k);
                    list.Add(copy);
                }
                return list;
            }
            var step = new[] { Eval(Req(s.Repeat.Step, 0, "repeat.step")), Eval(Req(s.Repeat.Step, 1, "repeat.step")), Eval(Req(s.Repeat.Step, 2, "repeat.step")) };
            for (int k = 1; k < count; k++)
            {
                var copy = Resolve(s);
                copy.Id = $"{s.Id}#{k + 1}";
                copy.Translate(step[0] * k, step[1] * k, step[2] * k);
                list.Add(copy);
            }
            return list;
        }

        public (int ax, double[] center, double stepDeg) CircularRepeatParams(RepeatSpec rep, string owner)
        {
            string axisName = (rep.Axis ?? "").Trim().ToLowerInvariant();
            if (axisName != "x" && axisName != "y" && axisName != "z")
                throw new FormatException($"{owner}: circular 'repeat.axis' must be x, y or z.");
            int ax = AxisIndex(axisName);
            double[] center;
            if (rep.Center == null || rep.Center.Count == 0) center = new[] { 0.0, 0.0, 0.0 };
            else
            {
                if (rep.Center.Count != 3) throw new FormatException($"{owner}: circular 'repeat.center' needs 3 coordinates [x, y, z].");
                center = new[] { Bound(rep.Center[0]), Bound(rep.Center[1]), Bound(rep.Center[2]) };
            }
            int count = (int)Math.Round(Eval(rep.Count, false));
            double totalDeg = rep.Angle == null || rep.Angle.Type == JTokenType.Null ? 360.0 : Eval(rep.Angle, false);
            if (Math.Abs(totalDeg) < 1e-6 || Math.Abs(totalDeg) > 360.0 + 1e-6)
                throw new FormatException($"{owner}: circular 'repeat.angle' must be between -360 and 360 degrees (non-zero).");
            double stepDeg = RadialPatterns.MemberAngle(totalDeg, count);
            return (ax, center, stepDeg);
        }

        public static (double u, double v) RotatePlane2D(int ax, double u, double v, double cu, double cv, double deg)
        {
            double rad = (ax == 1 ? -deg : deg) * Math.PI / 180.0;
            double c = Math.Cos(rad), s = Math.Sin(rad);
            double du = u - cu, dv = v - cv;
            return (cu + du * c - dv * s, cv + du * s + dv * c);
        }

        public static double[] RotatePoint3D(double[] pt, int ax, double[] center, double deg)
        {
            int[] o = OtherAxes(ax);
            var (u, v) = RotatePlane2D(ax, pt[o[0]], pt[o[1]], center[o[0]], center[o[1]], deg);
            var res = new[] { pt[0], pt[1], pt[2] };
            res[o[0]] = Math.Round(u, 6);
            res[o[1]] = Math.Round(v, 6);
            return res;
        }

        public ResolvedSolid Resolve(SolidSpec s)
        {
            var r = ResolveShape(s);
            if (s.Rotate != null)
            {
                r.RotAxis = AxisIndex(s.Rotate.Axis ?? "z");
                var a = s.Rotate.About;
                r.RotAbout = new[] { 0, 1, 2 }.Select(i => a != null && i < a.Count ? Eval(a[i]) : 0.0).ToArray();
                if (s.Rotate.Angle == null) throw new FormatException($"Solid '{s.Id}': 'rotate' needs an 'angle' in degrees.");
                r.RotDeg = Eval(s.Rotate.Angle, false);
            }
            return r;
        }

        private ResolvedSolid ResolveShape(SolidSpec s)
        {
            var r = new ResolvedSolid { Id = s.Id, SourceId = s.Id, Kind = s.Kind, Material = s.Material, IsVoid = s.IsVoid, Group = s.Group };
            switch (s.Kind)
            {
                case SolidKinds.Box:
                    r.Min = new[] { Bound(Req(s.X, 0, "x")), Bound(Req(s.Y, 0, "y")), Bound(Req(s.Z, 0, "z")) };
                    r.Max = new[] { Bound(Req(s.X, 1, "x")), Bound(Req(s.Y, 1, "y")), Bound(Req(s.Z, 1, "z")) };
                    r.Fillet = Opt(s.Fillet);
                    break;
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                {
                    r.Axis = string.IsNullOrEmpty(s.Axis) ? "z" : s.Axis;
                    double c0 = Eval(Req(s.Center, 0, "center")), c1 = Eval(Req(s.Center, 1, "center"));
                    r.RangeStart = Bound(Req(s.Range, 0, "range")); r.RangeEnd = Bound(Req(s.Range, 1, "range"));
                    r.Center = new[] { c0, c1 };
                    r.InnerRadius = Opt(s.InnerRadius);
                    double reach;
                    if (s.Kind == SolidKinds.Cylinder) { r.Radius = Eval(s.Radius); reach = r.Radius; }
                    else
                    {
                        r.Sides = s.Sides == null ? 6 : (int)Math.Round(Eval(s.Sides));
                        if (r.Sides < 3 || r.Sides > 64) throw new FormatException("'sides' must be 3-64");
                        double corner = s.AcrossFlats != null ? Eval(s.AcrossFlats) / 2 / Math.Cos(Math.PI / r.Sides) : Eval(s.Radius);
                        r.Radius = corner;
                        r.Rotation = Opt(s.Rotation);
                        // Vertices relative to the centre, in the two other axes. Rotation 0 puts a flat facing +u.
                        r.Points = new List<double[]>();
                        for (int i = 0; i < r.Sides; i++)
                        {
                            double a = (r.Rotation * Math.PI / 180) + Math.PI / r.Sides + i * 2 * Math.PI / r.Sides;
                            r.Points.Add(new[] { corner * Math.Cos(a), corner * Math.Sin(a), 0 });
                        }
                        reach = corner;
                    }
                    int ax = AxisIndex(r.Axis); int[] o = OtherAxes(ax);
                    r.Min = new double[3]; r.Max = new double[3];
                    r.Min[ax] = Math.Min(r.RangeStart, r.RangeEnd); r.Max[ax] = Math.Max(r.RangeStart, r.RangeEnd);
                    r.Min[o[0]] = c0 - reach; r.Max[o[0]] = c0 + reach;
                    r.Min[o[1]] = c1 - reach; r.Max[o[1]] = c1 + reach;
                    break;
                }
                case SolidKinds.Extrude:
                {
                    r.Plane = string.IsNullOrEmpty(s.Plane) ? "xy" : s.Plane;
                    r.Points = Uvr(s.Profile, "profile");
                    if (s.Thickness != null)
                    {
                        double t = Eval(s.Thickness);
                        r.Points = Curves.Thicken(r.Points, t, s.Bend == null ? 1.5 * t : Eval(s.Bend)); // default: inner radius = thickness
                    }
                    r.Holes = (s.Holes ?? new List<List<List<JToken>>>()).Select(h => Uvr(h, "hole")).ToList();
                    r.RangeStart = Bound(Req(s.Range, 0, "range")); r.RangeEnd = Bound(Req(s.Range, 1, "range"));
                    int[] uv = PlaneAxes(r.Plane); int n = NormalAxis(r.Plane);
                    r.Min = new double[3]; r.Max = new double[3];
                    r.Min[uv[0]] = r.Points.Min(p => p[0]); r.Max[uv[0]] = r.Points.Max(p => p[0]);
                    r.Min[uv[1]] = r.Points.Min(p => p[1]); r.Max[uv[1]] = r.Points.Max(p => p[1]);
                    r.Min[n] = Math.Min(r.RangeStart, r.RangeEnd); r.Max[n] = Math.Max(r.RangeStart, r.RangeEnd);
                    break;
                }
                case SolidKinds.Revolve:
                {
                    r.Axis = string.IsNullOrEmpty(s.Axis) ? "z" : s.Axis;
                    double c0 = s.Center != null && s.Center.Count > 0 ? Eval(s.Center[0]) : 0;
                    double c1 = s.Center != null && s.Center.Count > 1 ? Eval(s.Center[1]) : 0;
                    r.Center = new[] { c0, c1 };
                    if ((s.Profile == null || s.Profile.Count < 3) && s.Radius != null && s.Bend != null)
                    {
                        // A tube: a round section (radius, optional innerRadius) whose centre sits 'bend' from the axis, turned by angle.
                        // The points are an outer-ring polygon for previews; Revit gets true circles.
                        r.TubeBend = Eval(s.Bend); r.TubeRadius = Eval(s.Radius); r.TubeInner = Opt(s.InnerRadius);
                        r.TubeH = s.Range != null && s.Range.Count > 0 ? Eval(s.Range[0]) : 0;
                        r.Points = new List<double[]>();
                        for (int i = 0; i < 24; i++)
                        {
                            double t = 2 * Math.PI * i / 24;
                            r.Points.Add(new[] { r.TubeBend + r.TubeRadius * Math.Cos(t), r.TubeH + r.TubeRadius * Math.Sin(t) });
                        }
                    }
                    else
                        r.Points = (s.Profile ?? new List<List<JToken>>())
                            .Select(pt => new[] { Eval(Req(pt, 0, "profile")), Eval(Req(pt, 1, "profile")) }).ToList();
                    r.AngleStart = s.Angle != null && s.Angle.Count > 0 ? Eval(s.Angle[0]) : 0;
                    r.AngleEnd = s.Angle != null && s.Angle.Count > 1 ? Eval(s.Angle[1]) : 360;
                    double rmax = r.Points.Max(p => p[0]);
                    int ax = AxisIndex(r.Axis); int[] o = OtherAxes(ax);
                    r.Min = new double[3]; r.Max = new double[3];
                    r.Min[ax] = r.Points.Min(p => p[1]); r.Max[ax] = r.Points.Max(p => p[1]);
                    r.Min[o[0]] = c0 - rmax; r.Max[o[0]] = c0 + rmax;
                    r.Min[o[1]] = c1 - rmax; r.Max[o[1]] = c1 + rmax;
                    break;
                }
                case SolidKinds.Loft:
                {
                    var secs = s.Sections != null && s.Sections.Count > 0 ? s.Sections : new List<LoftSection> { s.Bottom, s.Top };
                    if (secs.Count < 2) throw new FormatException("A loft needs at least 2 sections");
                    r.Sections = secs.Select((x, i) => ResolveSection(x, i == 0 ? "bottom" : i == secs.Count - 1 ? "top" : $"section {i + 1}", needZ: true)).ToList();
                    r.LoftBottom = r.Sections[0].S; r.LoftTop = r.Sections[r.Sections.Count - 1].S;
                    r.Min = new double[3]; r.Max = new double[3];
                    for (int i = 0; i < 2; i++)
                    {
                        r.Min[i] = r.Sections.Min(x => x.MinXY[i]);
                        r.Max[i] = r.Sections.Max(x => x.MaxXY[i]);
                    }
                    r.Min[2] = r.Sections.Min(x => x.S[4]); r.Max[2] = r.Sections.Max(x => x.S[4]);
                    break;
                }
                case SolidKinds.Sweep:
                {
                    r.Path = Xyz(s.Path, "path");
                    if (r.Path.Count < 2) throw new FormatException("'path' needs at least 2 points");
                    double half;
                    if (s.Profile != null && s.Profile.Count >= 3)
                    {
                        r.Points = Uvr(s.Profile, "profile");
                        half = r.Points.Max(p => Math.Max(Math.Abs(p[0]), Math.Abs(p[1])));
                    }
                    else if (s.Size != null && s.Size.Count >= 2) { r.ProfileSize = new[] { Eval(s.Size[0]), Eval(s.Size[1]) }; half = Math.Max(r.ProfileSize[0], r.ProfileSize[1]) / 2; }
                    else { r.Radius = Eval(s.Radius); r.InnerRadius = Opt(s.InnerRadius); half = r.Radius; }
                    r.Bend = s.Bend == null || s.Bend.Type == JTokenType.Null ? half * 2 : Eval(s.Bend);
                    BoundsFromPath(r, half);
                    break;
                }
                case SolidKinds.SweptBlend:
                {
                    r.Path = Xyz(s.Path, "path");
                    if (r.Path.Count < 2 || r.Path.Count > 3) throw new FormatException("a swept blend path needs 2 points (straight) or 3 points (arc)");
                    r.Sections = new List<ResolvedSection> { ResolveSection(s.Start, "start", needZ: false), ResolveSection(s.End, "end", needZ: false) };
                    double half = r.Sections.Max(x => Math.Max(x.S[2], x.S[3]) / 2);
                    BoundsFromPath(r, half);
                    break;
                }
                default:
                    throw new FormatException($"Unknown solid kind '{s.Kind}'");
            }
            return r;
        }

        private static void BoundsFromPath(ResolvedSolid r, double half)
        {
            r.Min = new double[3]; r.Max = new double[3];
            for (int i = 0; i < 3; i++) { r.Min[i] = r.Path.Min(p => p[i]) - half; r.Max[i] = r.Path.Max(p => p[i]) + half; }
        }

        private double Opt(JToken t) => t == null || t.Type == JTokenType.Null ? 0 : Eval(t);

        private List<double[]> Uvr(List<List<JToken>> pts, string name) =>
            (pts ?? new List<List<JToken>>()).Select(pt => new[]
            {
                Eval(Req(pt, 0, name)), Eval(Req(pt, 1, name)),
                pt.Count > 2 && pt[2] != null && pt[2].Type != JTokenType.Null ? Eval(pt[2]) : 0,
            }).ToList();

        private List<double[]> Xyz(List<List<JToken>> pts, string name) =>
            (pts ?? new List<List<JToken>>()).Select(pt => new[] { Eval(Req(pt, 0, name)), Eval(Req(pt, 1, name)), Eval(Req(pt, 2, name)) }).ToList();

        /// <summary>S = [cx, cy, w, d, z, r]; r > 0 = circle; Poly (absolute [x, y, r]) for polygon sections.</summary>
        private ResolvedSection ResolveSection(LoftSection sec, string label, bool needZ)
        {
            if (sec == null) throw new FormatException($"Missing section '{label}'");
            double cx = sec.Center != null && sec.Center.Count > 0 ? Eval(sec.Center[0]) : 0;
            double cy = sec.Center != null && sec.Center.Count > 1 ? Eval(sec.Center[1]) : 0;
            double z = needZ ? Bound(sec.Z) : 0;
            var rs = new ResolvedSection();
            if (sec.Profile != null && sec.Profile.Count >= 3)
            {
                rs.Poly = Uvr(sec.Profile, label + ".profile");
                double minX = rs.Poly.Min(p => p[0]), maxX = rs.Poly.Max(p => p[0]), minY = rs.Poly.Min(p => p[1]), maxY = rs.Poly.Max(p => p[1]);
                rs.S = new[] { (minX + maxX) / 2, (minY + maxY) / 2, maxX - minX, maxY - minY, z, 0 };
            }
            else if (sec.Radius != null && sec.Radius.Type != JTokenType.Null)
            {
                double rad = Eval(sec.Radius);
                rs.S = new[] { cx, cy, 2 * rad, 2 * rad, z, rad };
            }
            else rs.S = new[] { cx, cy, Eval(Req(sec.Size, 0, label + ".size")), Eval(Req(sec.Size, 1, label + ".size")), z, 0 };
            return rs;
        }

        private static T Req<T>(List<T> list, int i, string name) where T : class
        {
            if (list == null || list.Count <= i || list[i] == null) throw new FormatException($"'{name}' needs at least {i + 1} values");
            return list[i];
        }

        public static int AxisIndex(string axis) => axis == "x" ? 0 : axis == "y" ? 1 : 2;
        public static int[] OtherAxes(int ax) => ax == 0 ? new[] { 1, 2 } : ax == 1 ? new[] { 0, 2 } : new[] { 0, 1 };
        public static int[] PlaneAxes(string plane) => plane == "xz" ? new[] { 0, 2 } : plane == "yz" ? new[] { 1, 2 } : new[] { 0, 1 };
        public static int NormalAxis(string plane) => plane == "xz" ? 1 : plane == "yz" ? 0 : 2;
    }

    public class ResolvedSection
    {
        /// <summary>[cx, cy, w, d, z, r]</summary>
        public double[] S;
        /// <summary>Polygon section: absolute [x, y, cornerRadius] points, or null.</summary>
        public List<double[]> Poly;
        public double[] MinXY => Poly != null ? new[] { Poly.Min(p => p[0]), Poly.Min(p => p[1]) } : new[] { S[0] - S[2] / 2, S[1] - S[3] / 2 };
        public double[] MaxXY => Poly != null ? new[] { Poly.Max(p => p[0]), Poly.Max(p => p[1]) } : new[] { S[0] + S[2] / 2, S[1] + S[3] / 2 };
    }

    public class ResolvedSolid
    {
        public bool Hidden;
        public string SourceId;
        public string Id, Kind, Material, Group, Axis, Plane;
        public bool IsVoid;
        public double[] Min, Max, Center, LoftBottom, LoftTop;
        /// <summary>Original box bounds before a repeated copy's rotation changes its world envelope.</summary>
        public double[] BoxLocalMin, BoxLocalMax;
        public double[] BoxMin => BoxLocalMin ?? Min;
        public double[] BoxMax => BoxLocalMax ?? Max;
        public double Radius, InnerRadius, RangeStart, RangeEnd, Fillet, Bend, Rotation, AngleStart, AngleEnd = 360;
        /// <summary>Revolved tube (elbows): centre-line radius, section radius, inner radius (0 = solid) and height along the axis.</summary>
        public double TubeBend, TubeRadius, TubeInner, TubeH;
        public int Sides;
        /// <summary>extrude/sweep profile [u, v, cornerRadius]; revolve [r, h]; polygon vertices relative to the centre.</summary>
        public List<double[]> Points;
        public List<List<double[]>> Holes;
        /// <summary>sweep / swept blend path [x, y, z].</summary>
        public List<double[]> Path;
        public double[] ProfileSize;
        /// <summary>loft sections (2+), or the start and end of a swept blend.</summary>
        public List<ResolvedSection> Sections;
        public double[] Size => new[] { Max[0] - Min[0], Max[1] - Min[1], Max[2] - Min[2] };
        /// <summary>Set when the solid is turned: axis (0 x, 1 y, 2 z; -1 none), pivot and degrees. Min/Max and the shape stay unturned.</summary>
        public int RotAxis = -1;
        public double[] RotAbout;
        public double RotDeg;
        /// <summary>Set for parts of a nested family: its id, insertion point and rotation about z (degrees). Min/Max are already placed.</summary>
        public string NestId;
        public double[] NestAt;
        public double NestRotation;
        public int NestRadialAxis = -1;
        public double NestRadialDeg;
        /// <summary>The part in the component's own coordinates (for drawing with the nest transform).</summary>
        public ResolvedSolid Local;

        /// <summary>Move a resolved copy (used by repeat).</summary>
        public void Translate(double dx, double dy, double dz)
        {
            var d = new[] { dx, dy, dz };
            for (int i = 0; i < 3; i++) { Min[i] += d[i]; Max[i] += d[i]; }
            if (RotAbout != null) RotAbout = new[] { RotAbout[0] + d[0], RotAbout[1] + d[1], RotAbout[2] + d[2] };
            switch (Kind)
            {
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                case SolidKinds.Revolve:
                {
                    int ax = SpecResolver.AxisIndex(Axis ?? "z"); int[] o = SpecResolver.OtherAxes(ax);
                    Center = new[] { Center[0] + d[o[0]], Center[1] + d[o[1]] };
                    if (Kind == SolidKinds.Revolve) Points = Points.Select(p => new[] { p[0], p[1] + d[ax] }).ToList();
                    else { RangeStart += d[ax]; RangeEnd += d[ax]; }
                    break;
                }
                case SolidKinds.Extrude:
                {
                    int[] uv = SpecResolver.PlaneAxes(Plane); int n = SpecResolver.NormalAxis(Plane);
                    Points = Points.Select(p => new[] { p[0] + d[uv[0]], p[1] + d[uv[1]], p[2] }).ToList();
                    Holes = Holes?.Select(h => h.Select(p => new[] { p[0] + d[uv[0]], p[1] + d[uv[1]], p[2] }).ToList()).ToList();
                    RangeStart += d[n]; RangeEnd += d[n];
                    break;
                }
                case SolidKinds.Loft:
                    foreach (var sec in Sections)
                    {
                        sec.S = new[] { sec.S[0] + dx, sec.S[1] + dy, sec.S[2], sec.S[3], sec.S[4] + dz, sec.S[5] };
                        sec.Poly = sec.Poly?.Select(p => new[] { p[0] + dx, p[1] + dy, p[2] }).ToList();
                    }
                    LoftBottom = Sections[0].S; LoftTop = Sections[Sections.Count - 1].S;
                    break;
                case SolidKinds.Sweep:
                case SolidKinds.SweptBlend:
                    Path = Path.Select(p => new[] { p[0] + dx, p[1] + dy, p[2] + dz }).ToList();
                    break;
            }
        }

        /// <summary>Rotate a resolved copy around an axis and 3D centre point (used by circular repeat).</summary>
        public void RotateAround(int ax, double[] center, double deg)
        {
            if (Math.Abs(deg) < 1e-9) return;
            if ((Kind == SolidKinds.Cylinder || Kind == SolidKinds.Polygon) && SpecResolver.AxisIndex(Axis ?? "z") == ax)
            {
                int[] o = SpecResolver.OtherAxes(ax);
                var (nu, nv) = SpecResolver.RotatePlane2D(ax, Center[0], Center[1], center[o[0]], center[o[1]], deg);
                Center = new[] { Math.Round(nu, 6), Math.Round(nv, 6) };
                if (Kind == SolidKinds.Polygon)
                {
                    Rotation += (ax == 1 ? -deg : deg);
                    Points = Points.Select(p =>
                    {
                        var (pu, pv) = SpecResolver.RotatePlane2D(ax, p[0], p[1], 0, 0, deg);
                        return new[] { Math.Round(pu, 6), Math.Round(pv, 6), p.Length > 2 ? p[2] : 0 };
                    }).ToList();
                }
                Min[o[0]] = Center[0] - Radius; Max[o[0]] = Center[0] + Radius;
                Min[o[1]] = Center[1] - Radius; Max[o[1]] = Center[1] + Radius;
                return;
            }

            var bmin = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            var bmax = new[] { double.MinValue, double.MinValue, double.MinValue };
            if (Kind == SolidKinds.Box && BoxLocalMin == null)
            {
                BoxLocalMin = (double[])Min.Clone();
                BoxLocalMax = (double[])Max.Clone();
            }
            for (int ix = 0; ix < 2; ix++)
                for (int iy = 0; iy < 2; iy++)
                    for (int iz = 0; iz < 2; iz++)
                    {
                        var p = SpecResolver.RotatePoint3D(new[] { ix == 0 ? Min[0] : Max[0], iy == 0 ? Min[1] : Max[1], iz == 0 ? Min[2] : Max[2] }, ax, center, deg);
                        for (int i = 0; i < 3; i++) { bmin[i] = Math.Min(bmin[i], p[i]); bmax[i] = Math.Max(bmax[i], p[i]); }
                    }
            Min = bmin; Max = bmax;
            if (RotAxis == ax && RotAbout != null && Math.Abs(RotAbout[0] - center[0]) < 1e-6 && Math.Abs(RotAbout[1] - center[1]) < 1e-6 && Math.Abs(RotAbout[2] - center[2]) < 1e-6)
                RotDeg += deg;
            else if (RotAxis < 0)
            {
                RotAxis = ax; RotAbout = new[] { center[0], center[1], center[2] }; RotDeg = deg;
            }
        }
    }
}

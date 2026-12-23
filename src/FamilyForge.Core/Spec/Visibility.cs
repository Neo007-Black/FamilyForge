using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>A plan symbol with numbers in place of expressions (mm, on the floor).</summary>
    public sealed class ResolvedSymbol
    {
        public string Id;
        /// <summary>"lines" (Points, Closed), "arc" (Center, Radius, A0, A1 in degrees; full circle when A1 - A0 = 360) or "mask" (closed Points).</summary>
        public string Kind;
        public List<double[]> Points;
        public bool Closed;
        public double[] Center;
        public double Radius, A0, A1;
        /// <summary>A filled or masking circle or pie (Center, Radius, A0, A1): Revit draws its arc exactly; Points sample it for the preview.</summary>
        public bool Sector;
        /// <summary>text: the words and letter height (mm on paper).</summary>
        public string Text;
        public double TextHeight;
        public List<string> Detail;
        public string Visible;
    }

    /// <summary>Revit visibility settings for parts and plan symbols, shared by the validator, preview and builder.</summary>
    public static class Visibility
    {
        public static readonly string[] Levels = { "coarse", "medium", "fine" };
        public static readonly string[] ViewNames = { "plan", "front", "side" };
        public static readonly string[] SymbolKinds = { "line", "polyline", "rect", "circle", "arc", "mask", "filled", "text" };

        /// <summary>Lower-case, accept common synonyms, drop unknowns; null when it means "everywhere".</summary>
        public static List<string> Clean(List<string> list, string[] allowed)
        {
            if (list == null) return null;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["top"] = "plan", ["rcp"] = "plan", ["bottom"] = "plan", ["back"] = "front", ["left"] = "side", ["right"] = "side",
                ["frontback"] = "front", ["leftright"] = "side",
            };
            var outList = new List<string>();
            foreach (var raw in list)
            {
                string v = (raw ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("/", "");
                if (map.TryGetValue(v, out var m)) v = m;
                if (allowed.Contains(v) && !outList.Contains(v)) outList.Add(v);
            }
            return outList.Count == 0 || outList.Count == allowed.Length ? null : allowed.Where(outList.Contains).ToList();
        }

        public static void Normalize(FamilySpec s)
        {
            foreach (var x in s.Solids)
            {
                if (x.Detail != null) x.Detail = Clean(x.Detail, Levels);
                if (x.Views != null) x.Views = Clean(x.Views, ViewNames);
                if (x.Visible != null && string.IsNullOrWhiteSpace(x.Visible)) x.Visible = null;
                x.Subcategory = string.IsNullOrWhiteSpace(x.Subcategory) ? null : x.Subcategory.Trim();
            }
            if (s.Symbols == null) return;
            s.Symbols.RemoveAll(y => y == null);
            foreach (var y in s.Symbols)
            {
                y.Kind = (y.Kind ?? "line").Trim().ToLowerInvariant();
                if (y.Kind == "rectangle") y.Kind = "rect";
                if (y.Kind == "lines") y.Kind = "polyline";
                if (y.Detail != null) y.Detail = Clean(y.Detail, Levels);
                if (y.Visible != null && string.IsNullOrWhiteSpace(y.Visible)) y.Visible = null;
            }
            if (s.Symbols.Count == 0) s.Symbols = null;
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            var yesNo = new HashSet<string>(s.Parameters.Where(p => p.Kind == ParamKinds.YesNo).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            void CheckVisible(string label, string name)
            {
                if (name == null) return;
                if (!yesNo.Contains(name))
                    r.Errors.Add($"{label}: 'visible' must name a yes/no parameter; '{name}' is not one. Add {{ \"name\": \"{name}\", \"kind\": \"yesno\", \"value\": true }}.");
            }
            var subs = s.Solids.Where(x => !string.IsNullOrWhiteSpace(x.Subcategory)).Select(x => x.Subcategory.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (subs.Count > 12) r.Warnings.Add($"{subs.Count} subcategories is a lot; most families use 2-5 (Hardware, Glass, Frame…).");
            foreach (var n in subs)
                if (n.Length > 60 || n.IndexOfAny(new[] { '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~', ':', '\\' }) >= 0)
                    r.Errors.Add($"Subcategory '{n}': use a short name without {{ }} [ ] | ; < > ? ` ~ : \\.");
            foreach (var x in s.Solids)
            {
                if (x.IsVoid && x.Subcategory != null) r.Warnings.Add($"Solid '{x.Id}': voids have no subcategory; ignored.");
                CheckVisible($"Solid '{x.Id}'", x.Visible);
                if (x.IsVoid && (x.Detail != null || x.Views != null || x.Visible != null))
                    r.Warnings.Add($"Solid '{x.Id}': voids have no visibility settings in Revit; 'detail', 'views' and 'visible' are ignored.");
            }
            if (s.Symbols == null) return;
            if (s.Symbols.Count > 200) r.Errors.Add($"Too many plan symbols ({s.Symbols.Count}); the limit is 200.");
            var res = new SpecResolver(s, s.Types.FirstOrDefault());
            for (int i = 0; i < s.Symbols.Count; i++)
            {
                var y = s.Symbols[i];
                string label = $"Symbol '{y.Id ?? (i + 1).ToString()}'";
                if (!SymbolKinds.Contains(y.Kind)) { r.Errors.Add($"{label}: 'kind' must be one of {string.Join(", ", SymbolKinds)}."); continue; }
                CheckVisible(label, y.Visible);
                try { Resolve(y, res, label); }
                catch (FormatException e) { r.Errors.Add(e.Message); }
            }
        }

        public static List<ResolvedSymbol> ResolveAll(FamilySpec s, SpecResolver res)
        {
            var list = new List<ResolvedSymbol>();
            if (s.Symbols == null) return list;
            for (int i = 0; i < s.Symbols.Count; i++)
            {
                try { list.Add(Resolve(s.Symbols[i], res, $"Symbol '{s.Symbols[i].Id ?? (i + 1).ToString()}'")); }
                catch (FormatException) { /* reported by the validator */ }
            }
            return list;
        }

        public static ResolvedSymbol Resolve(SymbolSpec y, SpecResolver res, string label)
        {
            var o = new ResolvedSymbol { Id = y.Id, Detail = y.Detail, Visible = y.Visible };
            double[] Pt(List<JToken> p, string what)
            {
                if (p == null || p.Count < 2) throw new FormatException($"{label}: {what} must be [x, y].");
                return new[] { res.Eval(p[0]), res.Eval(p[1]) };
            }
            double Pos(JToken t, string what)
            {
                if (t == null) throw new FormatException($"{label}: '{what}' is required.");
                double v = res.Eval(t, false);
                if (v < 1) throw new FormatException($"{label}: '{what}' must be at least 1 mm.");
                return v;
            }
            switch (y.Kind)
            {
                case "text":
                    if (string.IsNullOrWhiteSpace(y.Text)) throw new FormatException($"{label}: 'text' is empty.");
                    o.Kind = "text"; o.Text = y.Text.Trim(); o.TextHeight = y.Height ?? 2.5;
                    o.Center = Pt(y.Center ?? new List<JToken> { 0, 0 }, "'center'");
                    if (o.TextHeight < 0.5 || o.TextHeight > 50) throw new FormatException($"{label}: 'height' must be 0.5-50 mm.");
                    break;
                case "mask" when y.Points == null && y.Radius != null:
                case "filled" when y.Points == null && y.Radius != null:
                {
                    // A filled circle, or a pie from 'angle' [start, end] (degrees, 0 = +x, counter-clockwise): e.g. the right half [-90, 90].
                    o.Kind = y.Kind; o.Sector = true; o.Closed = true;
                    o.Center = Pt(y.Center ?? new List<JToken> { 0, 0 }, "'center'");
                    o.Radius = Pos(y.Radius, "radius");
                    o.A0 = 0; o.A1 = 360;
                    if (y.Angle != null && y.Angle.Count >= 2)
                    {
                        o.A0 = res.Eval(y.Angle[0], false); o.A1 = res.Eval(y.Angle[1], false);
                        if (o.A1 <= o.A0) o.A1 += 360;
                        if (o.A1 - o.A0 < 1 || o.A1 - o.A0 > 360) throw new FormatException($"{label}: the filled arc must sweep between 1° and 360°.");
                    }
                    o.Points = SectorPoints(o.Center, o.Radius, o.A0, o.A1);
                    break;
                }
                case "line":
                case "polyline":
                case "mask":
                case "filled":
                {
                    bool area = y.Kind == "mask" || y.Kind == "filled";
                    if (y.Points == null || y.Points.Count < (area ? 3 : 2))
                        throw new FormatException($"{label}: 'points' needs at least {(area ? 3 : 2)} [x, y] points" + (area ? ", or give 'center' and 'radius' (and 'angle') for a filled circle or pie." : "."));
                    if (y.Kind == "line" && y.Points.Count != 2) throw new FormatException($"{label}: a line has exactly 2 points; use polyline for more.");
                    o.Kind = area ? y.Kind : "lines";
                    o.Points = y.Points.Select(p => Pt(p, "each point")).ToList();
                    o.Closed = area || (y.Kind == "polyline" && y.Closed == true);
                    for (int k = 1; k < o.Points.Count + (o.Closed ? 1 : 0); k++)
                    {
                        var a = o.Points[k - 1]; var b = o.Points[k % o.Points.Count];
                        if (Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])) < 1)
                            throw new FormatException($"{label}: two neighbouring points are closer than 1 mm.");
                    }
                    break;
                }
                case "rect":
                {
                    var c = Pt(y.Center ?? new List<JToken> { 0, 0 }, "'center'");
                    if (y.Size == null || y.Size.Count < 2) throw new FormatException($"{label}: 'size' must be [width, depth].");
                    double w = Pos(y.Size[0], "size"), d = Pos(y.Size[1], "size");
                    o.Kind = "lines"; o.Closed = true;
                    o.Points = new List<double[]>
                    {
                        new[] { c[0] - w / 2, c[1] - d / 2 }, new[] { c[0] + w / 2, c[1] - d / 2 },
                        new[] { c[0] + w / 2, c[1] + d / 2 }, new[] { c[0] - w / 2, c[1] + d / 2 },
                    };
                    break;
                }
                case "circle":
                case "arc":
                    o.Kind = "arc";
                    o.Center = Pt(y.Center ?? new List<JToken> { 0, 0 }, "'center'");
                    o.Radius = Pos(y.Radius, "radius");
                    if (y.Kind == "circle") { o.A0 = 0; o.A1 = 360; }
                    else
                    {
                        if (y.Angle == null || y.Angle.Count < 2) throw new FormatException($"{label}: 'angle' must be [start, end] in degrees.");
                        o.A0 = res.Eval(y.Angle[0], false); o.A1 = res.Eval(y.Angle[1], false);
                        if (o.A1 <= o.A0) o.A1 += 360;
                        if (o.A1 - o.A0 < 0.5 || o.A1 - o.A0 > 360) throw new FormatException($"{label}: the arc must sweep between 0.5° and 360°.");
                        if (o.A1 - o.A0 < 180 && 2 * o.Radius * Math.Sin((o.A1 - o.A0) * Math.PI / 360.0) < Curves.MinCurveMm - 1e-6)
                            throw new FormatException($"{label}: the arc chord is shorter than {Curves.MinCurveMm:0.#} mm.");
                    }
                    break;
            }
            return o;
        }

        /// <summary>Outline of a circle (full sweep) or a pie (arc plus the two radii) as points, for the preview and checks.</summary>
        public static List<double[]> SectorPoints(double[] c, double r, double a0, double a1)
        {
            var pts = new List<double[]>();
            bool full = a1 - a0 >= 359.999;
            int n = Math.Max(8, (int)Math.Ceiling((a1 - a0) / 10));
            for (int i = 0; i <= (full ? n - 1 : n); i++)
            {
                double a = (a0 + (a1 - a0) * i / n) * Math.PI / 180;
                pts.Add(new[] { c[0] + r * Math.Cos(a), c[1] + r * Math.Sin(a) });
            }
            if (!full) pts.Add(new[] { c[0], c[1] });
            return pts;
        }

        /// <summary>Value of a yes/no parameter for a type (type value, else the default); true when unknown.</summary>
        public static bool IsOn(FamilySpec s, TypeSpec t, string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            JToken v = null;
            if (t?.Values != null)
                foreach (var kv in t.Values)
                    if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) v = kv.Value;
            var p = s.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (p?.Kind == ParamKinds.YesNo && !string.IsNullOrWhiteSpace(p.Formula))
                return new SpecResolver(s, t).Lookup(p.Name).GetValueOrDefault() != 0;
            if (v == null) v = p?.Value;
            if (v == null) return true;
            if (v.Type == JTokenType.Boolean) return (bool)v;
            if (SpecResolver.TryNumber(v, out double d)) return d != 0;
            string str = ((string)v ?? "").Trim().ToLowerInvariant();
            return !(str == "no" || str == "false" || str == "off");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public class SizeCheckRow
    {
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("measure")] public string Measure { get; set; }
        [JsonProperty("drawing")] public double Drawing { get; set; }
        /// <summary>The family's value, or null when the measure can't be read (unknown part, bad axis).</summary>
        [JsonProperty("family")] public double? Family { get; set; }
        [JsonProperty("ok")] public bool Ok { get; set; }
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)] public string Note { get; set; }
    }

    /// <summary>Compares the dimensions written on the user's drawings (spec.drawingDims) with the resolved family.</summary>
    public static class SizeCheck
    {
        /// <summary>Allowed difference: 2 mm or 1 %, whichever is larger.</summary>
        public static double Tolerance(double value) => Math.Max(2.0, Math.Abs(value) * 0.01);

        public static List<SizeCheckRow> Run(FamilySpec spec, TypeSpec type = null)
        {
            var rows = new List<SizeCheckRow>();
            if (spec?.DrawingDims == null || spec.DrawingDims.Count == 0) return rows;
            var res = new SpecResolver(spec, type ?? spec.Types.FirstOrDefault());
            var all = new List<ResolvedSolid>();
            var byId = new Dictionary<string, List<ResolvedSolid>>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in spec.Solids)
            {
                try
                {
                    var copies = res.ResolveAll(s);
                    byId[s.Id ?? ""] = copies;
                    if (!s.IsVoid) all.AddRange(copies);
                }
                catch (Exception) { /* reported by the validator */ }
            }
            try
            {
                foreach (var r in Nested.ResolveAll(spec, res))
                {
                    if (!r.IsVoid) all.Add(r);
                    foreach (var key in new[] { r.NestId, System.Text.RegularExpressions.Regex.Replace(r.Id, "#\\d+", "") })
                    {
                        if (!byId.TryGetValue(key, out var l)) byId[key] = l = new List<ResolvedSolid>();
                        l.Add(r);
                    }
                }
            }
            catch (Exception) { }

            foreach (var d in spec.DrawingDims)
            {
                var row = new SizeCheckRow { Label = d.Label, Measure = d.Measure, Drawing = d.Value };
                try { row.Family = Measure(d.Measure, all, byId, out string note); row.Note = note; }
                catch (Exception e) { row.Note = e.Message; }
                if (row.Family.HasValue)
                {
                    row.Family = Math.Round(row.Family.Value, 1);
                    double diff = row.Family.Value - d.Value;
                    row.Ok = Math.Abs(diff) <= Tolerance(d.Value);
                    if (!row.Ok && row.Note == null)
                        row.Note = $"{Math.Abs(diff).ToString("0.#", CultureInfo.InvariantCulture)} mm {(diff > 0 ? "over" : "under")}";
                }
                rows.Add(row);
            }
            return rows;
        }

        private static double? Measure(string measure, List<ResolvedSolid> all, Dictionary<string, List<ResolvedSolid>> byId, out string note)
        {
            note = null;
            string m = (measure ?? "").Trim();
            string key = m.ToLowerInvariant();
            int overall = key == "width" || key == "x" ? 0 : key == "depth" || key == "y" ? 1 : key == "height" || key == "z" ? 2 : -1;
            if (overall >= 0)
            {
                if (all.Count == 0) { note = "No solids"; return null; }
                return all.Max(s => s.Max[overall]) - all.Min(s => s.Min[overall]);
            }
            int dot = m.LastIndexOf('.');
            if (dot <= 0) { note = $"Can't read '{m}'. Use width, depth, height or part.x|y|z|diameter."; return null; }
            string id = m.Substring(0, dot), what = m.Substring(dot + 1).ToLowerInvariant();
            if (!byId.TryGetValue(id, out var parts) || parts.Count == 0) { note = $"No part called '{id}'"; return null; }
            switch (what)
            {
                case "x": case "width": return parts.Max(s => s.Max[0]) - parts.Min(s => s.Min[0]);
                case "y": case "depth": return parts.Max(s => s.Max[1]) - parts.Min(s => s.Min[1]);
                case "z": case "height": return parts.Max(s => s.Max[2]) - parts.Min(s => s.Min[2]);
                case "diameter": case "d": return Diameter(parts[0]);
                case "count": return parts.Count;
                case "top": return parts.Max(s => s.Max[2]);
                case "bottom": return parts.Min(s => s.Min[2]);
                default: note = $"Can't read '.{what}'. Use .x, .y, .z, .diameter, .top, .bottom or .count."; return null;
            }
        }

        private static double Diameter(ResolvedSolid s)
        {
            switch (s.Kind)
            {
                case SolidKinds.Cylinder:
                case SolidKinds.Sweep:
                    if (s.Radius > 0) return 2 * s.Radius;
                    break;
                case SolidKinds.Polygon:
                    return 2 * s.Radius;
                case SolidKinds.Revolve:
                    if (s.Points != null && s.Points.Count > 0) return 2 * s.Points.Max(p => p[0]);
                    break;
            }
            // Fallback: the largest extent across the solid.
            var size = Enumerable.Range(0, 3).Select(i => s.Max[i] - s.Min[i]).OrderByDescending(v => v).ToList();
            return size[1];
        }
    }

    public class ChangeSummary
    {
        [JsonProperty("added")] public List<string> Added { get; set; } = new List<string>();
        [JsonProperty("changed")] public List<string> Changed { get; set; } = new List<string>();
        [JsonProperty("removed")] public List<string> Removed { get; set; } = new List<string>();
        [JsonIgnore] public bool Empty => Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0;

        /// <summary>One line per change, for the AI's request check.</summary>
        public string ToText() =>
            string.Join("\n", Added.Select(a => "+ " + a).Concat(Changed.Select(c => "~ " + c)).Concat(Removed.Select(r => "- " + r)));
    }

    /// <summary>What an update changed between two versions of a spec.</summary>
    public static class SpecDiff
    {
        public static ChangeSummary Compare(FamilySpec before, FamilySpec after)
        {
            var c = new ChangeSummary();
            if (before == null || after == null) return c;

            if (before.Name != after.Name) c.Changed.Add($"Name '{before.Name}' → '{after.Name}'");
            if (before.Category != after.Category) c.Changed.Add($"Category {before.Category} → {after.Category}");
            if (before.Mode != after.Mode) c.Changed.Add($"Mode {before.Mode} → {after.Mode}");

            var sa = Size(before); var sb = Size(after);
            if (sa != null && sb != null && Enumerable.Range(0, 3).Any(i => Math.Abs(sa[i] - sb[i]) > 0.5))
                c.Changed.Add($"Overall {Fmt(sa)} → {Fmt(sb)} mm");

            // Parameters: added/removed and value changes (default value, or the first type's value).
            var pa = before.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var pb = after.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var p in after.Parameters.Where(p => !pa.ContainsKey(p.Name))) c.Added.Add($"Parameter {p.Name}");
            foreach (var p in before.Parameters.Where(p => !pb.ContainsKey(p.Name))) c.Removed.Add($"Parameter {p.Name}");
            foreach (var p in after.Parameters.Where(p => pa.ContainsKey(p.Name)))
            {
                string va = ParamValue(before, pa[p.Name]), vb = ParamValue(after, p);
                if (va != vb) c.Changed.Add($"{p.Name} {va} → {vb}");
            }

            // Parts, grouped so a louvre with 8 copies reads as one part.
            var ia = before.Solids.Where(s => s.Id != null).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
            var ib = after.Solids.Where(s => s.Id != null).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
            Group(c.Added, after.Solids.Where(s => s.Id != null && !ia.ContainsKey(s.Id)).Select(s => s.Id), "Added");
            Group(c.Removed, before.Solids.Where(s => s.Id != null && !ib.ContainsKey(s.Id)).Select(s => s.Id), "Removed");
            var changedParts = after.Solids.Where(s => s.Id != null && ia.ContainsKey(s.Id) && !JToken.DeepEquals(JObject.FromObject(s), JObject.FromObject(ia[s.Id]))).Select(s => s.Id).ToList();
            Group(c.Changed, changedParts, "Changed");

            var ma = before.Materials.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
            var mb = after.Materials.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var m in after.Materials.Where(m => !ma.ContainsKey(m.Name))) c.Added.Add($"Material {m.Name}");
            foreach (var m in before.Materials.Where(m => !mb.ContainsKey(m.Name))) c.Removed.Add($"Material {m.Name}");
            foreach (var m in after.Materials.Where(m => ma.ContainsKey(m.Name) && !string.Equals(ma[m.Name].Color, m.Color, StringComparison.OrdinalIgnoreCase)))
                c.Changed.Add($"Material {m.Name} colour {ma[m.Name].Color} → {m.Color}");

            var ta = new HashSet<string>(before.Types.Select(t => t.Name)); var tb = new HashSet<string>(after.Types.Select(t => t.Name));
            foreach (var t in tb.Where(t => !ta.Contains(t))) c.Added.Add($"Type {t}");
            foreach (var t in ta.Where(t => !tb.Contains(t))) c.Removed.Add($"Type {t}");
            var na = (before.Nested ?? new List<NestedSpec>()).Where(x => x?.Id != null).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
            var nb = (after.Nested ?? new List<NestedSpec>()).Where(x => x?.Id != null).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (var n in nb.Keys.Where(k => !na.ContainsKey(k))) c.Added.Add($"Nested family '{n}'");
            foreach (var n in na.Keys.Where(k => !nb.ContainsKey(k))) c.Removed.Add($"Nested family '{n}'");
            foreach (var n in nb.Keys.Where(k => na.ContainsKey(k) && !JToken.DeepEquals(JObject.FromObject(na[k]), JObject.FromObject(nb[k]))))
            {
                int countA = na[n].Placements?.Count ?? 0, countB = nb[n].Placements?.Count ?? 0;
                c.Changed.Add(countA != countB ? $"Nested family '{n}' ×{countA} → ×{countB}" : $"Nested family '{n}'");
            }
            if (before.Planes.Count != after.Planes.Count) c.Changed.Add($"Reference planes {before.Planes.Count} → {after.Planes.Count}");
            return c;
        }

        private static void Group(List<string> into, IEnumerable<string> ids, string verb)
        {
            var list = ids.Distinct().ToList();
            if (list.Count == 1) into.Add($"{verb} part '{list[0]}'");
            else if (list.Count > 1) into.Add($"{verb} {list.Count} parts: {string.Join(", ", list.Take(6))}{(list.Count > 6 ? "…" : "")}");
        }

        private static string ParamValue(FamilySpec s, ParamSpec p)
        {
            if (!string.IsNullOrWhiteSpace(p.Formula)) return "= " + p.Formula;
            var t = s.Types.FirstOrDefault();
            JToken v = t?.Values != null && t.Values.TryGetValue(p.Name, out var tv) ? tv : p.Value;
            if (v == null) return "–";
            return v.Type == JTokenType.Float || v.Type == JTokenType.Integer
                ? v.Value<double>().ToString("0.##", CultureInfo.InvariantCulture)
                : v.ToString(Formatting.None).Trim('"');
        }

        private static double[] Size(FamilySpec s)
        {
            try { return SpecChecks.Run(s).OverallSize; } catch (Exception) { return null; }
        }

        private static string Fmt(double[] v) => string.Join(" × ", v.Select(x => x.ToString("0", CultureInfo.InvariantCulture)));
    }
}

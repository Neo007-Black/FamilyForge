using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Renames that keep every reference in the spec consistent (formulas, plane offsets, dimensions, types, materials).</summary>
    public static partial class SpecEdits
    {
        public static void RenameParameter(FamilySpec s, string oldName, string newName)
        {
            newName = (newName ?? "").Trim();
            if (string.IsNullOrEmpty(newName)) throw new ArgumentException("The new name is empty.");
            if (!Regex.IsMatch(newName, @"^[A-Za-z_][A-Za-z0-9_ \-]*$")) throw new ArgumentException("Use letters, digits, spaces, '-' or '_' and start with a letter.");
            var p = s.Parameters.FirstOrDefault(x => Same(x.Name, oldName)) ?? throw new ArgumentException($"No parameter '{oldName}'.");
            if (s.Parameters.Any(x => x != p && Same(x.Name, newName))) throw new ArgumentException($"A parameter named '{newName}' already exists.");

            p.Name = newName;
            foreach (var q in s.Parameters.Where(q => !string.IsNullOrWhiteSpace(q.Formula))) q.Formula = ReplaceIdent(q.Formula, oldName, newName);
            foreach (var pl in s.Planes) pl.Offset = ReplaceInToken(pl.Offset, oldName, newName);
            foreach (var d in s.Dimensions.Where(d => Same(d.Param, oldName))) d.Param = newName;
            foreach (var m in s.Materials.Where(m => Same(m.Param, oldName))) m.Param = newName;
            foreach (var t in s.Types)
                if (t.Values.TryGetValue(oldName, out var v)) { t.Values.Remove(oldName); t.Values[newName] = v; }
            foreach (var n in s.Nested ?? new List<NestedSpec>())
            {
                if (n.Values != null)
                    foreach (var key in n.Values.Keys.ToList())
                    {
                        var val = n.Values[key];
                        n.Values[key] = val?.Type == JTokenType.String && Same(val.Value<string>(), oldName) ? new JValue(newName) : ReplaceInToken(val, oldName, newName);
                    }
                foreach (var pl in n.Placements ?? new List<PlacementSpec>())
                {
                    Rewrite(pl.At, oldName, newName); pl.Rotation = ReplaceInToken(pl.Rotation, oldName, newName);
                    if (pl.Repeat != null)
                    {
                        pl.Repeat.Count = ReplaceInToken(pl.Repeat.Count, oldName, newName);
                        Rewrite(pl.Repeat.Step, oldName, newName);
                        Rewrite(pl.Repeat.Center, oldName, newName);
                        pl.Repeat.Angle = ReplaceInToken(pl.Repeat.Angle, oldName, newName);
                    }
                }
            }
            foreach (var c in s.Connectors ?? new List<ConnectorSpec>())
            {
                Rewrite(c.At, oldName, newName);
                if (c.Direction is JArray dv) { var l = dv.ToList(); Rewrite(l, oldName, newName); c.Direction = new JArray(l); }
                c.Diameter = ReplaceInToken(c.Diameter, oldName, newName); c.Width = ReplaceInToken(c.Width, oldName, newName);
                c.Height = ReplaceInToken(c.Height, oldName, newName); c.Angle = ReplaceInToken(c.Angle, oldName, newName);
            }
            foreach (var l in s.Lookups ?? new List<LookupSpec>())
            {
                if (Same(l.Key, oldName)) l.Key = newName;
                for (int i = 0; i < l.Columns.Count; i++) if (Same(l.Columns[i], oldName)) l.Columns[i] = newName;
            }
            foreach (var y in s.Symbols ?? new List<SymbolSpec>())
            {
                if (y.Points != null) foreach (var pt in y.Points) Rewrite(pt, oldName, newName);
                Rewrite(y.Center, oldName, newName); Rewrite(y.Size, oldName, newName); Rewrite(y.Angle, oldName, newName);
                y.Radius = ReplaceInToken(y.Radius, oldName, newName);
                if (Same(y.Visible, oldName)) y.Visible = newName;
            }
            foreach (var so in s.Solids)
            {
                Rewrite(so.X, oldName, newName); Rewrite(so.Y, oldName, newName); Rewrite(so.Z, oldName, newName);
                Rewrite(so.Center, oldName, newName); Rewrite(so.Range, oldName, newName);
                so.Radius = ReplaceInToken(so.Radius, oldName, newName);
                so.Fillet = ReplaceInToken(so.Fillet, oldName, newName);
                so.Bend = ReplaceInToken(so.Bend, oldName, newName);
                Rewrite(so.Size, oldName, newName);
                if (so.Profile != null) foreach (var pt in so.Profile) Rewrite(pt, oldName, newName);
                if (so.Path != null) foreach (var pt in so.Path) Rewrite(pt, oldName, newName);
                if (so.Holes != null) foreach (var hole in so.Holes) foreach (var pt in hole) Rewrite(pt, oldName, newName);
                so.InnerRadius = ReplaceInToken(so.InnerRadius, oldName, newName);
                so.Thickness = ReplaceInToken(so.Thickness, oldName, newName);
                so.Sides = ReplaceInToken(so.Sides, oldName, newName);
                so.AcrossFlats = ReplaceInToken(so.AcrossFlats, oldName, newName);
                so.Rotation = ReplaceInToken(so.Rotation, oldName, newName);
                Rewrite(so.Angle, oldName, newName);
                if (so.Repeat != null)
                {
                    so.Repeat.Count = ReplaceInToken(so.Repeat.Count, oldName, newName);
                    Rewrite(so.Repeat.Step, oldName, newName);
                    Rewrite(so.Repeat.Center, oldName, newName);
                    so.Repeat.Angle = ReplaceInToken(so.Repeat.Angle, oldName, newName);
                }
                if (so.Rotate != null) { so.Rotate.Angle = ReplaceInToken(so.Rotate.Angle, oldName, newName); Rewrite(so.Rotate.About, oldName, newName); }
                if (Same(so.Visible, oldName)) so.Visible = newName;
                var sections = new[] { so.Bottom, so.Top, so.Start, so.End }.Concat(so.Sections ?? new System.Collections.Generic.List<LoftSection>());
                foreach (var sec in sections.Where(x => x != null))
                {
                    sec.Z = ReplaceInToken(sec.Z, oldName, newName);
                    sec.Radius = ReplaceInToken(sec.Radius, oldName, newName);
                    Rewrite(sec.Center, oldName, newName); Rewrite(sec.Size, oldName, newName);
                    if (sec.Profile != null) foreach (var pt in sec.Profile) Rewrite(pt, oldName, newName);
                }
            }
        }

        public static void RenameMaterial(FamilySpec s, string oldName, string newName)
        {
            newName = (newName ?? "").Trim();
            if (string.IsNullOrEmpty(newName)) throw new ArgumentException("The new name is empty.");
            var m = s.Materials.FirstOrDefault(x => Same(x.Name, oldName)) ?? throw new ArgumentException($"No material '{oldName}'.");
            if (s.Materials.Any(x => x != m && Same(x.Name, newName))) throw new ArgumentException($"A material named '{newName}' already exists.");
            m.Name = newName;
            foreach (var so in s.Solids.Where(so => Same(so.Material, oldName))) so.Material = newName;
            foreach (var p in s.Parameters.Where(p => p.Kind == ParamKinds.Material && p.Value != null && Same(p.Value.ToString(), oldName))) p.Value = newName;
            foreach (var t in s.Types)
                foreach (var key in t.Values.Keys.ToList())
                    if (t.Values[key] != null && t.Values[key].Type == JTokenType.String && Same(t.Values[key].ToString(), oldName)) t.Values[key] = newName;
        }

        private static void Rewrite(System.Collections.Generic.List<JToken> list, string o, string n)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++) list[i] = ReplaceInToken(list[i], o, n);
        }

        private static JToken ReplaceInToken(JToken t, string o, string n)
        {
            if (t == null || t.Type != JTokenType.String) return t;
            return new JValue(ReplaceIdent(t.Value<string>(), o, n));
        }

        /// <summary>
        /// Replace a whole parameter name inside an expression. Names may contain spaces, so a name directly after or before
        /// another word ("Door Height", "Height Max") belongs to a longer name and is left alone.
        /// </summary>
        public static string ReplaceIdent(string expr, string oldName, string newName)
        {
            if (string.IsNullOrEmpty(expr)) return expr;
            string pattern = @"(?<![A-Za-z0-9_]\s*)" + Regex.Escape(oldName) + @"(?!\s*[A-Za-z0-9_])";
            return Regex.Replace(expr, pattern, newName.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }

        private static bool Same(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

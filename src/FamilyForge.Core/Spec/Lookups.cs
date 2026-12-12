using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// Size tables for fittings and accessories (Revit lookup tables): the size parameter the connectors drive
    /// (e.g. Nominal Diameter) picks a row, and the row drives the column parameters (outside diameter, bend radius…)
    /// through size_lookup, so the fitting takes the right shape for whatever pipe or duct size Revit routes.
    /// </summary>
    public static class Lookups
    {
        public static void Normalize(FamilySpec s)
        {
            if (s.Lookups == null) return;
            s.Lookups.RemoveAll(l => l == null);
            foreach (var l in s.Lookups)
            {
                l.Name = Regex.Replace((l.Name ?? "").Trim(), @"[^A-Za-z0-9 _-]", "").Trim();
                l.Key = (l.Key ?? "").Trim();
                l.Columns = (l.Columns ?? new List<string>()).Select(c => (c ?? "").Trim()).ToList();
                l.Rows = l.Rows ?? new Dictionary<string, List<double>>();
            }
            if (s.Lookups.Count == 0) s.Lookups = null;
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            if (s.Lookups == null) return;
            if (!Fittings.IsFitting(s) && !Fittings.IsAccessory(s))
            {
                r.Errors.Add($"Lookup tables are for fittings and accessories (the category is {s.Category}); give ordinary families one type per model instead.");
                return;
            }
            var driven = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in s.Lookups)
            {
                string label = $"Lookup table '{l.Name}'";
                if (l.Name.Length == 0) { r.Errors.Add("A lookup table needs a 'name' (letters, digits and spaces)."); continue; }
                var key = Param(s, l.Key);
                if (key == null) r.Errors.Add($"{label}: 'key' must name the size parameter the connectors use, e.g. \"Nominal Diameter\".");
                else if (key.Kind != ParamKinds.Length) r.Errors.Add($"{label}: the key '{key.Name}' must be a length parameter (the connector size, e.g. Nominal Diameter).");
                if (l.Columns.Count == 0) r.Errors.Add($"{label}: list the parameters it drives in 'columns'.");
                foreach (var c in l.Columns)
                {
                    var p = Param(s, c);
                    if (p == null) { r.Errors.Add($"{label}: column '{c}' is not a parameter."); continue; }
                    if (key != null && string.Equals(p.Name, key.Name, StringComparison.OrdinalIgnoreCase)) { r.Errors.Add($"{label}: the key '{c}' cannot also be a column."); continue; }
                    if (!SpecResolver.IsNumericKind(p.Kind)) r.Errors.Add($"{label}: column '{c}' must be a length, number, angle or integer parameter.");
                    if (!string.IsNullOrWhiteSpace(p.Formula)) r.Errors.Add($"{label}: column '{c}' already has a formula; the table drives it.");
                    if (!driven.Add(p.Name)) r.Errors.Add($"{label}: '{c}' is driven by two tables.");
                    foreach (var t in s.Types)
                        if (t.Values.Keys.Any(k => string.Equals(k, p.Name, StringComparison.OrdinalIgnoreCase)))
                            r.Errors.Add($"Type '{t.Name}' sets '{p.Name}', which the lookup table '{l.Name}' drives; set '{l.Key}' instead.");
                }
                if (l.Rows.Count == 0) r.Errors.Add($"{label}: add at least one row.");
                if (l.Rows.Count > 500) r.Errors.Add($"{label}: at most 500 rows.");
                foreach (var kv in l.Rows)
                {
                    if (RowSize(kv.Key) == null)
                        r.Errors.Add($"{label}: row '{kv.Key}' must be a size in mm, e.g. \"50\".");
                    if (kv.Value == null || kv.Value.Count != l.Columns.Count)
                        r.Errors.Add($"{label}: row '{kv.Key}' has {kv.Value?.Count ?? 0} values; it needs {l.Columns.Count} (one per column).");
                }
                if (key != null)
                    foreach (var t in s.Types)
                    {
                        double? v = new SpecResolver(s, t).Lookup(key.Name);
                        if (v != null && Row(l, v.Value) == null)
                            r.Errors.Add($"Type '{t.Name}': {key.Name} = {v.Value:0.###} is not a row of '{l.Name}'.");
                    }
            }
        }

        /// <summary>Revit sets a fitting's size per instance, so the table's columns are instance parameters when the key is.</summary>
        public static void MarkInstance(FamilySpec s)
        {
            foreach (var l in s.Lookups ?? new List<LookupSpec>())
                if (Param(s, l.Key)?.Instance == true)
                    foreach (var c in l.Columns) { var p = Param(s, c); if (p != null) p.Instance = true; }
        }

        /// <summary>A row key as a size in mm ("50", "DN50" and "50 mm" all read 50).</summary>
        public static double? RowSize(string key)
        {
            var m = Regex.Match(key ?? "", @"-?\d+(\.\d+)?");
            return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
        }

        /// <summary>The row for a size (within 0.01 mm), or null.</summary>
        public static List<double> Row(LookupSpec l, double size) =>
            l.Rows.FirstOrDefault(kv => RowSize(kv.Key) is double k && Math.Abs(k - size) < 0.01).Value;

        /// <summary>Puts each table's row values into the resolver's values (before formulas run); the key's value picks the row.</summary>
        public static void Apply(FamilySpec s, TypeSpec t, IDictionary<string, double> values)
        {
            if (s.Lookups == null) return;
            foreach (var l in s.Lookups)
            {
                if (l.Rows == null || l.Rows.Count == 0 || l.Columns == null) continue;
                double? size = null;
                foreach (var kv in values) if (string.Equals(kv.Key, l.Key, StringComparison.OrdinalIgnoreCase)) size = kv.Value;
                var row = (size != null ? Row(l, size.Value) : null) ?? l.Rows.First().Value;
                for (int i = 0; i < l.Columns.Count && i < (row?.Count ?? 0); i++)
                {
                    var p = Param(s, l.Columns[i]);
                    if (p != null) values[p.Name] = row[i];
                }
            }
        }

        private static ParamSpec Param(FamilySpec s, string name) =>
            s.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The table as a Revit lookup-table CSV: a row label, the size key (mm), then one column per driven parameter.</summary>
        public static string ToCsv(FamilySpec s, LookupSpec l)
        {
            var sb = new StringBuilder();
            sb.Append(",").Append(Header(Param(s, l.Key)?.Name ?? l.Key, ParamKinds.Length));
            foreach (var c in l.Columns) { var p = Param(s, c); sb.Append(",").Append(Header(p?.Name ?? c, p?.Kind ?? ParamKinds.Number)); }
            sb.Append("\r\n");
            foreach (var kv in l.Rows)
            {
                sb.Append(kv.Key).Append(",").Append((RowSize(kv.Key) ?? 0).ToString("0.######", CultureInfo.InvariantCulture));
                foreach (var v in kv.Value) sb.Append(",").Append(v.ToString("0.######", CultureInfo.InvariantCulture));
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        private static string Header(string name, string kind)
        {
            switch (kind)
            {
                case ParamKinds.Length: return name + "##length##millimeters";
                case ParamKinds.Angle: return name + "##angle##degrees";
                case ParamKinds.Text: return name + "##other##";
                default: return name + "##number##general";
            }
        }

        /// <summary>The size_lookup formula for a column, defaulting to the first row's value.</summary>
        public static string Formula(FamilySpec s, LookupSpec l, int column)
        {
            var p = Param(s, l.Columns[column]);
            double first = l.Rows.First().Value[column];
            string def = first.ToString("0.######", CultureInfo.InvariantCulture) + (p?.Kind == ParamKinds.Length ? " mm" : p?.Kind == ParamKinds.Angle ? "°" : "");
            return $"size_lookup(\"{l.Name}\", \"{p?.Name ?? l.Columns[column]}\", {def}, {Param(s, l.Key)?.Name ?? l.Key})";
        }
    }
}

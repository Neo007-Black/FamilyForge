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
    /// A size table pasted from Excel: the first row holds the column names, the first column the type names.
    /// It goes to the AI with the request, and afterwards its values are written into the types exactly.
    /// </summary>
    public class TypeTable
    {
        public List<string> Columns { get; } = new List<string>();
        public List<(string Type, List<string> Cells)> Rows { get; } = new List<(string, List<string>)>();

        /// <summary>Tab-separated (as Excel copies), else semicolons or commas. Blank lines are skipped.</summary>
        public static TypeTable Parse(string text)
        {
            var t = new TypeTable();
            var lines = (text ?? "").Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
            if (lines.Count < 2) return t;
            char sep = lines[0].Contains('\t') ? '\t' : lines[0].Contains(';') ? ';' : ',';
            var head = lines[0].Split(sep).Select(c => c.Trim()).ToList();
            t.Columns.AddRange(head.Skip(1));
            foreach (var l in lines.Skip(1))
            {
                var cells = l.Split(sep).Select(c => c.Trim()).ToList();
                if (cells.Count == 0 || cells[0].Length == 0) continue;
                while (cells.Count < head.Count) cells.Add("");
                t.Rows.Add((cells[0], cells.Skip(1).Take(t.Columns.Count).ToList()));
            }
            return t;
        }

        public bool IsEmpty => Columns.Count == 0 || Rows.Count == 0;

        /// <summary>The table as text for the AI request.</summary>
        public string ToPrompt()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Create exactly these {Rows.Count} family types, one per row, with these type names and values. Make each column a type parameter with exactly that name (unless it is clearly a formula result):");
            sb.AppendLine("| Type | " + string.Join(" | ", Columns) + " |");
            foreach (var r in Rows) sb.AppendLine("| " + r.Type + " | " + string.Join(" | ", r.Cells) + " |");
            return sb.ToString();
        }

        /// <summary>
        /// Write the table into the spec's types: rows become types (added if missing, in table order), cells set the
        /// matching parameters. Returns notes about columns that could not be used.
        /// </summary>
        public List<string> Apply(FamilySpec spec)
        {
            var notes = new List<string>();
            if (IsEmpty || spec == null) return notes;
            var map = new Dictionary<int, ParamSpec>();
            for (int c = 0; c < Columns.Count; c++)
            {
                var p = spec.Parameters.FirstOrDefault(x => Key(x.Name) == Key(Columns[c]));
                if (p == null) { notes.Add($"Column '{Columns[c]}' is not a parameter of this family, so it was not used."); continue; }
                if (!string.IsNullOrWhiteSpace(p.Formula)) { notes.Add($"'{p.Name}' has a formula, so its column was not used."); continue; }
                map[c] = p;
            }
            var types = new List<TypeSpec>();
            foreach (var kv in map) kv.Value.Instance = false;
            foreach (var r in Rows)
            {
                var ty = spec.Types.FirstOrDefault(x => string.Equals(x.Name, r.Type, StringComparison.OrdinalIgnoreCase))
                         ?? new TypeSpec { Name = r.Type, Values = new Dictionary<string, JToken>(spec.Types.FirstOrDefault()?.Values ?? new Dictionary<string, JToken>()) };
                ty.Name = r.Type;
                foreach (var kv in map)
                {
                    var v = Value(r.Cells[kv.Key], kv.Value.Kind);
                    if (v == null) { if (r.Cells[kv.Key].Length > 0) notes.Add($"{r.Type}: '{r.Cells[kv.Key]}' is not a valid {kv.Value.Kind} for '{kv.Value.Name}'."); continue; }
                    if (kv.Value.Instance) { if (types.Count == 0) kv.Value.Value = v; continue; }   // instance values are per placement: the first row sets the default
                    ty.Values[kv.Value.Name] = v;
                }
                types.Add(ty);
            }
            spec.HasTypeTable = true;
            spec.Types = types;
            return notes.Distinct().ToList();
        }

        private static string Key(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");

        /// <summary>A cell as a value of the parameter's kind: numbers lose units ("25 mm", "1,200"), yes/no become true/false.</summary>
        private static JToken Value(string cell, string kind)
        {
            cell = (cell ?? "").Trim();
            if (cell.Length == 0) return null;
            switch (kind)
            {
                case ParamKinds.Text: return cell;
                case ParamKinds.YesNo:
                    var c = cell.ToLowerInvariant();
                    if (c == "yes" || c == "y" || c == "true" || c == "1" || c == "x") return true;
                    if (c == "no" || c == "n" || c == "false" || c == "0" || c == "-") return false;
                    return null;
                case ParamKinds.Material: return cell;
                default:
                    var m = Regex.Match(cell.Replace(",", ""), @"-?\d+(\.\d+)?");
                    if (!m.Success) return null;
                    double d = double.Parse(m.Value, CultureInfo.InvariantCulture);
                    return kind == ParamKinds.Integer ? (JToken)(int)Math.Round(d) : d;
            }
        }
    }
}

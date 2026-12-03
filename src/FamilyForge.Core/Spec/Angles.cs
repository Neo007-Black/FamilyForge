using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Turned parts (rotate) and parameter safe ranges (min/max).</summary>
    public static class Angles
    {
        public static void Normalize(FamilySpec s)
        {
            foreach (var x in s.Solids.Where(x => x.Rotate != null))
                x.Rotate.Axis = (x.Rotate.Axis ?? "z").Trim().ToLowerInvariant();
            foreach (var p in s.Parameters)
                if (p.Min.HasValue && p.Max.HasValue && p.Min > p.Max) { var t = p.Min; p.Min = p.Max; p.Max = t; }
        }

        public static bool IsPlainNumber(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float ||
            (t.Type == JTokenType.String && double.TryParse((string)t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)));

        public static double NumberOf(JToken t) => t.Type == JTokenType.String
            ? double.Parse((string)t, System.Globalization.CultureInfo.InvariantCulture) : t.Value<double>();

        /// <summary>
        /// Parametric mode: a single box turned by a plain number gets an angle parameter, so the turn shows in the family editor
        /// and flexes. (Repeated parts get theirs when they become item arrays.) 0° and 180° stay fixed: Revit cannot dimension them.
        /// </summary>
        public static void Promote(FamilySpec s, ValidationResult r)
        {
            if (!string.Equals(s.Mode, SpecModes.Parametric, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var x in s.Solids.Where(x => x.Rotate != null && string.Equals(x.Kind, SolidKinds.Box, StringComparison.OrdinalIgnoreCase) && x.Repeat == null && IsPlainNumber(x.Rotate.Angle)))
            {
                double deg = NumberOf(x.Rotate.Angle);
                if (Math.Abs(deg % 180) < 1e-9) continue;
                string name = LineArrays.Title(x.Id) + " Angle", unique = name; int i = 2;
                while (s.Parameters.Any(p => string.Equals(p.Name, unique, StringComparison.OrdinalIgnoreCase))) unique = $"{name} {i++}";
                s.Parameters.Add(new ParamSpec { Name = unique, Kind = ParamKinds.Angle, Value = new JValue(deg) });
                x.Rotate.Angle = new JValue(unique);
                r.Fixes.Add($"The turn of '{x.Id}' ({deg:0.#}°) is now the angle parameter '{unique}'.");
            }
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            foreach (var x in s.Solids.Where(x => x.Rotate != null))
            {
                if (x.Rotate.Axis != "x" && x.Rotate.Axis != "y" && x.Rotate.Axis != "z")
                    r.Errors.Add($"Solid '{x.Id}': 'rotate.axis' must be x, y or z.");
                if (x.Rotate.Angle == null) r.Errors.Add($"Solid '{x.Id}': 'rotate' needs an 'angle' in degrees (a number, an angle parameter or an expression).");
                if (x.Rotate.About != null && x.Rotate.About.Count != 3) r.Errors.Add($"Solid '{x.Id}': 'rotate.about' must be [x, y, z].");
            }
            var ranged = s.Parameters.Where(p => (p.Min.HasValue || p.Max.HasValue) && SpecResolver.IsNumericKind(p.Kind)).ToList();
            if (ranged.Count == 0) return;
            foreach (var t in s.Types)
            {
                SpecResolver res;
                try { res = new SpecResolver(s, t); } catch { continue; }
                foreach (var p in ranged)
                {
                    double? v = res.Lookup(p.Name);
                    if (v == null) continue;
                    if ((p.Min.HasValue && v < p.Min - 1e-9) || (p.Max.HasValue && v > p.Max + 1e-9))
                        r.Errors.Add($"Type '{t.Name}': {p.Name} = {v:0.##} is outside its safe range {p.Min?.ToString("0.##") ?? "…"} to {p.Max?.ToString("0.##") ?? "…"}.");
                }
            }
        }
    }
}

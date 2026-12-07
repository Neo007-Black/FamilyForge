using System;
using System.Collections.Generic;
using System.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Fittings and accessories: Part Type, fitting systems and the connectors Revit needs to route with them.</summary>
    public static class Fittings
    {
        public static readonly string[] FittingCategories = { "Duct Fittings", "Pipe Fittings", "Cable Tray Fittings", "Conduit Fittings" };
        public static readonly string[] AccessoryCategories = { "Duct Accessories", "Pipe Accessories" };

        /// <summary>Part types a FamilyForge fitting or accessory may use, with the number of connectors each needs (0 = any).</summary>
        public static readonly Dictionary<string, int> PartTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Elbow"] = 2, ["Tee"] = 3, ["Cross"] = 4, ["Transition"] = 2, ["Cap"] = 1, ["Union"] = 2, ["Wye"] = 3,
            ["LateralTee"] = 3, ["LateralCross"] = 4, ["Offset"] = 2, ["MultiPort"] = 0, ["TapPerpendicular"] = 1, ["TapAdjustable"] = 1,
            ["ValveNormal"] = 2, ["ValveBreaksInto"] = 2, ["Damper"] = 2, ["InlineSensor"] = 2, ["Normal"] = 0, ["DuctMounted"] = 0,
        };

        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bend"] = "Elbow", ["coupling"] = "Union", ["flange"] = "Union", ["union / flange"] = "Union", ["reducer"] = "Transition",
            ["end cap"] = "Cap", ["valve"] = "ValveNormal", ["lateral"] = "LateralTee", ["y"] = "Wye", ["tap"] = "TapPerpendicular",
        };

        public static bool IsFitting(FamilySpec s) => FittingCategories.Contains(s.Category ?? "", StringComparer.OrdinalIgnoreCase);
        public static bool IsAccessory(FamilySpec s) => AccessoryCategories.Contains(s.Category ?? "", StringComparer.OrdinalIgnoreCase);

        public static void Normalize(FamilySpec s)
        {
            if (!string.IsNullOrWhiteSpace(s.PartType))
            {
                string t = s.PartType.Trim();
                if (Aliases.TryGetValue(t, out var a)) t = a;
                t = t.Replace(" ", "");
                var known = PartTypes.Keys.FirstOrDefault(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase));
                s.PartType = known ?? t;
            }
            else s.PartType = null;
            if (IsFitting(s) && s.Connectors != null)
                foreach (var c in s.Connectors.Where(c => string.IsNullOrWhiteSpace(c.System) && (c.Domain == "duct" || c.Domain == "pipe")))
                    c.System = "Fitting";
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            bool fitting = IsFitting(s), accessory = IsAccessory(s);
            if (s.PartType != null && !PartTypes.ContainsKey(s.PartType))
                r.Errors.Add($"'partType' must be one of {string.Join(", ", PartTypes.Keys)}.");
            if (!fitting && !accessory)
            {
                if (s.PartType != null && s.PartType != "Normal")
                    r.Warnings.Add($"'partType' {s.PartType} is only used by fittings and accessories; the category is {s.Category}.");
                return;
            }
            if (s.EditExisting)
            {
                if (fitting && s.Connectors != null)
                    foreach (var c in s.Connectors.Where(c => (c.Domain == "duct" || c.Domain == "pipe") && !string.Equals(c.System, "Fitting", StringComparison.OrdinalIgnoreCase)))
                        r.Warnings.Add($"Connector '{c.Id}': fittings normally use the Fitting system (it is {c.System}).");
                return;
            }
            if (s.PartType == null)
            {
                r.Errors.Add($"A {s.Category} family needs a 'partType' (e.g. {(fitting ? "Elbow, Tee, Transition, Cap or Union" : "ValveNormal, Damper or InlineSensor")}).");
                return;
            }
            int need = PartTypes.TryGetValue(s.PartType, out var n) ? n : 0;
            int have = s.Connectors?.Count ?? 0;
            if (need > 0 && have != need)
                r.Errors.Add($"A {s.PartType} needs {need} connector(s); this family has {have}.");
            else if (have == 0)
                r.Errors.Add($"A {s.Category} family needs connectors so Revit can connect it.");
            if (fitting && s.Connectors != null)
                foreach (var c in s.Connectors.Where(c => (c.Domain == "duct" || c.Domain == "pipe") && !string.Equals(c.System, "Fitting", StringComparison.OrdinalIgnoreCase)))
                    r.Warnings.Add($"Connector '{c.Id}': fittings normally use the Fitting system (it is {c.System}).");
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Generation
{
    /// <summary>
    /// One finished spec of the same kind (category and mode), shown to the AI with the request so its first attempt
    /// follows a structure that is known to build. The samples are embedded in this assembly.
    /// </summary>
    public static class Examples
    {
        private static readonly Dictionary<string, string> Parametric = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Casework"] = "base-cabinet-handles", ["Furniture"] = "base-cabinet-handles", ["Furniture Systems"] = "base-cabinet-handles",
            ["Mechanical Equipment"] = "fan-coil-unit", ["Air Terminals"] = "louvre-array",
            ["Pipe Fittings"] = "pipe-elbow-angle", ["Lighting Fixtures"] = "flex-curved-demo",
        };
        private static readonly Dictionary<string, string> Complex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Air Terminals"] = "ceiling-diffuser", ["Electrical Equipment"] = "diesel-generator", ["Plumbing Fixtures"] = "kitchen-faucet",
            ["Generic Models"] = "strut-channel", ["Mechanical Equipment"] = "geometry-showcase", ["Casework"] = "visibility-demo",
        };

        /// <summary>Name of the sample used for a category and mode (a general one when the category has none).</summary>
        public static string NameFor(string category, string mode, string description = null)
        {
            bool parametric = !string.Equals(mode, "complex", StringComparison.OrdinalIgnoreCase);
            var map = parametric ? Parametric : Complex;
            string selected = (category ?? "").Trim();
            bool InCategory(params string[] categories) => selected.Length == 0 ||
                string.Equals(selected, "Auto", StringComparison.OrdinalIgnoreCase) ||
                categories.Contains(selected, StringComparer.OrdinalIgnoreCase);
            bool Mentions(string pattern) => Regex.IsMatch(description ?? "", pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            if (parametric)
            {
                if (InCategory("Air Terminals", "Duct Accessories") && Mentions(@"\b(dampers?|adjustable louv(?:er|re)s?|rotating blades?)\b"))
                    return "louvre-blades-angle";
                if (InCategory("Air Terminals") && Mentions(@"\b(louv(?:er|re)s?|grilles?)\b"))
                    return "louvre-array";
                if (InCategory("Pipe Fittings") && Mentions(@"\b(elbows?|pipe bends?)\b"))
                    return "pipe-elbow-angle";
                if (InCategory("Mechanical Equipment") && Mentions(@"\bfan[- ]coil\b"))
                    return "fan-coil-unit";
            }
            else
            {
                if (InCategory("Electrical Equipment", "Mechanical Equipment") && Mentions(@"\b(diesel generators?|gensets?)\b"))
                    return "diesel-generator";
                if (InCategory("Plumbing Fixtures") && Mentions(@"\b(faucets?|sink taps?)\b"))
                    return "kitchen-faucet";
                if (InCategory("Generic Models") && Mentions(@"\bstrut channels?\b"))
                    return "strut-channel";
            }
            return map.TryGetValue(selected, out var name) ? name : parametric ? "base-cabinet" : "geometry-showcase";
        }

        /// <summary>The example as compact JSON, or null when it is not embedded.</summary>
        public static string For(string category, string mode, string description = null)
        {
            string name = NameFor(category, mode, description);
            var asm = typeof(Examples).Assembly;
            string res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + name + ".spec.json", StringComparison.OrdinalIgnoreCase));
            if (res == null) return null;
            using (var s = asm.GetManifestResourceStream(res))
            using (var r = new StreamReader(s))
            {
                var o = JObject.Parse(r.ReadToEnd());
                return o.ToString(Formatting.None);
            }
        }
    }
}

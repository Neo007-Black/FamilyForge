using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Stores the parent's driving controls and checks that each modeled component is connected to them.</summary>
    public static class ParametricDesign
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private static readonly HashSet<string> GeometryFields = new HashSet<string>(new[]
        {
            "x", "y", "z", "fillet", "center", "radius", "range", "innerRadius", "sides", "acrossFlats", "rotation",
            "profile", "holes", "thickness", "angle", "bottom", "top", "sections", "start", "end", "repeat", "path", "size", "bend", "rotate"
        }, Names);

        private static bool NumericInput(FamilySpec spec, ParamSpec parameter) => SpecResolver.IsNumericKind(parameter.Kind)
            && string.IsNullOrWhiteSpace(parameter.Formula)
            && !(spec.Lookups ?? new List<LookupSpec>()).Any(t => (t.Columns ?? new List<string>()).Contains(parameter.Name, Names));

        public static List<string> MainInputs(FamilySpec spec)
        {
            var inputs = (spec.Parameters ?? new List<ParamSpec>()).Where(p => NumericInput(spec, p)).Select(p => p.Name).ToList();
            if (spec.ParameterControl == "all") return inputs;
            var chosen = (spec.MainParameters ?? new List<string>()).Where(n => inputs.Contains(n, Names)).Distinct(Names).ToList();
            if (chosen.Count == 0)
            {
                // Old specs have no stored selection. Type schedules and connector sizes take precedence over guesswork.
                var explicitSizes = (spec.Types ?? new List<TypeSpec>()).Count > 1
                    ? spec.Types.Where(t => t?.Values != null).SelectMany(t => t.Values.Keys).ToList() : new List<string>();
                var primary = new[] { "Nominal Diameter", "Nominal Size", "DN", "Width", "Depth", "Height", "Length", "Diameter", "Angle", "Overall Width", "Overall Height", "Overall Depth", "Overall Length" };
                chosen.AddRange(inputs.Where(n => explicitSizes.Contains(n, Names)));
                if (chosen.Count == 0) chosen.AddRange((spec.Lookups ?? new List<LookupSpec>()).Select(t => t.Key).Where(n => inputs.Contains(n, Names)));
                if (chosen.Count == 0) chosen.AddRange(inputs.Where(n => primary.Contains(n, Names)).Take(4));
                if (chosen.Count == 0) chosen.AddRange(inputs.Take(3));
            }
            // A lookup key is always a genuine driving input even when the user chose other main dimensions.
            chosen.AddRange((spec.Lookups ?? new List<LookupSpec>()).Select(t => t.Key).Where(n => inputs.Contains(n, Names)));
            return chosen.Distinct(Names).Select(n => inputs.First(i => Names.Equals(i, n))).ToList();
        }

        public static void SetControl(FamilySpec spec, string control, IEnumerable<string> selected = null)
        {
            if (spec.Mode != SpecModes.Parametric) return;
            spec.ParameterControl = control == "all" ? "all" : "main";
            var exact = (selected ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim()).Where(n => (spec.Parameters ?? new List<ParamSpec>()).Any(p => Names.Equals(p.Name, n))).ToList();
            if (exact.Count > 0) spec.MainParameters = exact;
            spec.MainParameters = MainInputs(spec);
        }

        public static List<string> Check(FamilySpec spec)
        {
            var errors = new List<string>();
            if (spec.Mode != SpecModes.Parametric) return errors;
            var main = new HashSet<string>(MainInputs(spec), Names);
            if (main.Count == 0)
            {
                errors.Add("Declare at least one independent numeric main size parameter to drive the family's geometry.");
                return errors;
            }
            if (spec.ParameterControl != "all" && spec.Solids.Count(s => !s.IsVoid) >= 3 &&
                (spec.Nested == null || spec.Nested.Count == 0))
                errors.Add("Use at least one linked parametric nested subassembly for this multi-part family. Preserve its individual leaf solid IDs, geometry and any required cut relationships.");

            void CheckPart(string label, HashSet<string> roots, List<string> missingChildLinks = null)
            {
                if (!roots.Overlaps(main)) errors.Add($"Part '{label}' has no shape, size, placement or repeat driven by the main parameters ({string.Join(", ", main)}). Link it to the parent size parameters or their formulas while keeping its reference shape.");
                var secondary = roots.Where(n => !main.Contains(n)).ToList();
                if (secondary.Count > 0 && spec.ParameterControl != "all")
                    errors.Add($"Part '{label}' has independent secondary dimensions ({string.Join(", ", secondary)}). Drive these through formulas or lookup-table columns from the selected main parameters.");
                if (missingChildLinks?.Count > 0) errors.Add($"Nested part '{label}' has no parent association for: {string.Join(", ", missingChildLinks)}. Use a parametric child and map its independent geometry parameters through 'values' to compatible parent parameters or formulas.");
            }

            foreach (var solid in spec.Solids ?? new List<SolidSpec>())
                CheckPart(solid.Id, Roots(spec, GeometryTokens(solid)));
            void CheckComponent(NestedSpec component, string label)
            {
                if (component?.Spec == null) return;
                var child = component.Spec;
                var placementRoots = new HashSet<string>(Names);
                var placementTokens = (component.Placements ?? new List<PlacementSpec>()).SelectMany(p =>
                    JObject.FromObject(p).Properties().Where(x => new[] { "at", "rotation", "repeat", "length", "from", "to" }.Contains(x.Name)).Select(x => x.Value));
                placementRoots.UnionWith(Roots(spec, placementTokens));
                foreach (var solid in child.Solids ?? new List<SolidSpec>())
                {
                    var childRoots = Roots(child, GeometryTokens(solid));
                    var parentRoots = new HashSet<string>(placementRoots, Names);
                    var missing = new List<string>();
                    foreach (string root in childRoots)
                    {
                        var mapping = (component.Values ?? new Dictionary<string, JToken>()).FirstOrDefault(kv => Names.Equals(kv.Key, root));
                        var childParameter = child.Parameters.FirstOrDefault(p => Names.Equals(p.Name, root));
                        if (mapping.Key == null || !NestedParameterLinks.HasAssociation(spec, childParameter, mapping.Value))
                        { missing.Add(root); continue; }
                        var mappingRoots = Roots(spec, new[] { mapping.Value }, allowPlanes: false);
                        parentRoots.UnionWith(mappingRoots);
                    }
                    if (child.Mode != SpecModes.Parametric) missing.Add("parametric child mode");
                    CheckPart(label + "/" + solid.Id, parentRoots, missing);
                }
                if (component.Fallback != null) CheckComponent(component.Fallback, label + "/fallback");
            }
            foreach (var component in spec.Nested ?? new List<NestedSpec>())
                CheckComponent(component, component?.Id);
            if (errors.Count == 0) errors.AddRange(FlexRepairGuard.CheckMotion(spec, main));
            return errors;
        }

        internal static IEnumerable<JToken> GeometryTokens(SolidSpec solid) => JObject.FromObject(solid).Properties()
            .Where(p => GeometryFields.Contains(p.Name)).Select(p => p.Value);

        internal static HashSet<string> Roots(FamilySpec spec, IEnumerable<JToken> tokens, bool allowPlanes = true)
        {
            var roots = new HashSet<string>(Names);
            var visitedParameters = new HashSet<string>(Names);
            var visitedPlanes = new HashSet<string>(Names);
            var parameters = (spec.Parameters ?? new List<ParamSpec>()).ToDictionary(p => p.Name, Names);
            var planes = (spec.Planes ?? new List<PlaneSpec>()).ToDictionary(p => p.Name, Names);
            void Name(string name)
            {
                if (!visitedParameters.Add(name)) return;
                if (!parameters.TryGetValue(name, out var parameter) || !SpecResolver.IsNumericKind(parameter.Kind)) return;
                var lookup = (spec.Lookups ?? new List<LookupSpec>()).FirstOrDefault(t => (t.Columns ?? new List<string>()).Contains(name, Names));
                if (lookup != null) Name(lookup.Key);
                else if (!string.IsNullOrWhiteSpace(parameter.Formula)) foreach (string dependency in Expr.Identifiers(parameter.Formula)) Name(dependency);
                else roots.Add(parameter.Name);
            }
            void Read(JToken token, bool canUsePlane)
            {
                if (token == null) return;
                if (token is JObject obj)
                {
                    foreach (var property in obj.Properties().Where(p => p.Name != "axis" && p.Name != "plane" && p.Name != "kind")) Read(property.Value, canUsePlane);
                }
                else if (token is JArray array) foreach (var item in array) Read(item, canUsePlane);
                else if (token.Type == JTokenType.String)
                {
                    string expression = token.Value<string>().Trim();
                    if (canUsePlane && planes.TryGetValue(expression, out var plane))
                    {
                        if (visitedPlanes.Add(expression)) Read(plane.Offset, false);
                    }
                    else if (parameters.ContainsKey(expression)) Name(expression);
                    else foreach (string name in Expr.Identifiers(expression)) Name(name);
                }
            }
            foreach (var token in tokens) Read(token, allowPlanes);
            return roots;
        }
    }
}


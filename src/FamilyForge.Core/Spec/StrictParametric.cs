using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Defines the scope of strict native geometry checks and disposable range probes.</summary>
    public static class StrictParametric
    {
        private const int MaxRangeParameters = 4;

        public static void Validate(FamilySpec spec, ValidationResult result)
        {
            if (!spec.StrictParametric) return;
            if (spec.Mode != SpecModes.Parametric || TwoD.Is2D(spec) || spec.EditExisting)
                result.Errors.Add("Strict parametric mode requires a new 3D family in Parametric mode.");
            if (spec.Nested?.Count > 0 || spec.Connectors?.Count > 0 || spec.Symbols?.Count > 0 || spec.PlanSymbol != null)
                result.Errors.Add("Strict parametric checks do not yet cover nested components, connectors, or plan symbols.");

            foreach (var solid in spec.Solids)
            {
                if (solid.IsVoid || solid.Repeat != null || solid.Rotate != null || solid.Fillet != null || solid.InnerRadius != null ||
                    (solid.Kind != SolidKinds.Box && solid.Kind != SolidKinds.Cylinder))
                {
                    result.Errors.Add($"Strict parametric: '{solid.Id}' is outside the measured scope of plain boxes and solid cylinders. Voids, arrays, turns, fillets and hollow forms are unsupported.");
                    continue;
                }
                if (!solid.IntentionalFixed && !ReferencedParameters(spec, solid).Any())
                    result.Errors.Add($"Strict parametric: '{solid.Id}' has no dimension driver. Add a parameter or declare the part intentionalFixed.");
            }
            if (!result.Ok) return;

            var ranged = RangeParameters(spec);
            if (ranged.Count > MaxRangeParameters)
                result.Warnings.Add($"Strict parametric automation samples the first {MaxRangeParameters} ranged dimensions. Add family types for representative values of the remaining dimensions.");
            var samples = RangeSamples(spec);
            if (samples.Count == 0) return;

            var probe = spec.Clone();
            probe.StrictParametric = false;
            probe.Types = samples.ToList();
            var sampleResult = SpecValidator.Validate(probe);
            foreach (var error in sampleResult.Errors)
                result.Errors.Add("Strict parametric range check: " + error);
        }

        /// <summary>Clone nominal values and vary one explicit writable length at a time. Results are never persisted as family types.</summary>
        public static IReadOnlyList<TypeSpec> RangeSamples(FamilySpec spec)
        {
            var samples = new List<TypeSpec>();
            if (!spec.StrictParametric || spec.Types.Count == 0) return samples;
            var baseline = spec.Types[0];
            var resolver = new SpecResolver(spec, baseline);
            var names = new HashSet<string>(spec.Types.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var p in RangeParameters(spec).Take(MaxRangeParameters))
            {
                double min = p.Min.Value, max = p.Max.Value;
                double mid = min / 2 + max / 2;
                foreach (var item in new[] { (name: "minimum", value: min), (name: "midpoint", value: mid), (name: "maximum", value: max) })
                {
                    if (resolver.Lookup(p.Name) is double nominal && Math.Abs(nominal - item.value) < 1e-9) continue;
                    string label = $"Range · {p.Name} · {item.name}";
                    string name = label;
                    for (int n = 2; !names.Add(name); n++) name = $"{label} ({n})";
                    var type = new TypeSpec { Name = name };
                    foreach (var kv in baseline.Values) type.Values.Add(kv.Key, kv.Value?.DeepClone());
                    var key = type.Values.Keys.FirstOrDefault(k => Same(k, p.Name)) ?? p.Name;
                    type.Values[key] = new JValue(item.value);
                    samples.Add(type);
                }
            }
            return samples;
        }

        private static List<ParamSpec> RangeParameters(FamilySpec spec)
        {
            var referenced = new HashSet<string>(spec.Solids.SelectMany(s => ReferencedParameters(spec, s)), StringComparer.OrdinalIgnoreCase);
            var discrete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in spec.Lookups ?? new List<LookupSpec>())
            {
                discrete.Add(table.Key);
                foreach (var name in table.Columns) discrete.Add(name);
            }
            return spec.Parameters.Where(p => p.Kind == ParamKinds.Length && !p.Instance && string.IsNullOrEmpty(p.Formula)
                && p.Min is double min && p.Max is double max && Finite(min) && Finite(max) && max > min
                && referenced.Contains(p.Name) && !discrete.Contains(p.Name)).ToList();
        }

        private static IEnumerable<string> ReferencedParameters(FamilySpec spec, SolidSpec solid)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<string>((solid.Kind == SolidKinds.Box
                    ? new[] { solid.X, solid.Y, solid.Z }.SelectMany(bounds => bounds ?? Enumerable.Empty<JToken>())
                    : (solid.Center ?? Enumerable.Empty<JToken>()).Concat(solid.Range ?? Enumerable.Empty<JToken>()).Concat(new[] { solid.Radius }))
                .Where(IsString).Select(token => ((string)token).Trim()));
            var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (pending.Count > 0)
            {
                string expression = pending.Dequeue();
                if (!processed.Add(expression)) continue;
                var datum = spec.Planes.FirstOrDefault(p => Same(p.Name, expression));
                if (datum != null)
                {
                    if (IsString(datum.Offset)) pending.Enqueue((string)datum.Offset);
                    foreach (var dim in spec.Dimensions.Where(d => Same(d.From, expression) || Same(d.To, expression)))
                        if (!string.IsNullOrWhiteSpace(dim.Param)) pending.Enqueue(dim.Param);
                    continue;
                }
                foreach (var id in Expr.Identifiers(expression))
                {
                    var parameter = spec.Parameters.FirstOrDefault(p => Same(p.Name, id));
                    if (parameter == null || !names.Add(parameter.Name)) continue;
                    if (!string.IsNullOrWhiteSpace(parameter.Formula)) pending.Enqueue(parameter.Formula);
                }
            }
            return names;
        }

        private static bool IsString(JToken token) => token?.Type == JTokenType.String;
        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static bool Finite(double value) => !double.IsInfinity(value) && !double.IsNaN(value);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Sizes to exercise in Revit: every lookup row and representative values across a continuous range.</summary>
    public static class FlexTestValues
    {
        public static bool IsDriven(FamilySpec spec, ParamSpec parameter) =>
            !string.IsNullOrWhiteSpace(parameter.Formula) || (spec.Lookups ?? new List<LookupSpec>())
                .Any(table => table.Columns.Any(name => string.Equals(name, parameter.Name, StringComparison.OrdinalIgnoreCase)));

        public static bool TryValue(TypeSpec type, ParamSpec parameter, out double value)
        {
            var raw = type.Values.TryGetValue(parameter.Name, out var stored) ? stored : parameter.Value;
            return SpecResolver.TryNumber(raw, out value);
        }

        public static IReadOnlyList<double> Candidates(FamilySpec spec, ParamSpec parameter, double current)
        {
            var lookup = (spec.Lookups ?? new List<LookupSpec>()).FirstOrDefault(table =>
                string.Equals(table.Key, parameter.Name, StringComparison.OrdinalIgnoreCase));
            if (lookup != null)
                return lookup.Rows.Keys.Select(Lookups.RowSize).Where(size => size.HasValue)
                    .Select(size => size.Value).Distinct().OrderBy(size => size).ToList();
            if (parameter.Kind == ParamKinds.YesNo) return new[] { 0.0, 1.0 };

            // Match the limits of the FamilyForge numeric sliders when the spec has no explicit bounds.
            double min, max, step;
            switch (parameter.Kind)
            {
                case ParamKinds.Angle: min = -180; max = 180; step = 0.5; break;
                case ParamKinds.Integer: min = 0; max = Math.Max(10, Math.Ceiling(current * 3)); step = 1; break;
                case ParamKinds.Number:
                    max = Math.Max(1, Math.Abs(current) * 3); min = current < 0 ? -max : 0; step = max > 50 ? 1 : 0.01;
                    break;
                default:
                    max = Math.Max(50, Math.Ceiling(current * 3 / 50) * 50);
                    step = max > 3000 ? 10 : max > 600 ? 5 : 1; min = step;
                    break;
            }
            var declared = new List<double> { current };
            foreach (var type in spec.Types)
                if (TryValue(type, parameter, out double value)) declared.Add(value);
            min = parameter.Min ?? Math.Min(min, declared.Min());
            max = parameter.Max ?? Math.Max(max, declared.Max());
            if (min > max) return new double[0];
            var values = new SortedSet<double>();
            void Add(double value, bool exact = false)
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) return;
                if (parameter.Kind == ParamKinds.Integer) value = Math.Round(value);
                else if (!exact) value = Math.Round(value / step) * step;
                if (!exact) value = Math.Round(value, 6);
                if (value >= min - 1e-9 && value <= max + 1e-9) values.Add(value);
            }
            Add(min, true); Add(max, true); Add(current, true);
            if (parameter.Kind == ParamKinds.Integer && max - min <= (parameter.Min.HasValue && parameter.Max.HasValue ? 200 : 32))
                for (double n = Math.Ceiling(min); n <= Math.Floor(max); n++) Add(n);
            else
                foreach (double fraction in new[] { 0.1, 0.25, 0.5, 0.75, 0.9 }) Add(min + (max - min) * fraction);

            // Include the nearby changes and all sizes explicitly used in the family's other types.
            double delta = parameter.Kind == ParamKinds.Angle ? 10 : Math.Max(step, Math.Abs(current) * 0.2);
            Add(current - delta); Add(current + delta);
            foreach (double value in declared) Add(value, true);
            return values.ToList();
        }

        /// <summary>A lookup row or a size between the current value and an explicitly promised range endpoint.</summary>
        public static bool Required(FamilySpec spec, ParamSpec parameter, double current, double value) =>
            (spec.Lookups ?? new List<LookupSpec>()).Any(table => string.Equals(table.Key, parameter.Name, StringComparison.OrdinalIgnoreCase))
            || parameter.Kind == ParamKinds.YesNo
            || (parameter.Min.HasValue && value >= parameter.Min.Value && value <= current)
            || (parameter.Max.HasValue && value <= parameter.Max.Value && value >= current);

        public static JToken Token(ParamSpec parameter, double value) => parameter.Kind == ParamKinds.YesNo
            ? new JValue(value != 0) : new JValue(value);
    }
}

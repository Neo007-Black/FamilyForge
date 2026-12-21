using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public class PartSelection
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("nestedId", NullValueHandling = NullValueHandling.Ignore)] public string NestedId { get; set; }
        [JsonIgnore] public string Label => NestedId == null ? Id : $"{NestedId} / {Id}";
    }

    public sealed class PartEdit : PartSelection
    {
        [JsonProperty("solid")] public SolidSpec Solid { get; set; }
        [JsonProperty("remove", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Remove { get; set; }
    }

    public static class PartRefinement
    {
        private static List<SolidSpec> Solids(FamilySpec spec, PartSelection part) =>
            part.NestedId == null ? spec.Solids : spec.Nested?.FirstOrDefault(n => n.Id == part.NestedId)?.Spec?.Solids;

        private static void PruneEmptyNested(FamilySpec spec)
        {
            if (spec.Nested == null) return;
            spec.Nested.RemoveAll(n => n?.Spec?.Solids == null || n.Spec.Solids.Count == 0);
            if (spec.Nested.Count == 0) spec.Nested = null;
        }

        public static void CheckSelection(FamilySpec spec, List<PartSelection> parts)
        {
            if (parts == null || parts.Count == 0 || parts.Any(p => p == null || !HasPart(spec, p)))
                throw new FormatException("Select geometry parts from the current preview.");
        }

        private static bool HasPart(FamilySpec spec, PartSelection part) =>
            Solids(spec, part)?.Any(s => s.Id == part.Id) == true;

        public static bool HasChangesOutsideSelection(FamilySpec original, FamilySpec revised, List<PartSelection> selection)
        {
            var origMasked = original.Clone();
            var revMasked = revised.Clone();
            foreach (var part in selection)
            {
                Solids(origMasked, part)?.RemoveAll(s => s.Id == part.Id);
                Solids(revMasked, part)?.RemoveAll(s => s.Id == part.Id);
            }
            PruneEmptyNested(origMasked);
            PruneEmptyNested(revMasked);
            return !JToken.DeepEquals(JObject.FromObject(origMasked), JObject.FromObject(revMasked));
        }

        public static List<string> ApplyParameterEdits(FamilySpec revised, JArray edits)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = new List<string>();
            foreach (var entry in edits ?? new JArray())
            {
                if (!(entry is JObject edit) || edit["name"]?.Type != JTokenType.String ||
                    edit.Properties().Any(p => p.Name != "name" && p.Name != "type" && p.Name != "value") ||
                    (edit["type"] != null && edit["type"].Type != JTokenType.String))
                    throw new FormatException("A shared parameter edit must specify its name, value, and optionally an existing family type.");

                string name = (string)edit["name"];
                string typeName = (string)edit["type"];
                if (!seen.Add($"{typeName}\n{name}")) throw new FormatException($"Shared parameter '{name}' was edited twice for the same scope.");
                var param = revised.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                var value = edit["value"];
                if (param == null || !string.IsNullOrWhiteSpace(param.Formula) ||
                    (revised.Lookups?.Any(l => l.Columns?.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) == true) ?? false) ||
                    !(param.Kind == ParamKinds.YesNo ? value?.Type == JTokenType.Boolean
                        : SpecResolver.IsNumericKind(param.Kind) && SpecResolver.TryNumber(value, out _)
                          && (value.Type == JTokenType.Integer || (param.Kind != ParamKinds.Integer && value.Type == JTokenType.Float))))
                    throw new FormatException($"'{name}' must be an editable parent Yes/No or numeric parameter with a matching value.");

                var type = typeName == null ? null : revised.Types.FirstOrDefault(t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase));
                if (typeName != null && type == null) throw new FormatException($"Unknown family type '{typeName}'.");
                var key = type?.Values.Keys.FirstOrDefault(k => string.Equals(k, param.Name, StringComparison.OrdinalIgnoreCase)) ?? param.Name;
                var before = type != null && type.Values.TryGetValue(key, out var previous) ? previous : param.Value;
                if (JToken.DeepEquals(before, value)) continue;
                if (type == null) param.Value = value.DeepClone();
                else type.Values[key] = value.DeepClone();
                changed.Add($"Shared parameter {param.Name} ({type?.Name ?? "default"}) · {Display(before)} → {Display(value)}");
            }
            return changed;
        }

        public static FamilySpec Apply(FamilySpec spec, List<PartSelection> selection, List<PartEdit> edits, out List<string> changed)
        {
            CheckSelection(spec, selection);
            var allowed = new HashSet<(string nestedId, string id)>(selection.Select(p => (p.NestedId, p.Id)));
            var revised = spec.Clone();
            changed = new List<string>();
            foreach (var edit in edits ?? new List<PartEdit>())
            {
                if (edit == null || !allowed.Remove((edit.NestedId, edit.Id)))
                    throw new FormatException("The AI tried to add, rename, remove, or edit a part outside the selection.");
                var solids = Solids(revised, edit);
                int index = solids?.FindIndex(s => s.Id == edit.Id) ?? -1;
                if (index < 0)
                    throw new FormatException("The AI tried to add, rename, remove, or edit a part outside the selection.");
                if (edit.Remove)
                {
                    solids.RemoveAt(index);
                    changed.Add($"{edit.Label} · removed");
                    continue;
                }
                if (edit.Solid == null || edit.Solid.Id != edit.Id)
                    throw new FormatException("The AI tried to add, rename, remove, or edit a part outside the selection.");
                var before = JObject.FromObject(solids[index]);
                var after = JObject.FromObject(edit.Solid);
                var keys = before.Properties().Select(p => p.Name).Union(after.Properties().Select(p => p.Name));
                var fields = keys.Where(key => !JToken.DeepEquals(before[key], after[key])).ToList();
                if (fields.Count == 0) continue;
                solids[index] = edit.Solid;
                changed.AddRange(fields.Select(field => $"{edit.Label} · {field}: {Display(before[field])} → {Display(after[field])}"));
            }
            PruneEmptyNested(revised);
            if (!TwoD.Is2D(revised) && !LineArrays.IsArrayFamily(revised) && !Nested.HasPhysicalSolid(revised) && !revised.EditExisting &&
                (revised.Solids.Count == 0 || revised.Solids.All(s => s.IsVoid)))
                throw new FormatException("Cannot remove all solids from the family — at least one non-void solid must remain.");
            return revised;
        }

        private static string Display(JToken value)
        {
            string text = value?.ToString(Formatting.None) ?? "unset";
            return text.Length <= 110 ? text : text.Substring(0, 107) + "…";
        }
    }
}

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
    }

    public static class PartRefinement
    {
        private static List<SolidSpec> Solids(FamilySpec spec, PartSelection part) =>
            part.NestedId == null ? spec.Solids : spec.Nested?.FirstOrDefault(n => n.Id == part.NestedId)?.Spec?.Solids;

        public static void CheckSelection(FamilySpec spec, List<PartSelection> parts)
        {
            if (parts == null || parts.Count == 0 || parts.Any(p => p == null || !HasPart(spec, p)))
                throw new FormatException("Select geometry parts from the current preview.");
        }

        private static bool HasPart(FamilySpec spec, PartSelection part) =>
            Solids(spec, part)?.Any(s => s.Id == part.Id) == true;

        public static FamilySpec Apply(FamilySpec spec, List<PartSelection> selection, List<PartEdit> edits, out List<string> changed)
        {
            CheckSelection(spec, selection);
            var allowed = new HashSet<(string nestedId, string id)>(selection.Select(p => (p.NestedId, p.Id)));
            var revised = spec.Clone();
            changed = new List<string>();
            foreach (var edit in edits ?? new List<PartEdit>())
            {
                if (edit?.Solid == null || edit.Solid.Id != edit.Id || !allowed.Remove((edit.NestedId, edit.Id)))
                    throw new FormatException("The AI tried to add, rename, or edit a part outside the selection.");
                var solids = Solids(revised, edit);
                int index = solids.FindIndex(s => s.Id == edit.Id);
                var before = JObject.FromObject(solids[index]);
                var after = JObject.FromObject(edit.Solid);
                var keys = before.Properties().Select(p => p.Name).Union(after.Properties().Select(p => p.Name));
                var fields = keys.Where(key => !JToken.DeepEquals(before[key], after[key])).ToList();
                if (fields.Count == 0) continue;
                solids[index] = edit.Solid;
                changed.AddRange(fields.Select(field => $"{edit.Label} · {field}: {Display(before[field])} → {Display(after[field])}"));
            }
            return revised;
        }

        private static string Display(JToken value)
        {
            string text = value?.ToString(Formatting.None) ?? "unset";
            return text.Length <= 110 ? text : text.Substring(0, 107) + "…";
        }
    }
}

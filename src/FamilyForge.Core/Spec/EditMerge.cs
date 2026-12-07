using System;
using System.Collections.Generic;
using System.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>"Edit existing .rfa": merges the AI's updates/additions/deletions with the open family's parameters, materials, planes and types.</summary>
    public static class EditMerge
    {
        /// <summary>The AI's changes plus every existing parameter, material, plane and type it did not delete or override, so the spec validates and Revit reuses them.</summary>
        public static void Merge(FamilySpec additions, FamilySpec skeleton)
        {
            additions.EditExisting = true;
            if (string.IsNullOrWhiteSpace(additions.Category)
                || string.Equals(additions.Category, "Auto", StringComparison.OrdinalIgnoreCase)
                || string.Equals(additions.Category, "Generic Models", StringComparison.OrdinalIgnoreCase))
                additions.Category = skeleton.Category;

            var deletedParams = new HashSet<string>(
                (additions.DeleteParameters ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var deletedTypes = new HashSet<string>(
                (additions.DeleteTypes ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
                StringComparer.OrdinalIgnoreCase);

            if (additions.Parameters != null)
            {
                additions.Parameters.RemoveAll(p => p != null && deletedParams.Contains(p.Name ?? ""));
                foreach (var p in additions.Parameters.Where(p => p != null)) p.UpdateExisting = true;
            }
            else additions.Parameters = new List<ParamSpec>();

            foreach (var p in skeleton.Parameters)
            {
                if (deletedParams.Contains(p.Name)) continue;
                var over = additions.Parameters.FirstOrDefault(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
                if (over == null) additions.Parameters.Add(p);
                else if (over.Value == null && string.IsNullOrWhiteSpace(over.Formula)) over.Value = p.Value;
            }

            var formulaParams = new HashSet<string>(
                additions.Parameters.Where(p => !string.IsNullOrWhiteSpace(p.Formula)).Select(p => p.Name),
                StringComparer.OrdinalIgnoreCase);

            additions.Materials = additions.Materials ?? new List<MaterialSpec>();
            if (skeleton.Materials != null)
                foreach (var m in skeleton.Materials)
                    if (!additions.Materials.Any(x => x.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase))) additions.Materials.Add(m);

            additions.Planes = additions.Planes ?? new List<PlaneSpec>();
            foreach (var pl in skeleton.Planes)
                if (!additions.Planes.Any(x => x.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))) additions.Planes.Add(pl);

            additions.Types = additions.Types ?? new List<TypeSpec>();
            additions.Types.RemoveAll(t => t != null && deletedTypes.Contains(t.Name ?? ""));
            foreach (var t in additions.Types)
            {
                if (t?.Values == null) continue;
                foreach (var key in t.Values.Keys.Where(k => deletedParams.Contains(k) || formulaParams.Contains(k)).ToList())
                    t.Values.Remove(key);
            }
            foreach (var t in skeleton.Types)
            {
                if (deletedTypes.Contains(t.Name)) continue;
                var have = additions.Types.FirstOrDefault(x => x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
                if (have == null)
                {
                    var copy = new TypeSpec { Name = t.Name };
                    foreach (var kv in t.Values)
                        if (!deletedParams.Contains(kv.Key) && !formulaParams.Contains(kv.Key)) copy.Values[kv.Key] = kv.Value;
                    additions.Types.Add(copy);
                    continue;
                }
                foreach (var kv in t.Values)
                    if (!deletedParams.Contains(kv.Key) && !formulaParams.Contains(kv.Key) && !have.Values.ContainsKey(kv.Key)) have.Values[kv.Key] = kv.Value;
            }

            // Keep the existing types' order, first type first.
            if (skeleton.Types.Count > 0)
                additions.Types = additions.Types.OrderBy(x => { int i = skeleton.Types.FindIndex(t => t.Name.Equals(x.Name, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).ToList();
        }
    }
}

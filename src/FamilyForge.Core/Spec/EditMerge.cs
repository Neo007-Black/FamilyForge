using System;
using System.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>"Edit existing .rfa": the AI returns additions only; the family's own parameters, planes and types are merged in.</summary>
    public static class EditMerge
    {
        /// <summary>The AI's additions plus every existing parameter, plane and type it did not mention, so the spec validates and Revit reuses them.</summary>
        public static void Merge(FamilySpec additions, FamilySpec skeleton)
        {
            additions.EditExisting = true;
            additions.Category = skeleton.Category;
            foreach (var p in skeleton.Parameters)
                if (!additions.Parameters.Any(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))) additions.Parameters.Add(p);
            foreach (var pl in skeleton.Planes)
                if (!additions.Planes.Any(x => x.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))) additions.Planes.Add(pl);
            foreach (var t in skeleton.Types)
            {
                var have = additions.Types.FirstOrDefault(x => x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
                if (have == null) { additions.Types.Add(t); continue; }
                foreach (var kv in t.Values) if (!have.Values.ContainsKey(kv.Key)) have.Values[kv.Key] = kv.Value;
            }
            // Keep the existing types' order, first type first.
            if (skeleton.Types.Count > 0)
                additions.Types = additions.Types.OrderBy(x => { int i = skeleton.Types.FindIndex(t => t.Name.Equals(x.Name, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).ToList();
        }

    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public class CheckReport
    {
        [JsonProperty("passed")] public List<string> Passed { get; set; } = new List<string>();
        [JsonProperty("notes")] public List<string> Notes { get; set; } = new List<string>();
        [JsonProperty("overallSize")] public double[] OverallSize { get; set; }
        [JsonProperty("solidCount")] public int SolidCount { get; set; }
        [JsonProperty("parameterCount")] public int ParameterCount { get; set; }
        [JsonProperty("formulaCount")] public int FormulaCount { get; set; }
        [JsonProperty("typeCount")] public int TypeCount { get; set; }
        [JsonProperty("sizeCheck")] public List<SizeCheckRow> SizeCheck { get; set; } = new List<SizeCheckRow>();
        [JsonProperty("disconnectedGroups")] public List<List<string>> DisconnectedGroups { get; set; } = new List<List<string>>();
    }

    /// <summary>Cheap geometric sanity checks run before anything touches Revit.</summary>
    public static class SpecChecks
    {
        public static CheckReport Run(FamilySpec spec, ValidationResult validation = null)
        {
            var rep = new CheckReport
            {
                SolidCount = spec.Solids.Count + (spec.Nested ?? new List<NestedSpec>()).Sum(n => (n.Spec?.Solids.Count ?? 0) * (n.Placements?.Count ?? 0)),
                ParameterCount = spec.Parameters.Count,
                FormulaCount = spec.Parameters.Count(p => !string.IsNullOrWhiteSpace(p.Formula)),
                TypeCount = spec.Types.Count,
            };
            var res = new SpecResolver(spec, spec.Types.FirstOrDefault());
            var solids = new List<ResolvedSolid>();
            foreach (var s in spec.Solids)
            {
                try { solids.AddRange(res.ResolveAll(s)); } catch (FormatException) { }
            }
            try { solids.AddRange(Nested.ResolveAll(spec, res)); } catch (FormatException) { }
            if (spec.Nested != null && spec.Nested.Count > 0)
                rep.Passed.Add("Nested families: " + string.Join(", ", spec.Nested.Where(n => n != null).Select(n => $"{n.Spec?.Name ?? n.Id} ×{n.Placements?.Count ?? 0}")) + ".");
            var real = solids.Where(s => !s.IsVoid).ToList();
            if (real.Count > 0)
            {
                var min = new double[3]; var max = new double[3];
                for (int i = 0; i < 3; i++) { min[i] = real.Min(s => s.Min[i]); max[i] = real.Max(s => s.Max[i]); }
                rep.OverallSize = new[] { Math.Round(max[0] - min[0]), Math.Round(max[1] - min[1]), Math.Round(max[2] - min[2]) };
                rep.Passed.Add($"Overall size {rep.OverallSize[0]} x {rep.OverallSize[1]} x {rep.OverallSize[2]} mm (W x D x H).");
                if (!spec.EditExisting)
                {
                    if (Fittings.IsFitting(spec) || Fittings.IsAccessory(spec))
                        CheckFittingCenter(spec, res, min, max, rep);
                    else if (FamilyTemplates.IsWindow(spec))
                    {
                        double cx = (min[0] + max[0]) / 2;
                        if (Math.Abs(cx) > 5) rep.Notes.Add($"The X centre is at {cx:0} mm, not on Center (Left/Right).");
                    }
                    else if (FamilyTemplates.IsDoor(spec))
                    {
                        if (Math.Abs(min[2]) > 5)
                            rep.Notes.Add($"The lowest door solid starts at Z = {min[2]:0} mm, not on the Ref. Level.");
                        double cx = (min[0] + max[0]) / 2;
                        if (Math.Abs(cx) > 5) rep.Notes.Add($"The X centre is at {cx:0} mm, not on Center (Left/Right).");
                    }
                    else
                    {
                        if (Math.Abs(min[2]) > 1)
                            rep.Notes.Add($"The lowest solid starts at Z = {min[2]:0} mm, not on the Ref. Level.");
                        double cx = (min[0] + max[0]) / 2, cy = (min[1] + max[1]) / 2;
                        if (string.Equals(spec.TemplateKind, "wall based", StringComparison.OrdinalIgnoreCase))
                        {
                            if (Math.Abs(cx) > 5) rep.Notes.Add($"The X centre is at {cx:0} mm, not on Center (Left/Right).");
                            if (min[1] > 1 || max[1] < -1) rep.Notes.Add($"Wall-based family does not meet Placement Side (Y = 0); Y spans {min[1]:0} to {max[1]:0} mm.");
                        }
                        else if (Math.Abs(cx) > 5 || Math.Abs(cy) > 5)
                            rep.Notes.Add($"The footprint centre is at ({cx:0}, {cy:0}) mm, not on the insertion point.");
                    }
                }
            }

            // Disconnected parts: union-find on touching bounding boxes (1 mm tolerance).
            var parent = Enumerable.Range(0, real.Count).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            for (int i = 0; i < real.Count; i++)
                for (int j = i + 1; j < real.Count; j++)
                    if (Touch(real[i], real[j], 1.0)) parent[Find(i)] = Find(j);
            var groups = Enumerable.Range(0, real.Count).GroupBy(Find).Select(g => g.Select(i => real[i].Id).ToList()).ToList();
            if (groups.Count > 1)
            {
                rep.DisconnectedGroups = groups.OrderByDescending(g => g.Count).ToList();
                rep.Notes.Add($"{groups.Count} groups of parts do not touch: " +
                              string.Join(" | ", rep.DisconnectedGroups.Select(g => string.Join(", ", g.Take(6)) + (g.Count > 6 ? "…" : ""))) +
                              ". Connect parts that belong together.");
            }
            else if (real.Count > 0)
            {
                if (IsDoor(spec)) rep.Notes.Add("Check the closed leaf clearance and hinge or guide attachment in Revit. Overlapping bounds cannot verify door fit.");
                else rep.Passed.Add("All parts connect.");
            }

            if (IsDoor(spec))
                foreach (var swing in spec.Parameters.Where(p => p.Kind == ParamKinds.Angle
                    && (p.Name.IndexOf("swing", StringComparison.OrdinalIgnoreCase) >= 0
                        || string.Equals(p.Name, "Door Opening Angle", StringComparison.OrdinalIgnoreCase))))
                    if (!MovesDoor(spec, swing.Name))
                        rep.Notes.Add($"'{swing.Name}' does not drive 3D door rotation. Check the leaf and its hardware before publishing the family.");

            if (!spec.EditExisting)
                foreach (var v in solids.Where(s => s.IsVoid))
                    if (!real.Any(s => Touch(s, v, 0))) rep.Notes.Add($"Void '{v.Id}' does not cut any solid.");
            if (spec.EditExisting)
            {
                if (spec.DeleteElements?.Count > 0) rep.Passed.Add($"Deletes {spec.DeleteElements.Count} existing element(s): #" + string.Join(", #", spec.DeleteElements) + ".");
                if (spec.DeleteParameters?.Count > 0) rep.Passed.Add("Deletes parameter(s): " + string.Join(", ", spec.DeleteParameters) + ".");
                if (spec.DeleteTypes?.Count > 0) rep.Passed.Add("Deletes type(s): " + string.Join(", ", spec.DeleteTypes) + ".");
            }

            if (spec.Mode == SpecModes.Parametric)
            {
                rep.Passed.Add($"{spec.Planes.Count} reference planes, {spec.Dimensions.Count} labelled dimensions, {spec.Equalities.Count} equalities.");
                if (spec.Types.Count > 1) rep.Passed.Add($"{spec.Types.Count} types resolve without errors.");
            }
            try { rep.SizeCheck = SizeCheck.Run(spec); } catch (Exception) { }
            if (rep.SizeCheck.Count > 0)
            {
                int off = rep.SizeCheck.Count(r => !r.Ok);
                if (off == 0) rep.Passed.Add($"Size check: all {rep.SizeCheck.Count} drawing dimensions match.");
                else foreach (var r in rep.SizeCheck.Where(r => !r.Ok))
                    rep.Notes.Add(r.Family.HasValue
                        ? $"Size check: {r.Label} is {r.Family:0.#} mm in the family but {r.Drawing:0.#} mm on the drawing ({r.Note})."
                        : $"Size check: {r.Label} can't be measured ({r.Note}).");
            }
            if (validation != null)
            {
                rep.Notes.AddRange(validation.Warnings);
                rep.Passed.AddRange(validation.Fixes.Select(f => "Auto-fixed: " + f));
            }
            return rep;
        }

        private static bool IsDoor(FamilySpec spec) => !string.IsNullOrWhiteSpace(spec.BuiltInCategory)
            ? string.Equals(spec.BuiltInCategory, "OST_Doors", StringComparison.OrdinalIgnoreCase)
            : string.Equals(spec.Category, "Doors", StringComparison.OrdinalIgnoreCase);

        private static bool MovesDoor(FamilySpec spec, string parameter)
        {
            bool Depends(FamilySpec family, JToken expression, string target, HashSet<string> seen)
            {
                if (expression?.Type != JTokenType.String) return false;
                foreach (var name in Expr.Identifiers((string)expression))
                {
                    if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase)) return true;
                    if (!seen.Add(name)) continue;
                    var driver = family.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (driver?.Formula != null && Depends(family, new JValue(driver.Formula), target, seen)) return true;
                }
                return false;
            }

            bool Uses(FamilySpec family, JToken expression, string target) =>
                Depends(family, expression, target, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            if (spec.Solids.Any(solid => Uses(spec, solid.Rotate?.Angle, parameter))) return true;
            foreach (var component in spec.Nested ?? new List<NestedSpec>())
            {
                if (component.Placements?.Any(p => Uses(spec, p.Rotation, parameter)) == true) return true;
                if (component.Spec == null || component.Values == null) continue;
                foreach (var binding in component.Values)
                    if (Uses(spec, binding.Value, parameter)
                        && component.Spec.Solids.Any(solid => Uses(component.Spec, solid.Rotate?.Angle, binding.Key))) return true;
            }
            return false;
        }

        private static void CheckFittingCenter(FamilySpec spec, SpecResolver res, double[] min, double[] max, CheckReport rep)
        {
            const double tolerance = 1;
            var connectors = Connectors.ResolveAll(spec, res);
            bool inline = connectors.Count == 2 && connectors[0].Dir.Zip(connectors[1].Dir, (a, b) => a * b).Sum() < -0.999;
            var center = inline ? connectors[0].At.Zip(connectors[1].At, (a, b) => (a + b) / 2).ToArray() : null;
            if (inline && (Math.Abs(center[0]) > tolerance || Math.Abs(center[1]) > tolerance))
                rep.Notes.Add($"In plan view, the inline connector midpoint is at ({center[0]:0.#}, {center[1]:0.#}) mm. Align it to both center reference planes (X = 0, Y = 0).");
            else if (spec.PartType != "Elbow" && (min[0] > tolerance || max[0] < -tolerance || min[1] > tolerance || max[1] < -tolerance))
                rep.Notes.Add("In plan view, the fitting or accessory geometry misses the intersection of the center reference planes (X = 0, Y = 0).");

            bool levelRun = inline && Math.Abs(connectors[0].At[2] - connectors[1].At[2]) <= tolerance;
            if (levelRun && Math.Abs(center[2]) > tolerance)
                rep.Notes.Add($"In elevation, the inline run is at Z = {center[2]:0.#} mm. Align it to Z = 0 (Ref. Level / Center Elevation).");
            else if (min[2] > tolerance || max[2] < -tolerance)
                rep.Notes.Add($"Fitting or accessory should be centred on Z = 0 (Ref. Level / Center Elevation); geometry spans Z = {min[2]:0} to {max[2]:0} mm.");
        }

        private static bool Touch(ResolvedSolid a, ResolvedSolid b, double tol)
        {
            for (int i = 0; i < 3; i++)
                if (a.Max[i] + tol < b.Min[i] || b.Max[i] + tol < a.Min[i]) return false;
            return true;
        }
    }
}

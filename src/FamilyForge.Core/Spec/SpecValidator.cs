using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public class ValidationResult
    {
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public List<string> Fixes { get; } = new List<string>();
        public bool Ok => Errors.Count == 0;
        public override string ToString() => string.Join("\n", Errors.Select(e => "- " + e));
    }

    /// <summary>Repairs harmless omissions, then checks everything the Revit builder relies on.</summary>
    public static class SpecValidator
    {
        public const int MaxSolids = 400;
        private const double Tol = 0.5; // mm
        private static readonly Regex Hex = new Regex("^#[0-9A-Fa-f]{6}$");
        private static readonly Regex BuiltInCategoryName = new Regex(@"\AOST_[a-z][a-z0-9_]{0,127}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Fill in safe defaults so the AI is not sent back for trivia.</summary>
        public static void Normalize(FamilySpec s, ValidationResult r, string requestedMode = null)
        {
            s.Parameters = s.Parameters ?? new List<ParamSpec>();
            s.Materials = s.Materials ?? new List<MaterialSpec>();
            s.Planes = s.Planes ?? new List<PlaneSpec>();
            s.Dimensions = s.Dimensions ?? new List<DimSpec>();
            s.Equalities = s.Equalities ?? new List<List<string>>();
            s.Solids = s.Solids ?? new List<SolidSpec>();
            s.Types = s.Types ?? new List<TypeSpec>();
            if (s.DeleteElements != null)
            {
                s.DeleteElements = s.DeleteElements.Where(id => id > 0).Distinct().ToList();
                if (s.DeleteElements.Count == 0) s.DeleteElements = null;
            }
            if (s.DeleteParameters != null)
            {
                s.DeleteParameters = s.DeleteParameters.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (s.DeleteParameters.Count == 0) s.DeleteParameters = null;
            }
            if (s.DeleteTypes != null)
            {
                s.DeleteTypes = s.DeleteTypes.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (s.DeleteTypes.Count == 0) s.DeleteTypes = null;
            }
            NormalizeFidelity(s);
            Visibility.Normalize(s);
            Angles.Normalize(s);
            Connectors.Normalize(s);
            Lookups.Normalize(s);
            Fittings.Normalize(s);
            TwoD.Normalize(s);
            s.BuiltInCategory = string.IsNullOrWhiteSpace(s.BuiltInCategory) ? null : s.BuiltInCategory.Trim();
            s.TemplateKind = string.IsNullOrWhiteSpace(s.TemplateKind) ? null : FamilyTemplates.Normalize(s.TemplateKind) ?? s.TemplateKind.Trim();
            PlanSymbols.Normalize(s);
            s.Mode = (s.Mode ?? "").Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(requestedMode) && s.Mode != requestedMode)
            {
                r.Fixes.Add($"Mode set to '{requestedMode}' as requested.");
                s.Mode = requestedMode;
            }
            Angles.Promote(s, r);
            foreach (var p in s.Parameters) p.Kind = (p.Kind ?? ParamKinds.Length).Trim().ToLowerInvariant();
            foreach (var p in s.Planes) p.Axis = (p.Axis ?? "").Trim().ToLowerInvariant();
            foreach (var so in s.Solids)
            {
                string kind = (so.Kind ?? "").Trim();
                so.Kind = SolidKinds.All.FirstOrDefault(k => string.Equals(k, kind, StringComparison.OrdinalIgnoreCase))
                          ?? (string.Equals(kind, "swept_blend", StringComparison.OrdinalIgnoreCase) || string.Equals(kind, "swept-blend", StringComparison.OrdinalIgnoreCase) ? SolidKinds.SweptBlend
                          : string.Equals(kind, "blend", StringComparison.OrdinalIgnoreCase) ? SolidKinds.Loft
                          : string.Equals(kind, "hex", StringComparison.OrdinalIgnoreCase) || string.Equals(kind, "prism", StringComparison.OrdinalIgnoreCase) ? SolidKinds.Polygon
                          : kind.ToLowerInvariant());
                if (so.Axis != null) so.Axis = so.Axis.Trim().ToLowerInvariant();
                if (so.Plane != null) so.Plane = so.Plane.Trim().ToLowerInvariant();
            }

            ReferencePlaneRecovery.Restore(s, r);

            // Ids for unnamed solids.
            int n = 1;
            foreach (var so in s.Solids.Where(x => string.IsNullOrWhiteSpace(x.Id))) so.Id = $"solid{n++}";

            // Material parameters referenced by materials but not declared.
            foreach (var m in s.Materials.Where(m => !string.IsNullOrWhiteSpace(m.Param)))
            {
                if (!s.Parameters.Any(p => Eq(p.Name, m.Param)))
                {
                    s.Parameters.Add(new ParamSpec { Name = m.Param, Kind = ParamKinds.Material, Value = m.Name });
                    r.Fixes.Add($"Added material parameter '{m.Param}'.");
                }
            }

            // Materials used by solids or material parameter defaults/types but not declared get a neutral grey.
            var usedMats = s.Solids.Select(x => x.Material)
                .Concat(s.Parameters.Where(p => p.Kind == ParamKinds.Material && p.Value?.Type == JTokenType.String).Select(p => p.Value.Value<string>()))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var mat in usedMats)
            {
                if (!s.Materials.Any(m => Eq(m.Name, mat)))
                {
                    s.Materials.Add(new MaterialSpec { Name = mat, Color = "#9E9E9E" });
                    r.Fixes.Add($"Declared missing material '{mat}'.");
                }
            }

            // In complex mode planes and dimensions are not built.
            if (s.Mode == SpecModes.Complex && (s.Dimensions.Count > 0 || s.Equalities.Count > 0))
            {
                s.Dimensions.Clear(); s.Equalities.Clear();
                r.Fixes.Add("Removed dimensions/equalities: Complex 3D families have fixed geometry.");
            }

            // A default type built from the parameter defaults.
            if (s.Types.Count == 0)
            {
                s.Types.Add(new TypeSpec { Name = string.IsNullOrWhiteSpace(s.Name) ? "Default" : s.Name });
                r.Fixes.Add("Added a default type.");
            }
        }

        /// <summary>
        /// Enforces the confirmed parameter &amp; type rules for newly generated/updated families:
        /// - Parametric mode: non-material parameters (except built-in Door/Window template Type params) become Instance, single default type unless preserveTypes/HasTypeTable.
        /// - Complex 3D mode: clears flex planes/dimensions/equalities and makes all info parameters Type.
        /// - EditExisting &amp; 2D families keep existing parameters and types untouched.
        /// </summary>
        public static void ApplyModeParameterRules(FamilySpec s, ValidationResult r = null, bool preserveTypes = false)
        {
            if (s == null || s.EditExisting || TwoD.Is2D(s)) return;
            s.Parameters = s.Parameters ?? new List<ParamSpec>();
            s.Types = s.Types ?? new List<TypeSpec>();
            bool keepTypes = preserveTypes || s.HasTypeTable;

            if (s.Mode == SpecModes.Parametric)
            {
                var tableDrivenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (keepTypes && s.Types.Count > 1)
                    foreach (var t in s.Types.Where(t => t?.Values != null))
                        foreach (var k in t.Values.Keys)
                            tableDrivenNames.Add(k);

                foreach (var p in s.Parameters)
                {
                    if (string.Equals(p.Kind, ParamKinds.Material, StringComparison.OrdinalIgnoreCase))
                        p.Instance = false;
                    else if (FamilyTemplates.IsDoorOrWindowTemplateTypeParam(s, p.Name))
                        p.Instance = false;
                    else if (tableDrivenNames.Contains(p.Name))
                        p.Instance = false;
                    else
                        p.Instance = true;
                }

                foreach (var n in s.Nested ?? new List<NestedSpec>())
                {
                    if (n?.Spec == null) continue;
                    n.Spec.Parameters = n.Spec.Parameters ?? new List<ParamSpec>();
                    bool nestedParametric = string.Equals(n.Spec.Mode, SpecModes.Parametric, StringComparison.OrdinalIgnoreCase);
                    foreach (var cp in n.Spec.Parameters)
                        cp.Instance = nestedParametric && !string.Equals(cp.Kind, ParamKinds.Material, StringComparison.OrdinalIgnoreCase);
                }

                if (!keepTypes)
                {
                    string defName = string.IsNullOrWhiteSpace(s.Name) ? "Default" : s.Name.Trim();
                    if (s.Types.Count == 0)
                        s.Types.Add(new TypeSpec { Name = defName });
                    else
                    {
                        var first = s.Types[0] ?? new TypeSpec();
                        if (first.Values != null)
                        {
                            foreach (var kv in first.Values)
                            {
                                var p = s.Parameters.FirstOrDefault(x => Eq(x.Name, kv.Key));
                                if (p != null && string.IsNullOrWhiteSpace(p.Formula))
                                    p.Value = kv.Value?.DeepClone();
                            }
                        }
                        first.Name = defName;
                        if (s.Types.Count > 1)
                        {
                            s.Types = new List<TypeSpec> { first };
                            r?.Fixes.Add("Kept a single default type (Parametric mode uses Instance parameters).");
                        }
                    }
                }
                Nested.PropagateInstance(s);
            }
            else if (s.Mode == SpecModes.Complex)
            {
                if (s.Planes != null && s.Planes.Count > 0) s.Planes.Clear();
                if (s.Dimensions != null && s.Dimensions.Count > 0) s.Dimensions.Clear();
                if (s.Equalities != null && s.Equalities.Count > 0) s.Equalities.Clear();

                foreach (var p in s.Parameters) p.Instance = false;
                foreach (var n in s.Nested ?? new List<NestedSpec>())
                    if (n?.Spec?.Parameters != null)
                        foreach (var cp in n.Spec.Parameters) cp.Instance = false;

                if (!keepTypes && s.Types.Count > 1)
                {
                    s.Types = new List<TypeSpec> { s.Types[0] };
                    r?.Fixes.Add("Kept a single type for Complex 3D mode.");
                }
            }
        }

        /// <summary>Tidy the AI's questions and drawing dimensions; these never block a build.</summary>
        private static void NormalizeFidelity(FamilySpec s)
        {
            if (s.Questions != null)
            {
                int n = 0;
                s.Questions = s.Questions.Where(q => q != null && !string.IsNullOrWhiteSpace(q.Question)).Take(3).ToList();
                foreach (var q in s.Questions)
                {
                    n++;
                    if (string.IsNullOrWhiteSpace(q.Id)) q.Id = "q" + n;
                    q.Options = (q.Options ?? new List<string>()).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct().Take(q.Multi ? 10 : 4).ToList();
                    if (q.Multi && q.AssumedList != null)
                        q.AssumedList = q.AssumedList.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Where(a => q.Options.Contains(a)).Distinct().ToList();
                }
                if (s.Questions.Count == 0) s.Questions = null;
            }
            if (s.ReferenceViews != null)
            {
                var ok = new[] { "front", "back", "left", "right", "top", "3d" };
                s.ReferenceViews = s.ReferenceViews.Where(v => v != null && v.Image >= 1).Take(8).ToList();
                foreach (var v in s.ReferenceViews)
                {
                    v.View = (v.View ?? "3d").Trim().ToLowerInvariant();
                    if (v.View == "side") v.View = "right";
                    if (v.View == "plan") v.View = "top";
                    if (!ok.Contains(v.View)) v.View = "3d";
                }
                if (s.ReferenceViews.Count == 0) s.ReferenceViews = null;
            }
            if (s.DrawingDims != null)
            {
                s.DrawingDims = s.DrawingDims.Where(d => d != null && d.Value > 0 && !string.IsNullOrWhiteSpace(d.Measure)).Take(40).ToList();
                foreach (var d in s.DrawingDims) { d.Measure = d.Measure.Trim(); if (string.IsNullOrWhiteSpace(d.Label)) d.Label = d.Measure; }
                if (s.DrawingDims.Count == 0) s.DrawingDims = null;
            }
        }

        public static ValidationResult Validate(FamilySpec s, string requestedMode = null, bool recoverNestedLinks = false)
        {
            var r = new ValidationResult();
            if (s == null) { r.Errors.Add("Spec is empty."); return r; }
            Normalize(s, r, requestedMode);
            if (recoverNestedLinks) NestedParameterLinks.Recover(s, r);

            if (string.IsNullOrWhiteSpace(s.Name)) r.Errors.Add("'name' is required.");
            if (s.BuiltInCategory != null && !BuiltInCategoryName.IsMatch(s.BuiltInCategory))
                r.Errors.Add("'builtInCategory' must be a Revit built-in category name such as OST_DuctTerminal.");
            if (s.TemplateKind != null)
            {
                if (FamilyTemplates.Normalize(s.TemplateKind) == null)
                    r.Errors.Add($"Unknown 'templateKind' '{s.TemplateKind}'.");
                else if (TwoD.Is2D(s) && s.TemplateKind != (s.FamilyKind == TwoD.Detail ? "detail item" : "annotation"))
                    r.Errors.Add($"Template placement '{s.TemplateKind}' is incompatible with a 2D {s.FamilyKind} family.");
            }
            if (s.Mode != SpecModes.Parametric && s.Mode != SpecModes.Complex) r.Errors.Add("'mode' must be 'parametric' or 'complex'.");
            if (s.Solids.Count == 0 && !Nested.HasPhysicalSolid(s) && !TwoD.Is2D(s) && !LineArrays.IsArrayFamily(s) && !s.EditExisting)
                r.Errors.Add("At least one solid is required (in the host or a nested family).");
            if (s.Solids.Count > MaxSolids) r.Errors.Add($"Too many solids ({s.Solids.Count}); the limit is {MaxSolids}. Merge small details.");
            if (s.Solids.All(x => x.IsVoid) && s.Solids.Count > 0 && !s.EditExisting) r.Errors.Add("All solids are voids; add at least one solid.");

            Dupes(s.Parameters.Select(p => p.Name), "parameter", r);
            Dupes(s.Materials.Select(p => p.Name), "material", r);
            Dupes(s.Planes.Select(p => p.Name), "plane", r);
            Dupes(s.Solids.Select(p => p.Id), "solid id", r);
            Dupes(s.Types.Select(p => p.Name), "type", r);

            foreach (var p in s.Parameters)
            {
                if (string.IsNullOrWhiteSpace(p.Name)) { r.Errors.Add("A parameter has no name."); continue; }
                if (!ParamKinds.All.Contains(p.Kind)) r.Errors.Add($"Parameter '{p.Name}': kind '{p.Kind}' must be one of {string.Join(", ", ParamKinds.All)}.");
                if (SpecResolver.IsNumericKind(p.Kind) && string.IsNullOrWhiteSpace(p.Formula) && !SpecResolver.TryNumber(p.Value, out _))
                    r.Errors.Add($"Parameter '{p.Name}' needs a numeric 'value' (mm for lengths).");
                if (p.Kind == ParamKinds.Length && SpecResolver.TryNumber(p.Value, out double lv) && lv <= 0 && string.IsNullOrWhiteSpace(p.Formula))
                    r.Warnings.Add($"Length parameter '{p.Name}' is {lv} mm.");
                if (p.Kind == ParamKinds.Material && p.Value != null && p.Value.Type == JTokenType.String
                    && !s.Materials.Any(m => Eq(m.Name, p.Value.Value<string>())))
                    r.Errors.Add($"Material parameter '{p.Name}' refers to undeclared material '{p.Value}'.");
                if (!string.IsNullOrWhiteSpace(p.Formula) && !SpecResolver.IsFormulaKind(p.Kind))
                    r.Errors.Add($"Parameter '{p.Name}' has kind '{p.Kind}', which cannot be evaluated as a numeric or yes/no formula.");
            }

            foreach (var m in s.Materials)
            {
                if (!Hex.IsMatch(m.Color ?? "")) r.Errors.Add($"Material '{m.Name}': color must be #RRGGBB.");
                if (m.Transparency < 0 || m.Transparency > 100) r.Errors.Add($"Material '{m.Name}': transparency must be 0-100.");
                if (!string.IsNullOrWhiteSpace(m.Param))
                {
                    var p = s.Parameters.FirstOrDefault(q => Eq(q.Name, m.Param));
                    if (p != null && p.Kind != ParamKinds.Material) r.Errors.Add($"Material '{m.Name}' uses parameter '{m.Param}', which is not a material parameter.");
                }
            }
            var matParams = s.Materials.Where(m => !string.IsNullOrWhiteSpace(m.Param)).GroupBy(m => m.Param, StringComparer.OrdinalIgnoreCase);
            foreach (var g in matParams.Where(g => g.Count() > 1))
                r.Errors.Add($"Material parameter '{g.Key}' is used by several materials ({string.Join(", ", g.Select(m => m.Name))}); give each its own parameter.");

            foreach (var p in s.Planes)
            {
                if (p.Axis != "x" && p.Axis != "y" && p.Axis != "z") r.Errors.Add($"Plane '{p.Name}': axis must be x, y or z.");
                if (BuiltInPlanes.TryGet(p.Name, out _)) r.Errors.Add($"Plane '{p.Name}' already exists in the template; do not redeclare it.");
            }

            foreach (var d in s.Dimensions)
            {
                string a1 = PlaneAxisOf(s, d.From), a2 = PlaneAxisOf(s, d.To);
                if (a1 == null) r.Errors.Add($"Dimension '{d.Param}': unknown plane '{d.From}'.");
                if (a2 == null) r.Errors.Add($"Dimension '{d.Param}': unknown plane '{d.To}'.");
                if (a1 != null && a2 != null && a1 != a2) r.Errors.Add($"Dimension '{d.Param}' joins planes on different axes ({d.From}: {a1}, {d.To}: {a2}).");
                var p = s.Parameters.FirstOrDefault(q => Eq(q.Name, d.Param));
                if (p == null) r.Errors.Add($"Dimension refers to unknown parameter '{d.Param}'.");
                else if (p.Kind != ParamKinds.Length) r.Errors.Add($"Dimension parameter '{d.Param}' must be a length.");
            }
            foreach (var eq in s.Equalities)
            {
                if (eq == null || eq.Count != 3) { r.Errors.Add("Each equality needs exactly 3 plane names [side, middle, side]."); continue; }
                var axes = eq.Select(n => PlaneAxisOf(s, n)).ToList();
                if (axes.Any(a => a == null)) r.Errors.Add($"Equality [{string.Join(", ", eq)}] uses an unknown plane.");
                else if (axes.Distinct().Count() > 1) r.Errors.Add($"Equality [{string.Join(", ", eq)}] mixes axes.");
            }

            foreach (var so in s.Solids)
            {
                if (!SolidKinds.All.Contains(so.Kind)) { r.Errors.Add($"Solid '{so.Id}': kind '{so.Kind}' must be one of {string.Join(", ", SolidKinds.All)}."); continue; }
                if (!string.IsNullOrWhiteSpace(so.Material) && !s.Materials.Any(m => Eq(m.Name, so.Material)))
                    r.Errors.Add($"Solid '{so.Id}' uses undeclared material '{so.Material}'.");
                if ((so.Kind == SolidKinds.Cylinder || so.Kind == SolidKinds.Polygon || so.Kind == SolidKinds.Revolve) && so.Axis != null && so.Axis != "x" && so.Axis != "y" && so.Axis != "z")
                    r.Errors.Add($"Solid '{so.Id}': cylinder axis must be x, y or z.");
                if (so.Kind == SolidKinds.Extrude && so.Plane != null && so.Plane != "xy" && so.Plane != "xz" && so.Plane != "yz")
                    r.Errors.Add($"Solid '{so.Id}': extrude plane must be xy, xz or yz.");
                if (so.Kind == SolidKinds.Extrude && so.Thickness != null)
                {
                    if (so.Profile == null || so.Profile.Count < 2) r.Errors.Add($"Solid '{so.Id}': a sheet ('thickness') needs a centreline of at least 2 points in 'profile'.");
                }
                else if ((so.Kind == SolidKinds.Extrude || (so.Kind == SolidKinds.Revolve && !(so.Radius != null && so.Bend != null))) && (so.Profile == null || so.Profile.Count < 3))
                    r.Errors.Add($"Solid '{so.Id}': profile needs at least 3 points.");
                if (so.Kind == SolidKinds.Sweep)
                {
                    if (so.Path == null || so.Path.Count < 2) r.Errors.Add($"Solid '{so.Id}': a sweep needs a path of at least 2 [x, y, z] points.");
                    if (so.Radius == null && (so.Size == null || so.Size.Count < 2) && (so.Profile == null || so.Profile.Count < 3))
                        r.Errors.Add($"Solid '{so.Id}': a sweep needs a 'radius' (round), 'size' [w, h] (rectangular) or a 'profile' (custom section).");
                }
                if (so.Kind == SolidKinds.SweptBlend)
                {
                    if (so.Path == null || so.Path.Count < 2 || so.Path.Count > 3) r.Errors.Add($"Solid '{so.Id}': a swept blend path has 2 points (straight) or 3 points (arc).");
                    if (so.Start == null || so.End == null) r.Errors.Add($"Solid '{so.Id}': a swept blend needs 'start' and 'end' sections.");
                }
                if (so.Kind == SolidKinds.Polygon && so.AcrossFlats == null && so.Radius == null)
                    r.Errors.Add($"Solid '{so.Id}': a polygon needs 'acrossFlats' (flat-to-flat) or 'radius' (centre to corner).");
                if (so.Kind == SolidKinds.Loft && (so.Sections == null || so.Sections.Count < 2) && (so.Bottom == null || so.Top == null))
                    r.Errors.Add($"Solid '{so.Id}': a loft needs 'bottom' and 'top', or 2+ 'sections'.");
                if (so.Repeat != null)
                {
                    if (so.Repeat.Count == null) r.Errors.Add($"Solid '{so.Id}': 'repeat' needs a 'count'.");
                    if (so.Repeat.IsCircular)
                    {
                        string rax = so.Repeat.Axis.Trim().ToLowerInvariant();
                        if (rax != "x" && rax != "y" && rax != "z") r.Errors.Add($"Solid '{so.Id}': circular 'repeat.axis' must be x, y or z.");
                        if (so.Repeat.Center != null && so.Repeat.Center.Count != 3) r.Errors.Add($"Solid '{so.Id}': circular 'repeat.center' needs 3 coordinates [x, y, z].");
                    }
                    else if (so.Repeat.Step == null || so.Repeat.Step.Count < 3)
                        r.Errors.Add($"Solid '{so.Id}': linear 'repeat' needs 'step': [dx, dy, dz].");
                }
                if (so.Repeat != null && UsesPlanes(so, s))
                    r.Errors.Add($"Solid '{so.Id}': 'repeat' cannot be combined with reference-plane bounds; use numbers or expressions.");
            }

            foreach (var t in s.Types)
                foreach (var key in t.Values.Keys)
                    if (!s.Parameters.Any(p => Eq(p.Name, key))) r.Errors.Add($"Type '{t.Name}' sets unknown parameter '{key}'.");
                    else if (s.Parameters.First(p => Eq(p.Name, key)).Formula != null) r.Errors.Add($"Type '{t.Name}' sets '{key}', which is driven by a formula.");

            if (!r.Ok) return r;

            // Geometry: resolve every solid for every type.
            foreach (var t in s.Types)
            {
                var res = new SpecResolver(s, t);
                foreach (var group in res.FormulaIssues.GroupBy(x => x.Value.Root, StringComparer.OrdinalIgnoreCase))
                {
                    var dependents = group.Select(x => x.Key).Where(name => !Eq(name, group.Key)).ToList();
                    string affected = dependents.Count == 0 ? "" : $" Dependent parameters: {string.Join(", ", dependents)}.";
                    r.Errors.Add($"Type '{t.Name}': formula of '{group.Key}' could not be evaluated: {group.First().Value.Message}.{affected}");
                }
                if (res.FormulaIssues.Count > 0) continue;
                foreach (var p in s.Planes)
                {
                    try { res.PlaneOffset(p.Name); }
                    catch (FormatException e) { r.Errors.Add($"Plane '{p.Name}': {e.Message}"); }
                }
                foreach (var so in s.Solids)
                {
                    try
                    {
                        var all = res.ResolveAll(so);
                        var rs = all[0];
                        if (so.Repeat != null && s.Mode == SpecModes.Parametric && all.Count < 2 && so.Repeat.Count?.Type == JTokenType.String &&
                            (!so.Repeat.IsCircular || so.IsVoid))
                            r.Errors.Add($"Type '{t.Name}': repeat of '{so.Id}' gives {all.Count} copy; a parametric array needs at least 2 for every type (adjust the count formula).");
                        var size = rs.Size;
                        // Revit cannot model anything under about 0.8 mm.
                        for (int i = 0; i < 3; i++)
                            if (size[i] < MinSize) r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' is {size[i]:0.##} mm along {"xyz"[i]}; Revit needs at least {MinSize} mm (or it is inverted — check min < max).");
                        CheckKind(so, rs, t.Name, r);
                        if (so.Kind == SolidKinds.Box)
                        {
                            for (int i = 0; i < 3; i++)
                                if (rs.Min[i] > rs.Max[i]) r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' {"xyz"[i]} range is reversed; list [min, max].");
                        }
                        if (so.Kind == SolidKinds.Cylinder && rs.Radius <= 0) r.Errors.Add($"Solid '{so.Id}': radius must be > 0.");
                        if (so.Kind == SolidKinds.Box && rs.Fillet > 0 && rs.Fillet * 2 > Math.Min(size[0], size[1]) - 0.5)
                            r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' fillet {rs.Fillet:0.#} mm is too big for a {size[0]:0.#} x {size[1]:0.#} mm box.");
                        if (so.Kind == SolidKinds.Box && rs.Fillet > 0 && rs.Fillet * Math.Sqrt(2) < Curves.MinCurveMm - 1e-6)
                            r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' fillet {rs.Fillet:0.##} mm creates an arc shorter than {Curves.MinCurveMm:0.#} mm; use at least 1 mm or 0.");
                        if (so.Kind == SolidKinds.Box && rs.Fillet < 0) r.Errors.Add($"Solid '{so.Id}': fillet must be >= 0.");
                        if (so.Kind == SolidKinds.Polygon)
                        {
                            double sideLen = 2 * rs.Radius * Math.Sin(Math.PI / Math.Max(3, rs.Sides));
                            if (sideLen < Curves.MinCurveMm - 1e-6)
                                r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' polygon side is {sideLen:0.##} mm (Revit needs at least {Curves.MinCurveMm:0.#} mm; reduce 'sides' or increase size).");
                        }
                        if (so.Kind == SolidKinds.Extrude)
                        {
                            string why = Curves.CheckProfile(rs.Points);
                            if (why != null) r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' profile: {why}.");
                        }
                        if (so.Kind == SolidKinds.Sweep)
                        {
                            if (rs.Points == null && (rs.ProfileSize != null ? (rs.ProfileSize[0] <= 0 || rs.ProfileSize[1] <= 0) : rs.Radius <= 0))
                                r.Errors.Add($"Solid '{so.Id}': the sweep profile must have a positive size.");
                            double half = rs.Points != null ? rs.Points.Max(p => Math.Max(Math.Abs(p[0]), Math.Abs(p[1])))
                                : rs.ProfileSize != null ? Math.Max(rs.ProfileSize[0], rs.ProfileSize[1]) / 2 : rs.Radius;
                            if (rs.Path.Count > 2 && rs.Bend < half)
                                r.Errors.Add($"Solid '{so.Id}': bend radius {rs.Bend:0.#} mm is smaller than half the profile ({half:0.#} mm); the sweep would fold into itself.");
                            string why = Curves.CheckPath(rs.Path, rs.Bend);
                            if (why != null) r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' path: {why}. Lower 'bend' or lengthen the segments.");
                        }
                        if (so.Kind == SolidKinds.Revolve && rs.Points.Any(p => p[0] < 0)) r.Errors.Add($"Solid '{so.Id}': revolve radii must be >= 0.");
                        if (so.Kind == SolidKinds.Revolve && !(so.Radius != null && so.Bend != null))
                        {
                            string rWhy = Curves.CheckSimpleLoop(rs.Points, closed: true);
                            if (rWhy != null) r.Errors.Add($"Type '{t.Name}': solid '{so.Id}' revolve profile: {rWhy}.");
                        }
                        if (so.Kind == SolidKinds.Extrude || so.Kind == SolidKinds.Revolve)
                        {
                            if (Math.Abs(PolygonArea(rs.Points)) < 1) r.Errors.Add($"Solid '{so.Id}': profile has no area.");
                            if (SelfIntersects(rs.Points)) r.Errors.Add($"Solid '{so.Id}': profile crosses itself.");
                        }
                    }
                    catch (FormatException e) { r.Errors.Add($"Type '{t.Name}', solid '{so.Id}': {e.Message}"); }
                }
                if (!r.Ok) break;

                // Labelled dimensions must agree with plane offsets, or Revit will flex differently from the preview.
                if (s.Mode == SpecModes.Parametric)
                {
                    foreach (var d in s.Dimensions)
                    {
                        double gap = Math.Abs(res.PlaneOffset(d.To) - res.PlaneOffset(d.From));
                        double want = res.Lookup(d.Param) ?? double.NaN;
                        if (Math.Abs(gap - want) > Tol)
                            r.Errors.Add($"Type '{t.Name}': planes '{d.From}'→'{d.To}' are {gap:0.#} mm apart but '{d.Param}' = {want:0.#} mm. Make the plane offsets follow the parameter.");
                    }
                    foreach (var eq in s.Equalities)
                    {
                        double a = res.PlaneOffset(eq[0]), m = res.PlaneOffset(eq[1]), b = res.PlaneOffset(eq[2]);
                        if (Math.Abs((m - a) - (b - m)) > Tol)
                            r.Errors.Add($"Type '{t.Name}': equality [{string.Join(", ", eq)}] is not centred ({m - a:0.#} vs {b - m:0.#} mm).");
                    }
                    // Over-constraint: the same pair dimensioned twice.
                    var pairs = s.Dimensions.GroupBy(d => string.Join("|", new[] { d.From, d.To }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)));
                    foreach (var g in pairs.Where(g => g.Count() > 1))
                        r.Errors.Add($"Planes {g.Key.Replace("|", " and ")} are dimensioned more than once; keep one dimension.");
                }
            }

            Nested.Validate(s, r);
            Visibility.Validate(s, r);
            Angles.Validate(s, r);
            Connectors.Validate(s, r);
            Lookups.Validate(s, r);
            Fittings.Validate(s, r);
            TwoD.Validate(s, r);
            PlanSymbols.Validate(s, r);

            if (s.Mode == SpecModes.Parametric)
            {
                var drivenPlanes = new HashSet<string>(s.Dimensions.SelectMany(d => new[] { d.From, d.To }).Concat(s.Equalities.SelectMany(e => e)), StringComparer.OrdinalIgnoreCase);
                foreach (var p in s.Planes.Where(p => !drivenPlanes.Contains(p.Name)))
                    r.Warnings.Add($"Plane '{p.Name}' has no dimension or equality, so it will not flex.");
                if (s.Solids.Count > 0 && s.Solids.All(so => !UsesPlanes(so, s)))
                    r.Warnings.Add("No solid is bound to a reference plane; the family will not flex.");
            }
            return r;
        }

        /// <summary>Smallest size Revit will model reliably (its own limit is about 0.8 mm).</summary>
        public const double MinSize = 1.0;

        private static void CheckKind(SolidSpec so, ResolvedSolid rs, string type, ValidationResult r)
        {
            switch (so.Kind)
            {
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                    if (rs.InnerRadius < 0) r.Errors.Add($"Solid '{so.Id}': innerRadius must be >= 0.");
                    double inner = so.Kind == SolidKinds.Polygon ? rs.Radius * Math.Cos(Math.PI / Math.Max(3, rs.Sides)) : rs.Radius;
                    if (rs.InnerRadius > 0 && rs.InnerRadius > inner - MinSize)
                        r.Errors.Add($"Type '{type}': solid '{so.Id}' wall is too thin: innerRadius {rs.InnerRadius:0.#} mm leaves under {MinSize} mm of material.");
                    break;
                case SolidKinds.Extrude:
                    if (rs.Holes == null) break;
                    for (int h = 0; h < rs.Holes.Count; h++)
                    {
                        var hole = rs.Holes[h];
                        if (hole.Count < 3) { r.Errors.Add($"Solid '{so.Id}': hole {h + 1} needs at least 3 points."); continue; }
                        if (hole.Any(p => !PointInPolygon(p, rs.Points))) r.Errors.Add($"Solid '{so.Id}': hole {h + 1} is not fully inside the profile.");
                        if (SelfIntersects(hole)) r.Errors.Add($"Solid '{so.Id}': hole {h + 1} crosses itself.");
                        string why = Curves.CheckProfile(hole);
                        if (why != null) r.Errors.Add($"Type '{type}': solid '{so.Id}' hole {h + 1}: {why}.");
                    }
                    break;
                case SolidKinds.Revolve:
                {
                    double span = rs.AngleEnd - rs.AngleStart;
                    if (span <= 0 || span > 360) r.Errors.Add($"Solid '{so.Id}': revolve angle must run from start to a larger end, at most 360 degrees.");
                    if (so.Axis != null && so.Axis != "x" && so.Axis != "y" && so.Axis != "z") r.Errors.Add($"Solid '{so.Id}': revolve axis must be x, y or z.");
                    if (rs.TubeRadius > 0)
                    {
                        if (rs.TubeBend <= rs.TubeRadius) r.Errors.Add($"Solid '{so.Id}': the tube's 'bend' ({rs.TubeBend:0.#} mm) must be larger than its 'radius' ({rs.TubeRadius:0.#} mm), or it folds through the axis.");
                        if (rs.TubeInner < 0 || rs.TubeInner >= rs.TubeRadius) r.Errors.Add($"Solid '{so.Id}': the tube's 'innerRadius' must be smaller than its 'radius'.");
                    }
                    break;
                }
                case SolidKinds.Loft:
                    for (int i = 1; i < rs.Sections.Count; i++)
                        if (rs.Sections[i].S[4] <= rs.Sections[i - 1].S[4] + MinSize * 0.5)
                            r.Errors.Add($"Solid '{so.Id}': loft sections must rise in z (section {i + 1} is not above section {i}).");
                    foreach (var sec in rs.Sections) CheckSection(so, sec, r);
                    break;
                case SolidKinds.SweptBlend:
                    foreach (var sec in rs.Sections) CheckSection(so, sec, r);
                    for (int i = 0; i < rs.Path.Count - 1; i++)
                    {
                        double segLen = Math.Sqrt(Enumerable.Range(0, 3).Sum(k => Math.Pow(rs.Path[i + 1][k] - rs.Path[i][k], 2)));
                        if (segLen < Curves.MinCurveMm - 1e-6)
                            r.Errors.Add($"Solid '{so.Id}': path segment {i + 1} is {segLen:0.##} mm (Revit needs at least {Curves.MinCurveMm:0.#} mm).");
                    }
                    if (rs.Path.Count == 3)
                    {
                        var a = rs.Path[0]; var b = rs.Path[1]; var c = rs.Path[2];
                        double span = Math.Sqrt(Enumerable.Range(0, 3).Sum(k => Math.Pow(c[k] - a[k], 2)));
                        if (span < Curves.MinCurveMm - 1e-6)
                            r.Errors.Add($"Solid '{so.Id}': arc path endpoints are {span:0.##} mm apart (Revit needs at least {Curves.MinCurveMm:0.#} mm).");
                        double cx = (b[1] - a[1]) * (c[2] - a[2]) - (b[2] - a[2]) * (c[1] - a[1]);
                        double cy = (b[2] - a[2]) * (c[0] - a[0]) - (b[0] - a[0]) * (c[2] - a[2]);
                        double cz = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
                        if (Math.Sqrt(cx * cx + cy * cy + cz * cz) < 1) r.Errors.Add($"Solid '{so.Id}': the 3 path points are in a line; use 2 points for a straight swept blend.");
                    }
                    break;
                case SolidKinds.Sweep:
                    if (rs.Points != null)
                    {
                        if (SelfIntersects(rs.Points)) r.Errors.Add($"Solid '{so.Id}': the sweep profile crosses itself.");
                        string why = Curves.CheckProfile(rs.Points);
                        if (why != null) r.Errors.Add($"Solid '{so.Id}' sweep profile: {why}.");
                    }
                    if (rs.InnerRadius > 0 && rs.InnerRadius > rs.Radius - MinSize) r.Errors.Add($"Solid '{so.Id}': the pipe wall is under {MinSize} mm.");
                    break;
            }
        }

        private static void CheckSection(SolidSpec so, ResolvedSection sec, ValidationResult r)
        {
            if (sec.Poly != null)
            {
                if (SelfIntersects(sec.Poly)) r.Errors.Add($"Solid '{so.Id}': a section profile crosses itself.");
                string why = Curves.CheckProfile(sec.Poly);
                if (why != null) r.Errors.Add($"Solid '{so.Id}' section: {why}.");
            }
            else if (sec.S[2] < MinSize || sec.S[3] < MinSize) r.Errors.Add($"Solid '{so.Id}': every section must be at least {MinSize} mm across.");
        }

        public static bool PointInPolygon(double[] p, List<double[]> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if (((poly[i][1] > p[1]) != (poly[j][1] > p[1])) &&
                    (p[0] < (poly[j][0] - poly[i][0]) * (p[1] - poly[i][1]) / (poly[j][1] - poly[i][1] + 1e-12) + poly[i][0]))
                    inside = !inside;
            }
            return inside;
        }

        public static bool UsesPlanes(SolidSpec so, FamilySpec s)
        {
            var bounds = new List<JToken>();
            if (so.X != null) bounds.AddRange(so.X);
            if (so.Y != null) bounds.AddRange(so.Y);
            if (so.Z != null) bounds.AddRange(so.Z);
            if (so.Range != null) bounds.AddRange(so.Range);
            return bounds.Any(b => b != null && b.Type == JTokenType.String && PlaneAxisOf(s, b.Value<string>()) != null);
        }

        public static string PlaneAxisOf(FamilySpec s, string name)
        {
            if (name == null) return null;
            if (BuiltInPlanes.TryGet(name, out string a)) return a;
            return s.Planes.FirstOrDefault(p => Eq(p.Name, name))?.Axis;
        }

        private static void Dupes(IEnumerable<string> names, string what, ValidationResult r)
        {
            foreach (var g in names.Where(n => !string.IsNullOrWhiteSpace(n)).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                r.Errors.Add($"Duplicate {what} name '{g.Key}'.");
        }

        private static bool Eq(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        public static double PolygonArea(List<double[]> pts)
        {
            double a = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i]; var q = pts[(i + 1) % pts.Count];
                a += p[0] * q[1] - q[0] * p[1];
            }
            return a / 2;
        }

        public static bool SelfIntersects(List<double[]> pts)
        {
            int n = pts.Count;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    if (Math.Abs(i - j) <= 1 || (i == 0 && j == n - 1)) continue;
                    if (SegmentsCross(pts[i], pts[(i + 1) % n], pts[j], pts[(j + 1) % n])) return true;
                }
            return false;
        }

        private static bool SegmentsCross(double[] a, double[] b, double[] c, double[] d)
        {
            double d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
            return ((d1 > 1e-9 && d2 < -1e-9) || (d1 < -1e-9 && d2 > 1e-9)) && ((d3 > 1e-9 && d4 < -1e-9) || (d3 < -1e-9 && d4 > 1e-9));
        }

        private static double Cross(double[] o, double[] a, double[] b) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
    }
}

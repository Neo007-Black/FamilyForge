using System;
using System.Collections.Generic;
using System.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// The nested detail item or generic annotation that carries a 3D family's plan symbol (familyKind "detail" or
    /// "annotation", drawn with symbols only). FamilyForge makes no standalone 2D families: the generator refuses familyKind.
    /// </summary>
    public static class TwoD
    {
        public const string Model = "model", Detail = "detail", Annotation = "annotation";

        public static bool Is2D(FamilySpec s) => s.FamilyKind == Detail || s.FamilyKind == Annotation;

        public static void Normalize(FamilySpec s)
        {
            string k = (s.FamilyKind ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "");
            if (k == "detailitem" || k == "detailcomponent") k = Detail;
            if (k == "genericannotation" || k == "symbol" || k == "annotationsymbol" || k == "tag") k = Annotation;
            if (k == "3d" || k == "" ) k = null;
            s.FamilyKind = k == Model ? null : k;
            if (s.FamilyKind == Detail) s.Category = "Detail Items";
            if (s.FamilyKind == Annotation) s.Category = "Generic Annotations";
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            if (s.FamilyKind == null) return;
            if (!Is2D(s)) { r.Errors.Add("Leave out 'familyKind': FamilyForge makes 3D families (a 2D symbol goes in 'symbols' with 'planSymbol')."); return; }
            string what = s.FamilyKind == Detail ? "A detail item" : "An annotation symbol";
            if (s.Solids.Count > 0) r.Errors.Add($"{what} is 2D: remove 'solids' and draw it with 'symbols' (lines, arcs, filled regions, text).");
            if (s.Symbols == null || s.Symbols.Count == 0) r.Errors.Add($"{what} needs 'symbols' to draw.");
            if (s.Nested != null && s.Nested.Count > 0) r.Errors.Add($"{what} can't hold nested families here.");
            if (s.Connectors != null && s.Connectors.Count > 0) r.Errors.Add($"{what} can't have MEP connectors.");
            if (s.Planes.Any(p => p.Axis == "z")) r.Errors.Add($"{what} is flat: use only x and y reference planes.");
            if (s.FamilyKind == Annotation && (s.Planes.Count > 0 || s.Dimensions.Count > 0))
                r.Errors.Add("An annotation symbol can't get reference planes or dimensions from FamilyForge (a Revit API limit); draw it at a fixed size.");
        }
    }

    /// <summary>A 3D family's 2D plan symbol settings ("planSymbol"): checked and tidied.</summary>
    public static class PlanSymbols
    {
        public const string Only = "only", With3D = "with3d", Lines = "lines", Detail = "detail", Annotation = "annotation";
        /// <summary>A generic annotation is drawn in printed mm; the preview shows it at this view scale (1:50).</summary>
        public const double AnnotationPreviewScale = 50;

        public static bool SymbolOnly(FamilySpec s) => s.PlanSymbol != null && s.PlanSymbol.Show == Only;
        public static bool AsDetail(FamilySpec s) => s.PlanSymbol != null && s.PlanSymbol.As == Detail;
        public static bool AsAnnotation(FamilySpec s) => s.PlanSymbol != null && s.PlanSymbol.As == Annotation;
        /// <summary>A nested 2D family (detail item or generic annotation) rather than symbolic lines.</summary>
        public static bool AsComponent(FamilySpec s) => AsDetail(s) || AsAnnotation(s);

        public static void Normalize(FamilySpec s)
        {
            if (s.PlanSymbol == null) return;
            string show = (s.PlanSymbol.Show ?? Only).Trim().ToLowerInvariant().Replace(" ", "").Replace("+", "with").Replace("_", "");
            s.PlanSymbol.Show = show == "with3d" || show == "symbolwith3d" || show == "both" ? With3D : Only;
            string kind = (s.PlanSymbol.As ?? Lines).Trim().ToLowerInvariant();
            s.PlanSymbol.As = kind.StartsWith("detail") || kind == "nested" || kind == "component" ? Detail
                : kind.Contains("annotation") || kind == "symbol" ? Annotation : Lines;
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            if (s.PlanSymbol == null) return;
            if (TwoD.Is2D(s)) { r.Errors.Add("'planSymbol' belongs on a 3D family."); return; }
            if (s.Symbols == null || s.Symbols.Count == 0)
                r.Errors.Add("'planSymbol' needs 'symbols' to draw: lines, arcs, circles, filled regions and text on the XY plane, at the family's plan size.");
            if (AsComponent(s) && s.Symbols != null && s.Symbols.Any(y => !string.IsNullOrWhiteSpace(y.Visible)))
                r.Warnings.Add($"A plan symbol made as a {(AsDetail(s) ? "detail item" : "generic annotation")} can't follow 'visible' switches; those symbol parts always show.");
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;

namespace FamilyForge.Revit.RevitOps
{
    internal static class U
    {
        public static double Mm(double mm) =>
#if REVIT_LEGACY_UNITS
            UnitUtils.ConvertToInternalUnits(mm, DisplayUnitType.DUT_MILLIMETERS);
#else
            UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
#endif
        public static double ToMm(double ft) =>
#if REVIT_LEGACY_UNITS
            UnitUtils.ConvertFromInternalUnits(ft, DisplayUnitType.DUT_MILLIMETERS);
#else
            UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters);
#endif
        public static double Deg(double deg) =>
#if REVIT_LEGACY_UNITS
            UnitUtils.ConvertToInternalUnits(deg, DisplayUnitType.DUT_DECIMAL_DEGREES);
#else
            UnitUtils.ConvertToInternalUnits(deg, UnitTypeId.Degrees);
#endif
        public static XYZ P(double xMm, double yMm, double zMm) => new XYZ(Mm(xMm), Mm(yMm), Mm(zMm));
        public static XYZ Axis(int i) => i == 0 ? XYZ.BasisX : i == 1 ? XYZ.BasisY : XYZ.BasisZ;

        public static Color ParseColor(string hex)
        {
            try
            {
                string h = (hex ?? "#9E9E9E").TrimStart('#');
                return new Color(Convert.ToByte(h.Substring(0, 2), 16), Convert.ToByte(h.Substring(2, 2), 16), Convert.ToByte(h.Substring(4, 2), 16));
            }
            catch { return new Color(158, 158, 158); }
        }

        public static string ToHexColor(Color c) =>
            c != null && c.IsValid ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}" : "#9E9E9E";

#if REVIT_LEGACY_ID
        public static long IdValue(ElementId id) => id == null ? -1L : id.IntegerValue;
        public static ElementId MakeId(long id) => new ElementId((int)id);
#else
        public static long IdValue(ElementId id) => id == null ? -1L : id.Value;
        public static ElementId MakeId(long id) => new ElementId(id);
#endif

        public static FamilyParameter AddParam(FamilyManager fm, string name, string kind, bool instance, bool constraintsGroup = false)
        {
#if REVIT_LEGACY_PARAMS
            ParameterType pt;
            BuiltInParameterGroup grp;
            switch (kind)
            {
                case "angle": pt = ParameterType.Angle; grp = BuiltInParameterGroup.PG_GEOMETRY; break;
                case "number": pt = ParameterType.Number; grp = BuiltInParameterGroup.PG_DATA; break;
                case "integer": pt = ParameterType.Integer; grp = BuiltInParameterGroup.PG_DATA; break;
                case "yesno": pt = ParameterType.YesNo; grp = BuiltInParameterGroup.PG_VISIBILITY; break;
                case "text": pt = ParameterType.Text; grp = BuiltInParameterGroup.PG_TEXT; break;
                case "material": pt = ParameterType.Material; grp = BuiltInParameterGroup.PG_MATERIALS; break;
                default: pt = ParameterType.Length; grp = BuiltInParameterGroup.PG_GEOMETRY; break;
            }
            if (constraintsGroup) grp = BuiltInParameterGroup.PG_CONSTRAINTS;
            return fm.AddParameter(name, grp, pt, instance);
#else
            ForgeTypeId spec, group;
            switch (kind)
            {
                case "angle": spec = SpecTypeId.Angle; group = GroupTypeId.Geometry; break;
                case "number": spec = SpecTypeId.Number; group = GroupTypeId.Data; break;
                case "integer": spec = SpecTypeId.Int.Integer; group = GroupTypeId.Data; break;
                case "yesno": spec = SpecTypeId.Boolean.YesNo; group = GroupTypeId.Visibility; break;
                case "text": spec = SpecTypeId.String.Text; group = GroupTypeId.Text; break;
                case "material": spec = SpecTypeId.Reference.Material; group = GroupTypeId.Materials; break;
                default: spec = SpecTypeId.Length; group = GroupTypeId.Geometry; break;
            }
            if (constraintsGroup) group = GroupTypeId.Constraints;
            return fm.AddParameter(name, group, spec, instance);
#endif
        }

        public static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim().TrimEnd('.');
        }
    }

    /// <summary>Category name → built-in category and the template that best fits it.</summary>
    internal static class Categories
    {
        private static readonly Dictionary<string, (BuiltInCategory cat, string metric, string imperial)> Map =
            new Dictionary<string, (BuiltInCategory, string, string)>(StringComparer.OrdinalIgnoreCase)
            {
                ["Generic Models"] = (BuiltInCategory.OST_GenericModel, "Metric Generic Model.rft", "Generic Model.rft"),
                ["Furniture"] = (BuiltInCategory.OST_Furniture, "Metric Furniture.rft", "Furniture.rft"),
                ["Casework"] = (BuiltInCategory.OST_Casework, "Metric Casework.rft", "Casework.rft"),
                ["Furniture Systems"] = (BuiltInCategory.OST_FurnitureSystems, "Metric Furniture System.rft", "Furniture System.rft"),
                ["Specialty Equipment"] = (BuiltInCategory.OST_SpecialityEquipment, "Metric Specialty Equipment.rft", "Specialty Equipment.rft"),
                ["Electrical Equipment"] = (BuiltInCategory.OST_ElectricalEquipment, "Metric Electrical Equipment.rft", "Electrical Equipment.rft"),
                ["Electrical Fixtures"] = (BuiltInCategory.OST_ElectricalFixtures, null, null),
                ["Mechanical Equipment"] = (BuiltInCategory.OST_MechanicalEquipment, "Metric Mechanical Equipment.rft", "Mechanical Equipment.rft"),
                ["Plumbing Fixtures"] = (BuiltInCategory.OST_PlumbingFixtures, "Metric Plumbing Fixture.rft", "Plumbing Fixture.rft"),
                // Lighting templates add a light source; build from Generic Model and switch category instead.
                ["Lighting Fixtures"] = (BuiltInCategory.OST_LightingFixtures, null, null),
                ["Planting"] = (BuiltInCategory.OST_Planting, "Metric Planting.rft", "Planting.rft"),
                ["Entourage"] = (BuiltInCategory.OST_Entourage, "Metric Entourage.rft", "Entourage.rft"),
                ["Site"] = (BuiltInCategory.OST_Site, null, null),
                ["Parking"] = (BuiltInCategory.OST_Parking, null, null),
                // MEP: build from the Air Terminal template or Generic Model and switch category.
                ["Air Terminals"] = (BuiltInCategory.OST_DuctTerminal, "Metric Air Terminal.rft", "Air Terminal.rft"),
                ["Duct Fittings"] = (BuiltInCategory.OST_DuctFitting, null, null),
                ["Duct Accessories"] = (BuiltInCategory.OST_DuctAccessory, null, null),
                ["Pipe Fittings"] = (BuiltInCategory.OST_PipeFitting, null, null),
                ["Pipe Accessories"] = (BuiltInCategory.OST_PipeAccessory, null, null),
                ["Cable Tray Fittings"] = (BuiltInCategory.OST_CableTrayFitting, null, null),
                ["Conduit Fittings"] = (BuiltInCategory.OST_ConduitFitting, null, null),
                // Line-based components (repeated parts built as nested families): Generic Model line based only.
                ["Generic Models (line based)"] = (BuiltInCategory.OST_GenericModel, "Metric Generic Model line based.rft", "Generic Model line based.rft"),
                // 2D families (familyKind detail / annotation): their own templates, no Generic Model fallback.
                ["Detail Items"] = (BuiltInCategory.OST_DetailComponents, "Metric Detail Item.rft", "Detail Item.rft"),
                ["Generic Annotations"] = (BuiltInCategory.OST_GenericAnnotation, "Metric Generic Annotation.rft", "Generic Annotation.rft"),
            };

        public static BuiltInCategory Get(string name) =>
            Map.TryGetValue(name ?? "", out var v) ? v.cat : BuiltInCategory.OST_GenericModel;

        public static string FindTemplate(Application app, string category, bool imperial, List<string> warnings,
            ICollection<string> exclude = null, string templateKind = null)
        {
            Map.TryGetValue(category ?? "", out var v);
            var names = new List<string>();
            templateKind = FamilyTemplates.Normalize(templateKind);
            if (templateKind != null)
            {
                string categoryName = Path.GetFileNameWithoutExtension(v.imperial);
                switch (v.cat)
                {
                    case BuiltInCategory.OST_MechanicalEquipment: categoryName = "Mechanical Equipment"; break;
                    case BuiltInCategory.OST_ElectricalFixtures: categoryName = "Electrical Fixture"; break;
                    case BuiltInCategory.OST_LightingFixtures: categoryName = "Lighting Fixture"; break;
                }
                string generic = $"Generic Model {templateKind}.rft";
                string categoryTemplate = string.IsNullOrEmpty(categoryName) || categoryName == "Generic Model"
                    || string.Equals(category, LineArrays.Category, StringComparison.OrdinalIgnoreCase)
                    ? null : $"{categoryName} {templateKind}.rft";
                foreach (var prefix in imperial ? new[] { "", "Metric " } : new[] { "Metric ", "" })
                {
                    if (categoryTemplate != null) names.Add(prefix + categoryTemplate);
                    names.Add(prefix + generic);
                }
            }
            else
            {
                string specific = imperial ? v.imperial : v.metric;
                if (!string.IsNullOrEmpty(specific)) names.Add(specific);
                names.Add(imperial ? "Generic Model.rft" : "Metric Generic Model.rft");
                names.Add(imperial ? "Metric Generic Model.rft" : "Generic Model.rft");
            }

            var roots = new List<string>();
            if (!string.IsNullOrEmpty(app.FamilyTemplatePath))
            {
                roots.Add(app.FamilyTemplatePath);
                var parent = Directory.GetParent(app.FamilyTemplatePath.TrimEnd('\\'));
                if (parent != null) roots.Add(parent.FullName); // sibling language folders (English, English_I)
            }
            roots.Add($@"C:\ProgramData\Autodesk\RVT {app.VersionNumber}\Family Templates");

            foreach (var n in names)
                foreach (var root in roots.Where(Directory.Exists))
                {
                    try
                    {
                        var hit = Directory.GetFiles(root, n, SearchOption.AllDirectories).FirstOrDefault(f => exclude == null || !exclude.Contains(f));
                        if (hit != null)
                        {
                            if (n != names[0]) warnings.Add($"Template '{names[0]}' not found; used '{Path.GetFileName(hit)}' and set the category.");
                            return hit;
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                }
            if (templateKind != null)
                throw new InvalidOperationException($"Revit {app.VersionNumber} has no usable {templateKind} family template. Install the Revit family templates or select a compatible template under Build into → Template.");
            throw new InvalidOperationException("No Generic Model family template was found. Install Revit's family templates or set the template path in Revit Options → File Locations.");
        }
    }

    /// <summary>Collects warnings and errors instead of showing Revit dialogs; errors roll the transaction back.</summary>
    internal sealed class QuietFailures : IFailuresPreprocessor
    {
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();

        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            bool resolved = false;
            int errors = 0;
            foreach (var f in fa.GetFailureMessages())
            {
                if (f.GetSeverity() == FailureSeverity.Warning)
                {
                    var warning = f.GetDescriptionText();
                    if (!Warnings.Contains(warning)) Warnings.Add(warning);
                    fa.DeleteWarning(f);
                }
                else if (f.HasResolutionOfType(FailureResolutionType.DetachElements))
                {
                    // "Can't keep elements joined" and similar: unjoin (Revit's own fix) instead of losing the whole build.
                    f.SetCurrentResolutionType(FailureResolutionType.DetachElements);
                    fa.ResolveFailure(f);
                    Warnings.Add("Revit unjoined some parts to keep the family (a void may no longer cut): " + f.GetDescriptionText());
                    resolved = true;
                }
                else
                {
                    var error = f.GetDescriptionText();
                    if (!Errors.Contains(error)) Errors.Add(error);
                    errors++;
                }
            }
            if (errors > 0) return FailureProcessingResult.ProceedWithRollBack;
            return resolved ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;
        }

        public static QuietFailures Attach(Transaction t)
        {
            var q = new QuietFailures();
            var o = t.GetFailureHandlingOptions();
            o.SetFailuresPreprocessor(q);
            o.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(o);
            return q;
        }
    }

    internal sealed class OverwriteLoadOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues) { overwriteParameterValues = true; return true; }
        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
        {
            source = FamilySource.Family; overwriteParameterValues = true; return true;
        }
    }
}

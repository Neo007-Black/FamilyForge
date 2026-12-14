using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;

namespace FamilyForge.Revit.RevitOps
{
    public enum TemplateCategoryPolicy
    {
        Target,
        Preserve
    }

    internal sealed class TemplateMetadata
    {
        public string Category { get; set; }
        public string BuiltInCategory { get; set; }
        public string Placement { get; set; }
        public string NativePlacement { get; set; }
        public string Capability { get; set; }
        public string RevitVersion { get; set; }
    }

    /// <summary>Opens and validates templates on the Revit dispatcher. Cached values hold no Revit objects.</summary>
    internal static class TemplateResolver
    {
        private const int MaxCachedTemplates = 128;
        private static readonly Dictionary<string, (string revision, TemplateMetadata metadata)> Cache =
            new Dictionary<string, (string, TemplateMetadata)>(StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<string> Inventory(string configuredRoot, string version)
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(configuredRoot))
            {
                string root = Path.GetFullPath(configuredRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                roots.Add(root);
                if (Path.GetFileName(root.TrimEnd()).IndexOf("Family Templates", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    string parent = Path.GetDirectoryName(root);
                    if (string.Equals(Path.GetFileName(parent), "Family Templates", StringComparison.OrdinalIgnoreCase)) roots.Add(parent);
                }
            }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk", "RVT " + version, "Family Templates"));
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<string>(roots.Where(Directory.Exists));
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                if (!visited.Add(directory)) continue;
                try
                {
                    foreach (string f in Directory.GetFiles(directory, "*.rft")) files.Add(f);
                    foreach (string child in Directory.GetDirectories(directory))
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return files.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static string CanonicalPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ||
                !string.Equals(Path.GetExtension(path), ".rft", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Select an existing Revit family template (.rft).");
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath)) throw new FileNotFoundException($"Template not found: {fullPath}");
            return fullPath;
        }

        public static string Revision(string path, string version)
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            return $"1:{version}:{file.Length}:{file.LastWriteTimeUtc.Ticks}";
        }

        public static TemplateMetadata Cached(string path, string version)
        {
            string revision = Revision(path, version);
            return revision != null && Cache.TryGetValue(path, out var entry) && revision == entry.revision ? entry.metadata : null;
        }

        private static void Remember(string path, string revision, TemplateMetadata metadata)
        {
            if (Cache.Count >= MaxCachedTemplates && !Cache.ContainsKey(path)) Cache.Remove(Cache.Keys.First());
            Cache[path] = (revision, metadata);
        }

        public static TemplateMetadata Read(Document doc, string version)
        {
            var family = doc.OwnerFamily;
            var category = family.FamilyCategory;
            string categoryName = category?.Name;
            string categoryId = category == null ? null : ((BuiltInCategory)U.IdValue(category.Id)).ToString();
            string nativePlacement = family.FamilyPlacementType.ToString();
            string placement = ReadPlacement(doc, family, categoryId, nativePlacement);
            string capability;
            switch (placement)
            {
                case "non hosted": case "wall based": case "ceiling based": case "floor based": case "roof based":
                case "face based": case "work plane based": case "line based": case "detail item": case "annotation":
                    capability = categoryId == nameof(BuiltInCategory.OST_Doors) || categoryId == nameof(BuiltInCategory.OST_Windows)
                        ? "experimental" : "supported";
                    break;
                case "curtain panel" when categoryId == nameof(BuiltInCategory.OST_Doors) || categoryId == nameof(BuiltInCategory.OST_Windows):
                    capability = "experimental";
                    break;
                default:
                    capability = "inspect-only";
                    break;
            }
            return new TemplateMetadata
            {
                Category = categoryName, BuiltInCategory = categoryId, Placement = placement, NativePlacement = nativePlacement,
                Capability = capability, RevitVersion = version,
            };
        }

        private static string ReadPlacement(Document doc, Family family, string category, string nativePlacement)
        {
            switch (category)
            {
                case "OST_DetailComponents": return "detail item";
                case "OST_GenericAnnotation": return "annotation";
                case "OST_TitleBlocks": return "title block";
                case "OST_ProfileFamilies": return "profile";
                case "OST_CurtainWallPanels": return nativePlacement == "Adaptive" ? "Pattern Based" : "curtain panel";
            }
            if (category != null && (category.EndsWith("Tags", StringComparison.Ordinal) || category.EndsWith("Tag", StringComparison.Ordinal)))
                return "tag";
            if ((category == nameof(BuiltInCategory.OST_Doors) || category == nameof(BuiltInCategory.OST_Windows)) &&
                new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>().Any(wall => wall.WallType?.Kind == WallKind.Curtain))
                return "curtain panel";
            switch (nativePlacement)
            {
                case "OneLevelBased": return "non hosted";
                case "OneLevelBasedHosted": case "WorkPlaneBased":
                    var hosting = family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR);
                    if (hosting != null && hosting.StorageType == StorageType.Integer)
                    {
                        switch ((FamilyHostingBehavior)hosting.AsInteger())
                        {
                            case FamilyHostingBehavior.Wall: return "wall based";
                            case FamilyHostingBehavior.Floor: return "floor based";
                            case FamilyHostingBehavior.Ceiling: return "ceiling based";
                            case FamilyHostingBehavior.Roof: return "roof based";
                            case FamilyHostingBehavior.Face: return "face based";
                        }
                    }
                    return nativePlacement == "WorkPlaneBased" && hosting?.StorageType == StorageType.Integer && (FamilyHostingBehavior)hosting.AsInteger() == FamilyHostingBehavior.None ? "work plane based" : null;
                case "CurveBased": return "line based";
                case "TwoLevelsBased": return "two level based";
                case "Adaptive": return "adaptive";
                case "Invalid": return null;
                default: return nativePlacement == "CurveBasedDetail" ? "detail item" : null;
            }
        }

        public static Document Open(Application app, string path, out TemplateMetadata metadata)
        {
            path = CanonicalPath(path);
            string revision = Revision(path, app.VersionNumber);
            var document = app.NewFamilyDocument(path);
            if (document == null) throw new InvalidOperationException($"Revit could not open '{Path.GetFileName(path)}'.");
            try
            {
                metadata = Read(document, app.VersionNumber);
                if (revision == null || revision != Revision(path, app.VersionNumber))
                    throw new InvalidOperationException("The template file changed while Revit opened it. Select it again.");
                Remember(path, revision, metadata);
                return document;
            }
            catch
            {
                Close(document);
                throw;
            }
        }

        public static void Close(Document document)
        {
            if (document != null && document.IsValidObject && !document.Close(false))
                throw new InvalidOperationException("Revit could not close the temporary template document.");
        }

        public static void ApplyCategory(Document doc, BuiltInCategory target)
        {
            if (U.IdValue(doc.OwnerFamily.FamilyCategory?.Id) == (long)target) return;
            var category = Category.GetCategory(doc, target);
            if (category == null) throw new InvalidOperationException($"Category '{target}' is unavailable in this family document.");
            doc.OwnerFamily.FamilyCategory = category;
            if (U.IdValue(doc.OwnerFamily.FamilyCategory?.Id) != (long)target)
                throw new InvalidOperationException($"Revit did not assign the requested category '{target}'.");
        }

        public static void CheckCategory(Document doc, BuiltInCategory target, TemplateMetadata source, string version)
        {
            if (source.BuiltInCategory == target.ToString()) return;
            using (var transaction = new Transaction(doc, "FamilyForge template compatibility"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start template compatibility validation.");
                try
                {
                    ApplyCategory(doc, target);
                    doc.Regenerate();
                    var actual = Read(doc, version);
                    var error = FamilyTemplates.PlacementError(source.Placement, actual.Placement);
                    if (error != null) throw new InvalidOperationException(error);
                }
                finally { transaction.RollBack(); }
            }
        }

        public static BuiltInCategory TargetCategory(FamilySpec spec)
        {
            string name = string.IsNullOrWhiteSpace(spec.Category) ? "Generic Models" : spec.Category;
            if (!Categories.TryGet(name, spec.BuiltInCategory, out var target))
                throw new InvalidOperationException($"Unsupported target category '{spec.BuiltInCategory ?? name}'. Select a supported category.");
            if (TwoD.Is2D(spec) && target != (spec.FamilyKind == TwoD.Detail ? BuiltInCategory.OST_DetailComponents : BuiltInCategory.OST_GenericAnnotation))
                throw new InvalidOperationException("The target category conflicts with the 2D family kind.");
            return target;
        }

        public static Document OpenForBuild(Application app, FamilySpec spec, BuiltInCategory target, BuildOptions options,
            List<string> warnings, out string selectedPath, out TemplateMetadata metadata)
        {
            bool automatic = string.IsNullOrEmpty(options.TemplatePath);
            string placement = RequiredPlacement(spec, target, automatic);
            bool generic = options.AllowGenericTemplateFallback && AllowsGeneric(target, placement);
            var paths = automatic ? Candidates(app, target, placement, options.Imperial, generic)
                : new IReadOnlyList<string>[] { new[] { CanonicalPath(options.TemplatePath) } };
            selectedPath = null;
            metadata = null;
            foreach (var group in paths)
            {
                if (group.Count > 1)
                    throw new InvalidOperationException($"Multiple template candidates have equal priority. Choose one under Build into → Template: {string.Join(", ", group.Select(Path.GetFileName))}.");
                string path = group[0];
                Document doc;
                try { doc = Open(app, path, out metadata); }
                catch (Exception e)
                {
                    string message = $"Revit {app.VersionNumber} could not open template '{Path.GetFileName(path)}': {e.Message}";
                    if (!automatic) throw new InvalidOperationException(message, e);
                    warnings.Add(message);
                    continue;
                }
                string error = CompatibilityError(metadata, target, placement, options.CategoryPolicy, generic, spec.BuiltInCategory != null);
                if (error != null)
                {
                    Close(doc);
                    if (!automatic) throw new InvalidOperationException(error);
                    warnings.Add($"Skipped '{Path.GetFileName(path)}'. {error}");
                    continue;
                }
                if (metadata.BuiltInCategory == nameof(BuiltInCategory.OST_GenericModel) && target != BuiltInCategory.OST_GenericModel)
                    warnings.Add($"Using '{Path.GetFileName(path)}' as the compatible generic template for {Categories.DisplayName(target)}.");
                if (metadata.Capability == "experimental") warnings.Add("This native template combination is experimental. Validate it in a disposable Revit project.");
                selectedPath = path;
                return doc;
            }
            string details = warnings.Count > 0 ? " " + warnings[warnings.Count - 1] : "";
            throw new InvalidOperationException($"No compatible {placement} template for '{target}' was found in Revit {app.VersionNumber}. Select an installed or custom .rft under Build into → Template.{details}");
        }

        public static string RequiredPlacement(FamilySpec spec, BuiltInCategory category, bool automatic)
        {
            if (spec.FamilyKind == TwoD.Detail) return "detail item";
            if (spec.FamilyKind == TwoD.Annotation) return "annotation";
            if (spec.TemplateKind != null) return spec.TemplateKind;
            if (string.Equals(spec.Category, LineArrays.Category, StringComparison.OrdinalIgnoreCase)) return "line based";
            if (category == BuiltInCategory.OST_Doors || category == BuiltInCategory.OST_Windows) return "wall based";
            return automatic ? "non hosted" : null;
        }

        public static string CompatibilityError(TemplateMetadata metadata, BuiltInCategory target, string placement,
            TemplateCategoryPolicy policy, bool allowGeneric, bool hasExplicitId)
        {
            if (metadata.Placement == null || metadata.Capability == "inspect-only")
                return $"Build is unavailable for this template (Revit placement: {metadata.NativePlacement}).";
            var placementError = FamilyTemplates.PlacementError(placement, metadata.Placement);
            if (placementError != null) return placementError;
            if (metadata.BuiltInCategory == target.ToString()) return null;
            if (policy == TemplateCategoryPolicy.Preserve && target == BuiltInCategory.OST_GenericModel && !hasExplicitId) return null;
            if (policy == TemplateCategoryPolicy.Target && allowGeneric && metadata.BuiltInCategory == nameof(BuiltInCategory.OST_GenericModel)) return null;
            return $"Template category '{metadata.Category}' is incompatible with target '{target}'. Choose a compatible template.";
        }

        public static bool AllowsGeneric(BuiltInCategory category, string placement) =>
            category != BuiltInCategory.OST_Doors && category != BuiltInCategory.OST_Windows &&
            category != BuiltInCategory.OST_DetailComponents && category != BuiltInCategory.OST_GenericAnnotation &&
            (placement == null || placement == "non hosted" || placement == "wall based" || placement == "ceiling based" ||
                placement == "floor based" || placement == "roof based" || placement == "face based" ||
                placement == "work plane based" || placement == "line based");

        public static IReadOnlyList<IReadOnlyList<string>> Candidates(Application app, BuiltInCategory category, string placement,
            bool imperial, bool allowGeneric)
        {
            var paths = Inventory(app.FamilyTemplatePath, app.VersionNumber);
            var native = Categories.TemplateNames(category, placement, imperial);
            var generic = Categories.TemplateNames(BuiltInCategory.OST_GenericModel, placement, imperial);
            var knownNames = new HashSet<string>(native.Concat(generic), StringComparer.OrdinalIgnoreCase);
            var localized = paths.Where(path => !knownNames.Contains(Path.GetFileName(path)))
                .Select(path => (path, metadata: Cached(path, app.VersionNumber)))
                .Where(item => item.metadata?.Placement == placement).ToList();
            var groups = FamilyTemplates.RankTemplatePaths(paths, native, Array.Empty<string>(), false, app.FamilyTemplatePath).ToList();
            var localizedNative = localized.Where(item => item.metadata.BuiltInCategory == category.ToString()).Select(item => item.path).ToArray();
            if (localizedNative.Length > 0) groups.Add(localizedNative);
            if (allowGeneric)
            {
                groups.AddRange(FamilyTemplates.RankTemplatePaths(paths, Array.Empty<string>(), generic, true, app.FamilyTemplatePath));
                var localizedGeneric = localized.Where(item => item.metadata.BuiltInCategory == nameof(BuiltInCategory.OST_GenericModel))
                    .Select(item => item.path).ToArray();
                if (localizedGeneric.Length > 0) groups.Add(localizedGeneric);
            }
            return groups;
        }
    }
}

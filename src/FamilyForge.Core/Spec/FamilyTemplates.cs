using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FamilyForge.Core.Spec
{
    public static class FamilyTemplates
    {
        private static readonly (string Name, string Words)[] Kinds =
        {
            ("wall based", @"wall"),
            ("ceiling based", @"ceiling"),
            ("floor based", @"floor"),
            ("roof based", @"roof"),
            ("face based", @"face|surface"),
            ("work plane based", @"work[\s-]+plane"),
            ("line based", @"line"),
            ("two level based", @"(?:two|2)[\s-]+levels?"),
            ("Pattern Based", @"pattern"),
        };

        private static readonly string[] OtherKinds =
        {
            "non hosted", "adaptive", "curtain panel", "profile", "detail item", "tag", "annotation", "title block",
        };

        private static readonly Regex Negation = new Regex(
            @"\b(?:not|no|never|avoid)\s+(?:(?:use|using|a|an|the|be)\s+)*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string FromRequest(string request)
        {
            if (string.IsNullOrWhiteSpace(request)) return null;
            request = Regex.Replace(request, "[\u2010-\u2015]", "-");
            var found = new List<string>();
            foreach (var (name, words) in Kinds)
            {
                string host = $"(?:{words})";
                string article = @"(?:(?:a|an|the)\s+)?";
                string pattern = $@"\b(?:{host}[\s-]+(?:based(?!\s+on\b)|hosted|mounted)|"
                    + $@"(?:hosted|mounted)\s+(?:on|in)\s+{article}{host}|"
                    + $@"based\s+on\s+{article}{host}(?=\s*(?:$|[.,;!?\r\n]|\s+template\b)))\b";
                if (name == "two level based")
                    pattern += @"|\b(?:spans?|between)\s+(?:two|2)\s+levels\b";
                var matches = Regex.Matches(request, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (matches.Cast<Match>().Any(m => !Negation.IsMatch(request.Substring(0, m.Index))))
                    found.Add(name);
            }
            return found.Count == 1 ? found[0] : null;
        }

        public const string WallOnSurface = "on wall";
        public const string WallRecessed = "recessed";
        public const string FrameDepthMatchWall = "match wall";
        public const string FrameDepthFixed = "fixed";

        private static readonly HashSet<string> DoorTemplateTypeParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Width", "Height", "Rough Width", "Rough Height", "Thickness",
            "Frame Width", "Frame Projection Int.", "Frame Projection Ext.",
        };

        private static readonly HashSet<string> WindowTemplateTypeParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Width", "Height", "Default Sill Height", "Rough Width", "Rough Height",
        };

        public static bool IsDoor(FamilySpec s) =>
            s != null && (string.Equals(s.Category, "Doors", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(s.BuiltInCategory, "OST_Doors", StringComparison.OrdinalIgnoreCase));

        public static bool IsWindow(FamilySpec s) =>
            s != null && (string.Equals(s.Category, "Windows", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(s.BuiltInCategory, "OST_Windows", StringComparison.OrdinalIgnoreCase));

        public static bool IsOpeningFamily(FamilySpec s) => IsDoor(s) || IsWindow(s);

        public static bool IsDoorOrWindowRequest(string category, string description)
        {
            if (string.Equals(category, "Doors", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(category, "Windows", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "Auto", StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrWhiteSpace(description)) return false;
            var matches = Regex.Matches(description, @"\b(?:door|doors|window|windows)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return matches.Cast<Match>().Any(m => !Negation.IsMatch(description.Substring(0, m.Index)));
        }

        public static string FrameDepthFromRequest(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            bool matchWall = Regex.IsMatch(text, @"\b(?:match\s+(?:host\s+)?wall|wall\s+thickness|full\s+wall|interior\s*(?:and|&|to)\s*exterior)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            bool fixedDepth = Regex.IsMatch(text, @"\b(?:fixed\s+(?:frame|depth)|independent\s+of\s+wall)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (matchWall && !fixedDepth) return FrameDepthMatchWall;
            if (fixedDepth && !matchWall) return FrameDepthFixed;
            return null;
        }

        public static bool IsDoorOrWindowTemplateTypeParam(FamilySpec s, string paramName)
        {
            if (string.IsNullOrWhiteSpace(paramName)) return false;
            if (IsDoor(s)) return DoorTemplateTypeParams.Contains(paramName.Trim());
            if (IsWindow(s)) return WindowTemplateTypeParams.Contains(paramName.Trim());
            return false;
        }

        public static string WallMountFromRequest(string request)
        {
            if (string.IsNullOrWhiteSpace(request)) return null;
            bool hasOnWall = Regex.IsMatch(request, @"\b(?:on[\s-]+wall|surface[\s-]+mounted|surface[\s-]+mount)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            bool hasRecessed = Regex.IsMatch(request, @"\b(?:recessed|in[\s-]+wall|flush[\s-]+in[\s-]+wall|embedded[\s-]+in[\s-]+wall)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (hasOnWall && !hasRecessed) return WallOnSurface;
            if (hasRecessed && !hasOnWall) return WallRecessed;
            return null;
        }

        public static string Normalize(string kind)
        {
            if (string.IsNullOrWhiteSpace(kind)) return null;
            string spelling = Regex.Replace(kind.Trim(), @"[\s_\-\u2010-\u2015]+", " ");
            if (string.Equals(spelling, "unhosted", StringComparison.OrdinalIgnoreCase)) return "non hosted";
            return Kinds.Select(x => x.Name).Concat(OtherKinds)
                .FirstOrDefault(name => string.Equals(name, spelling, StringComparison.OrdinalIgnoreCase));
        }

        public static string PlacementError(string requestedKind, string actualKind)
        {
            if (string.IsNullOrWhiteSpace(requestedKind)) return null;
            string requested = Normalize(requestedKind);
            if (requested == null) return $"Unknown template placement '{requestedKind}'.";
            string actual = Normalize(actualKind);
            if (actual == null) return $"The template's placement could not be verified as '{requested}'.";
            return requested == actual ? null : $"The template has '{actual}' placement. The family requires '{requested}'.";
        }

        /// <summary>Return ordered candidate groups. Paths within a group have equal priority.</summary>
        public static IReadOnlyList<IReadOnlyList<string>> RankTemplatePaths(IEnumerable<string> paths,
            IReadOnlyList<string> nativeNames, IReadOnlyList<string> genericNames, bool allowGeneric, string preferredRoot)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var byName = paths.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(comparer).ToLookup(path =>
            {
                string normalized = path.Replace('\\', '/');
                return normalized.Substring(normalized.LastIndexOf('/') + 1);
            }, comparer);
            string rootPrefix = string.IsNullOrWhiteSpace(preferredRoot) ? null : preferredRoot.Replace('\\', '/').TrimEnd('/') + "/";
            var names = allowGeneric ? nativeNames.Concat(genericNames) : nativeNames;
            var ranked = new List<IReadOnlyList<string>>();
            foreach (string name in names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(comparer))
                foreach (var group in byName[name].GroupBy(path => rootPrefix == null ||
                    path.Replace('\\', '/').StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)).OrderByDescending(group => group.Key))
                    ranked.Add(group.OrderBy(path => path, comparer).ToArray());
            return ranked;
        }
    }
}

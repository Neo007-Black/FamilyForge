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

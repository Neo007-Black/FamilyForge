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
            ("line based", @"line"),
            ("two level based", @"(?:two|2)[\s-]+levels?"),
            ("Pattern Based", @"pattern"),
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

        public static string Normalize(string kind) =>
            Kinds.FirstOrDefault(x => string.Equals(x.Name, kind?.Trim(), StringComparison.OrdinalIgnoreCase)).Name;
    }
}

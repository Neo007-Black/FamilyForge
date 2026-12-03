using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;

namespace FamilyForge.Core.Settings
{
    /// <summary>A 2D symbol the user fixed and saved ("Save as my symbol"), reused when a matching family is made.</summary>
    public class SavedSymbol
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>lines | detail | annotation (as in planSymbol.as). Annotation symbols are in printed mm.</summary>
        [JsonProperty("as")] public string As { get; set; } = PlanSymbols.Annotation;
        [JsonProperty("symbols")] public List<SymbolSpec> Symbols { get; set; } = new List<SymbolSpec>();
        [JsonProperty("saved")] public DateTime Saved { get; set; } = DateTime.Now;
    }

    /// <summary>The user's own symbols, one JSON file each in %AppData%\FamilyForge\symbols.</summary>
    public static class SymbolLibrary
    {
        public static string Folder => Path.Combine(AppSettings.Folder, "symbols");

        private static readonly HashSet<string> Small = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "a", "an", "and", "the", "with", "for", "of", "to", "in", "on", "type", "family", "symbol", "plan", "tag" };

        public static List<SavedSymbol> List()
        {
            var list = new List<SavedSymbol>();
            if (!Directory.Exists(Folder)) return list;
            foreach (var f in Directory.GetFiles(Folder, "*.json"))
            {
                try { var s = JsonConvert.DeserializeObject<SavedSymbol>(File.ReadAllText(f)); if (s?.Symbols?.Count > 0) list.Add(s); }
                catch (Exception) { /* a broken file is skipped */ }
            }
            return list;
        }

        /// <summary>Saves (or replaces, by name) a symbol; returns the file path.</summary>
        public static string Save(SavedSymbol s)
        {
            if (string.IsNullOrWhiteSpace(s?.Name)) throw new ArgumentException("The symbol needs a name.");
            if (s.Symbols == null || s.Symbols.Count == 0) throw new ArgumentException("There is no symbol to save.");
            Directory.CreateDirectory(Folder);
            string file = Path.Combine(Folder, Slug(s.Name) + ".json");
            File.WriteAllText(file, JsonConvert.SerializeObject(s, Formatting.Indented, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            return file;
        }

        public static SavedSymbol Match(string text) => Match(text, List());

        /// <summary>Every saved symbol whose name words all appear in the text, most specific first.</summary>
        public static List<SavedSymbol> Matches(string text, IEnumerable<SavedSymbol> library = null)
        {
            var have = new HashSet<string>(Words(text), StringComparer.OrdinalIgnoreCase);
            return (library ?? List())
                .Select(s => new { s, words = Words(s.Name).Where(w => !Small.Contains(w)).ToList() })
                .Where(x => x.words.Count > 0 && x.words.All(have.Contains))
                .OrderByDescending(x => x.words.Count).ThenByDescending(x => x.s.Saved)
                .Select(x => x.s).ToList();
        }

        /// <summary>
        /// The saved symbol whose name words all appear in the text (e.g. "Pendent sprinkler" in "pendent glass bulb
        /// sprinkler, K80"); the one with most words wins. Null when none matches.
        /// </summary>
        public static SavedSymbol Match(string text, IEnumerable<SavedSymbol> library)
        {
            var have = new HashSet<string>(Words(text), StringComparer.OrdinalIgnoreCase);
            return library
                .Select(s => new { s, words = Words(s.Name).Where(w => !Small.Contains(w)).ToList() })
                .Where(x => x.words.Count > 0 && x.words.All(have.Contains))
                .OrderByDescending(x => x.words.Count).ThenByDescending(x => x.s.Saved)
                .Select(x => x.s).FirstOrDefault();
        }

        private static IEnumerable<string> Words(string text) =>
            Regex.Matches((text ?? "").ToLowerInvariant(), "[a-z0-9]+").Cast<Match>()
                .Select(m => m.Value.Length > 3 && m.Value.EndsWith("s") && !m.Value.EndsWith("ss") ? m.Value.Substring(0, m.Value.Length - 1) : m.Value);   // sprinklers → sprinkler

        private static string Slug(string name) => Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    }
}

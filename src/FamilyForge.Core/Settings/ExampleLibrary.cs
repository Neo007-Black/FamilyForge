using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Settings
{
    /// <summary>A family the user checked in Revit and approved ("Looks right, learn from this").</summary>
    public class SavedExample
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("category")] public string Category { get; set; } = "";
        [JsonProperty("mode")] public string Mode { get; set; } = "parametric";
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("spec")] public JObject Spec { get; set; }
        [JsonProperty("saved")] public DateTime Saved { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// The user's approved families, one JSON file each in %AppData%\FamilyForge\examples. They stay on this PC.
    /// The closest ones are shown to the AI with each new request, so it follows what the user has already approved.
    /// </summary>
    public static class ExampleLibrary
    {
        public static string Folder => Path.Combine(AppSettings.Folder, "examples");
        /// <summary>Specs longer than this are not sent to the AI (they would crowd out the request).</summary>
        public const int MaxSpecChars = 24000;

        private static readonly HashSet<string> Small = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "a", "an", "and", "the", "with", "for", "of", "to", "in", "on", "at", "by", "x", "mm", "type", "family", "model", "make", "create", "parametric", "size", "sizes" };

        public static List<SavedExample> List()
        {
            var list = new List<SavedExample>();
            if (!Directory.Exists(Folder)) return list;
            foreach (var f in Directory.GetFiles(Folder, "*.json"))
            {
                try { var e = JsonConvert.DeserializeObject<SavedExample>(File.ReadAllText(f)); if (e?.Spec != null) list.Add(e); }
                catch (Exception) { /* a broken file is skipped */ }
            }
            return list.OrderByDescending(e => e.Saved).ToList();
        }

        /// <summary>Saves (or replaces, by name) an approved family; returns the file path.</summary>
        public static string Save(SavedExample e)
        {
            if (string.IsNullOrWhiteSpace(e?.Name)) throw new ArgumentException("The example needs a name.");
            if (e.Spec == null) throw new ArgumentException("There is no family to learn from.");
            Directory.CreateDirectory(Folder);
            string file = Path.Combine(Folder, Slug(e.Name) + ".json");
            File.WriteAllText(file, JsonConvert.SerializeObject(e, Formatting.Indented));
            return file;
        }

        public static bool Delete(string name)
        {
            string file = Path.Combine(Folder, Slug(name ?? "") + ".json");
            if (!File.Exists(file)) return false;
            File.Delete(file);
            return true;
        }

        /// <summary>
        /// The approved families closest to a request: shared words in name and description, plus the same category
        /// and mode. Needs at least the same category and one shared word, or two shared words. Best first.
        /// </summary>
        public static List<SavedExample> Matches(string description, string category, string mode, int max = 2, IEnumerable<SavedExample> library = null)
        {
            var have = new HashSet<string>(Words(description), StringComparer.OrdinalIgnoreCase);
            bool auto = string.IsNullOrWhiteSpace(category) || category.Equals("Auto", StringComparison.OrdinalIgnoreCase);
            return (library ?? List())
                .Where(e => e.Spec != null && e.Spec.ToString(Formatting.None).Length <= MaxSpecChars)
                .Select(e =>
                {
                    var words = new HashSet<string>(Words(e.Name + " " + e.Description), StringComparer.OrdinalIgnoreCase);
                    int shared = words.Count(have.Contains);
                    bool sameCat = !auto && string.Equals(e.Category, category, StringComparison.OrdinalIgnoreCase);
                    bool sameMode = string.Equals(e.Mode, mode, StringComparison.OrdinalIgnoreCase);
                    int score = shared * 2 + (sameCat ? 3 : 0) + (sameMode ? 1 : 0);
                    bool ok = shared >= 2 || (sameCat && shared >= 1);
                    return new { e, score, ok };
                })
                .Where(x => x.ok).OrderByDescending(x => x.score).ThenByDescending(x => x.e.Saved)
                .Take(max).Select(x => x.e).ToList();
        }

        private static IEnumerable<string> Words(string text) =>
            Regex.Matches((text ?? "").ToLowerInvariant(), "[a-z][a-z0-9]+").Cast<Match>()
                .Select(m => m.Value.Length > 3 && m.Value.EndsWith("s") && !m.Value.EndsWith("ss") ? m.Value.Substring(0, m.Value.Length - 1) : m.Value)
                .Where(w => !Small.Contains(w)).Distinct();

        private static string Slug(string name) => Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    }
}

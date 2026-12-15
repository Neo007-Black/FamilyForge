using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Settings
{
    /// <summary>A saved family, its build report, and the information needed to reopen it.</summary>
    public class HistoryEntry
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("category")] public string Category { get; set; }
        [JsonProperty("mode")] public string Mode { get; set; }
        [JsonProperty("units")] public string Units { get; set; } = "metric";
        [JsonProperty("description")] public string Description { get; set; }
        [JsonProperty("rfaPath")] public string RfaPath { get; set; }
        [JsonProperty("savedAt")] public DateTime SavedAt { get; set; }
        /// <summary>Small PNG data URL of the preview.</summary>
        [JsonProperty("thumbnail")] public string Thumbnail { get; set; }
        [JsonProperty("spec")] public FamilySpec Spec { get; set; }
        [JsonProperty("buildReport", NullValueHandling = NullValueHandling.Ignore)] public JObject BuildReport { get; set; }
    }

    /// <summary>
    /// Keeps the last <see cref="Capacity"/> saved families in %APPDATA%\FamilyForge\history\ (one JSON file each).
    /// Saving a family with the same name replaces its entry, so each family appears once at its latest saved version.
    /// </summary>
    public class HistoryStore
    {
        public const int Capacity = 5;
        public const int MaxThumbnailChars = 400_000;
        public string Folder { get; }

        public HistoryStore(string folder = null)
        {
            Folder = folder ?? Path.Combine(AppSettings.Folder, "history");
        }

        public static string IdFor(string name)
        {
            string slug = Regex.Replace((name ?? "family").Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
            if (slug.Length == 0) slug = "family";
            return slug.Length > 80 ? slug.Substring(0, 80) : slug;
        }

        public HistoryEntry Save(HistoryEntry e)
        {
            if (e?.Spec == null) throw new ArgumentException("Nothing to save.");
            Directory.CreateDirectory(Folder);
            e.Id = IdFor(e.Name ?? e.Spec.Name);
            e.SavedAt = DateTime.Now;
            if (e.Thumbnail != null && e.Thumbnail.Length > MaxThumbnailChars) e.Thumbnail = null;
            Write(e);
            Trim();
            return e;
        }

        private void Write(HistoryEntry entry)
        {
            string path = PathFor(entry.Id);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonConvert.SerializeObject(entry, Formatting.Indented));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        /// <summary>Newest first, without the specs (for the gallery).</summary>
        public List<HistoryEntry> List()
        {
            return LoadAll().Select(e =>
            {
                e.Spec = null;
                e.BuildReport = null;
                return e;
            }).ToList();
        }

        public HistoryEntry Get(string id)
        {
            string path = PathFor(IdFor(id));
            return File.Exists(path) ? Read(path) : null;
        }

        public bool Delete(string id)
        {
            string path = PathFor(IdFor(id));
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }

        private void Trim()
        {
            foreach (var old in LoadAll().Skip(Capacity)) Delete(old.Id);
        }

        private List<HistoryEntry> LoadAll()
        {
            if (!Directory.Exists(Folder)) return new List<HistoryEntry>();
            return Directory.GetFiles(Folder, "*.json").Select(Read).Where(e => e != null)
                .OrderByDescending(e => e.SavedAt).ToList();
        }

        private static HistoryEntry Read(string path)
        {
            try { return JsonConvert.DeserializeObject<HistoryEntry>(File.ReadAllText(path)); }
            catch { return null; } // a damaged file is ignored, not fatal
        }

        private string PathFor(string id) => Path.Combine(Folder, id + ".json");
    }
}

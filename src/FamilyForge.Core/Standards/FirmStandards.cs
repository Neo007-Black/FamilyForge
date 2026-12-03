using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace FamilyForge.Core.Standards
{
    /// <summary>
    /// A folder of Markdown files (naming, materials, modeling rules) plus an optional familyforge.json:
    /// { "naming_prefix": "BP", "category_codes": { "Electrical Equipment": "ELEC" }, "save_folder": "...",
    ///   "default_material_prefix": "BP" }
    /// </summary>
    public class FirmStandards
    {
        public const int MaxChars = 40000;
        public string Folder { get; private set; }
        public string MarkdownText { get; private set; } = "";
        public List<string> Files { get; } = new List<string>();
        public StandardsConfig Config { get; private set; } = new StandardsConfig();
        public List<string> Warnings { get; } = new List<string>();

        public static FirmStandards Load(string folder)
        {
            var fs = new FirmStandards { Folder = folder };
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return fs;

            var sb = new StringBuilder();
            foreach (var f in Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string text = File.ReadAllText(f);
                if (sb.Length + text.Length > MaxChars)
                {
                    fs.Warnings.Add($"Standards over {MaxChars / 1000} KB; '{Path.GetFileName(f)}' and later files were skipped.");
                    break;
                }
                sb.AppendLine($"## {Path.GetFileNameWithoutExtension(f)}").AppendLine(text.Trim()).AppendLine();
                fs.Files.Add(f);
            }
            fs.MarkdownText = sb.ToString();

            string cfg = Path.Combine(folder, "familyforge.json");
            if (File.Exists(cfg))
            {
                try { fs.Config = JsonConvert.DeserializeObject<StandardsConfig>(File.ReadAllText(cfg)) ?? new StandardsConfig(); }
                catch (Exception e) { fs.Warnings.Add("familyforge.json could not be read: " + e.Message); }
            }
            return fs;
        }

        /// <summary>Applies prefix_CODE_Name, e.g. BP_ELEC_Diesel Generator.</summary>
        public string FamilyName(string category, string baseName)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Config.NamingPrefix)) parts.Add(Config.NamingPrefix.Trim());
            if (Config.CategoryCodes != null && category != null && Config.CategoryCodes.TryGetValue(category, out var code) && !string.IsNullOrWhiteSpace(code))
                parts.Add(code.Trim());
            string prefix = string.Join("_", parts);
            if (prefix.Length == 0 || baseName.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase)) return baseName;
            return prefix + "_" + baseName;
        }

        public string PromptSection()
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(Config.MaterialPrefix))
                sb.AppendLine($"- Start every new material name with \"{Config.MaterialPrefix} \".");
            if (MarkdownText.Length > 0) sb.AppendLine(MarkdownText);
            return sb.ToString();
        }
    }

    public class StandardsConfig
    {
        [JsonProperty("naming_prefix")] public string NamingPrefix { get; set; }
        [JsonProperty("category_codes")] public Dictionary<string, string> CategoryCodes { get; set; } = new Dictionary<string, string>();
        [JsonProperty("save_folder")] public string SaveFolder { get; set; }
        [JsonProperty("default_material_prefix")] public string MaterialPrefix { get; set; }
    }
}

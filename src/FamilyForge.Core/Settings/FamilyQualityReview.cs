using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Settings
{
    public sealed class FamilyQualityReview
    {
        [JsonProperty("blockers")] public List<string> Blockers { get; set; } = new List<string>();
        [JsonProperty("unverified")] public List<string> Unverified { get; set; } = new List<string>();
        [JsonProperty("revitVersion")] public string RevitVersion { get; set; }

        public static FamilyQualityReview Evaluate(string category, string revitVersion, bool built,
            IEnumerable<string> types, JArray flex, JArray project)
        {
            var review = new FamilyQualityReview { RevitVersion = revitVersion };
            if (!built) review.Blockers.Add("Build and save the family before approval.");

            var rows = (project ?? new JArray()).OfType<JObject>().ToList();
            var flexRows = (flex ?? new JArray()).OfType<JObject>().ToList();
            foreach (var row in flexRows.Concat(rows))
            {
                var label = string.Join(" · ", new[] { (string)row["type"], (string)row["part"] }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                string message = (string)row["message"] ?? "No diagnostic was recorded.";
                if ((string)row["status"] == "failed") review.Blockers.Add($"{label}: {message}");
                if ((string)row["status"] == "unsupported") review.Unverified.Add($"{label}: {message}");
            }
            if (!flexRows.Any(row => (string)row["status"] == "passed"))
                review.Unverified.Add("No passing native type measurements were recorded.");

            string[] required;
            switch ((category ?? "").Trim().ToUpperInvariant())
            {
                case "OST_DOORS": case "DOORS":
                    required = new[] { "Wall placement", "Wall opening", "Nominal opening area" };
                    break;
                case "OST_WINDOWS": case "WINDOWS":
                    required = new[] { "Wall placement", "Wall opening", "Nominal opening area", "Sill offset" };
                    break;
                case "OST_DUCTTERMINAL": case "AIR TERMINALS":
                    required = new[] { "Ceiling placement", "Duct connector", "Duct connection" };
                    break;
                default:
                    required = Array.Empty<string>();
                    review.Unverified.Add("Automated project placement checks are outside the current scope for this category.");
                    break;
            }

            var declared = (types ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (required.Length > 0 && (declared.Count == 0 || declared.Any(type => required.Any(part => !rows.Any(row =>
                string.Equals((string)row["type"], type, StringComparison.OrdinalIgnoreCase)
                && (string)row["part"] == part && (string)row["status"] == "passed")))))
                review.Blockers.Add("Every declared type needs passing required scratch-project checks. See the placement report for failures or missing coverage.");
            return review;
        }

        public static string Fingerprint(string path)
        {
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }

        public static bool MatchesFile(HistoryEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.RfaFingerprint) || string.IsNullOrWhiteSpace(entry.RfaPath))
                return false;
            try { return string.Equals(Fingerprint(entry.RfaPath), entry.RfaFingerprint, StringComparison.Ordinal); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
        }
    }
}

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Settings
{
    /// <summary>Asks GitHub for the newest FamilyForge release, at most once a day. Never sends anything about the user.</summary>
    public static class UpdateCheck
    {
        public const string Repo = "Neo007-Black/FamilyForge-Download";
        public static string ReleasesPage => $"https://github.com/{Repo}/releases/latest";

        public sealed class Release { public string Version, Page, Download, Notes; }

        /// <summary>"v0.2.0" newer than "0.1.0"? Text after the numbers (beta tags) is ignored.</summary>
        public static bool IsNewer(string tag, string current)
        {
            Version a = Parse(tag), b = Parse(current);
            return a != null && b != null && a > b;
        }

        public static Version Parse(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(v, @"(\d+)(\.\d+)?(\.\d+)?(\.\d+)?");
            if (!m.Success) return null;
            var parts = m.Value.Split('.');
            int P(int i) => i < parts.Length ? int.Parse(parts[i]) : 0;
            return new Version(P(0), P(1), P(2));
        }

        /// <summary>Reads GitHub's "latest release" answer: tag, page, and the FamilyForge-Setup.exe download if attached.</summary>
        public static Release ParseRelease(string json)
        {
            var o = JObject.Parse(json);
            var r = new Release { Version = ((string)o["tag_name"] ?? "").TrimStart('v', 'V'), Page = (string)o["html_url"] ?? ReleasesPage, Notes = (string)o["name"] };
            if (o["assets"] is JArray assets)
                foreach (var a in assets)
                    if (((string)a["name"] ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { r.Download = (string)a["browser_download_url"]; break; }
            return r;
        }

        /// <summary>The newest release if it is newer than this one and not skipped; null otherwise (also on any network problem).</summary>
        public static async Task<Release> NewerAsync(string current, AppSettings s, CancellationToken ct = default)
        {
            if (s.LastUpdateCheck > DateTime.Now.AddHours(-20)) return null;
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("FamilyForge/" + current);
                    http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    var res = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct).ConfigureAwait(false);
                    s.LastUpdateCheck = DateTime.Now;
                    if (!res.IsSuccessStatusCode) return null;   // no release yet, or GitHub busy
                    var r = ParseRelease(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (!IsNewer(r.Version, current)) return null;
                    if (string.Equals(s.SkipUpdateVersion, r.Version, StringComparison.OrdinalIgnoreCase)) return null;
                    return r;
                }
            }
            catch (Exception) { return null; }
        }
    }
}

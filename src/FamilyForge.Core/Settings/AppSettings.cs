using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FamilyForge.Core.AI;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace FamilyForge.Core.Settings
{
    /// <summary>App-wide settings in %APPDATA%\FamilyForge\settings.json. API keys are encrypted for the current Windows user.</summary>
    public class AppSettings
    {
        [JsonConverter(typeof(StringEnumConverter))]
        public AiProviderKind Provider { get; set; } = AiProviderKind.ClaudeCode;
        /// <summary>Empty = provider default.</summary>
        public string Model { get; set; } = "";
        public string ClaudePath { get; set; } = "";
        public string CodexPath { get; set; } = "";
        public string AntigravityPath { get; set; } = "";
        public string AnthropicKeyProtected { get; set; } = "";
        public string OpenAiKeyProtected { get; set; } = "";
        public string StandardsFolder { get; set; } = "";
        public string SaveFolder { get; set; } = "";
        public int TimeoutMinutes { get; set; } = 10;
        public int MaxRepairAttempts { get; set; } = 1;
        /// <summary>Cut voids in Revit automatically. Off: voids are left for the user to cut (Modify → Cut Geometry).</summary>
        public bool CutVoids { get; set; } = false;
        /// <summary>"dark", "light" or "system" (follow Windows).</summary>
        public string Theme { get; set; } = "dark";
        /// <summary>Last .rft chosen per category, e.g. "Casework" → C:\...\Metric Casework.rft.</summary>
        /// <summary>When FamilyForge last asked GitHub for a newer release.</summary>
        public DateTime LastUpdateCheck { get; set; }
        /// <summary>A release the user chose to skip ("Later" on its banner).</summary>
        public string SkipUpdateVersion { get; set; } = "";
        /// <summary>Optional override for the Google Apps Script auth Web App URL.</summary>
        public string AuthEndpoint { get; set; } = "";
        /// <summary>DPAPI-encrypted verified email session token.</summary>
        public string AccessTokenProtected { get; set; } = "";
        /// <summary>Stable per-device identifier for single-device session enforcement.</summary>
        public string DeviceId { get; set; } = "";

        /// <summary>How long the last design runs took (seconds), newest last: used to show an estimate while the AI works.</summary>
        public System.Collections.Generic.List<int> RecentDesignSeconds { get; set; } = new System.Collections.Generic.List<int>();

        /// <summary>Record one design run and keep the last 8.</summary>
        public void RecordDesignTime(double seconds)
        {
            RecentDesignSeconds.Add((int)Math.Round(seconds));
            while (RecentDesignSeconds.Count > 8) RecentDesignSeconds.RemoveAt(0);
        }

        /// <summary>"about 1-2 min" from the recent runs, or null with fewer than two runs.</summary>
        public string DesignEstimate()
        {
            if (RecentDesignSeconds == null || RecentDesignSeconds.Count < 2) return null;
            var s = new System.Collections.Generic.List<int>(RecentDesignSeconds); s.Sort();
            int lo = s[s.Count / 4], hi = s[(s.Count * 3) / 4];
            string Fmt(int v) => v < 90 ? $"{Math.Max(10, (int)Math.Round(v / 10.0) * 10)} s" : $"{Math.Round(v / 60.0)} min";
            int loM = (int)Math.Round(lo / 60.0), hiM = (int)Math.Max(1, Math.Round(hi / 60.0));
            if (hi < 90) return "about " + Fmt(hi);
            return loM >= 1 && loM < hiM ? $"about {loM}-{hiM} min" : "about " + Fmt(hi);
        }

        public System.Collections.Generic.Dictionary<string, string> TemplateByCategory { get; set; } = new System.Collections.Generic.Dictionary<string, string>();

        [JsonIgnore] public string AnthropicKey { get => Unprotect(AnthropicKeyProtected); set => AnthropicKeyProtected = Protect(value); }
        [JsonIgnore] public string OpenAiKey { get => Unprotect(OpenAiKeyProtected); set => OpenAiKeyProtected = Protect(value); }

        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FamilyForge");
        public static string FilePath => Path.Combine(Folder, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath)) return JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
            catch { /* corrupt file: fall back to defaults */ }
            return new AppSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented));
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }

        public IAiProvider CreateProvider()
        {
            switch (Provider)
            {
                case AiProviderKind.ClaudeCode: return new ClaudeCodeCliProvider(ClaudePath);
                case AiProviderKind.Codex: return new CodexCliProvider(CodexPath);
                case AiProviderKind.Antigravity: return new AntigravityCliProvider(AntigravityPath);
                case AiProviderKind.AnthropicApi: return new AnthropicApiProvider(AnthropicKey);
                case AiProviderKind.OpenAiApi: return new OpenAiApiProvider(OpenAiKey);
                default: throw new ArgumentOutOfRangeException();
            }
        }

        public AccessToken ReadAccessToken()
        {
            string plain = Unprotect(AccessTokenProtected);
            if (string.IsNullOrWhiteSpace(plain)) return null;
            try { return JsonConvert.DeserializeObject<AccessToken>(plain); }
            catch { return null; }
        }

        public void WriteAccessToken(AccessToken tok)
        {
            AccessTokenProtected = tok == null ? "" : Protect(JsonConvert.SerializeObject(tok));
        }

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FamilyForge.v1");

        private static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));
        }

        private static string Unprotect(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(cipher), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
    }
}

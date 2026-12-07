using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Settings
{
    public sealed class AccessStatus
    {
        [JsonProperty("required")] public bool Required { get; set; }
        [JsonProperty("signedIn")] public bool SignedIn { get; set; }
        [JsonProperty("email")] public string Email { get; set; } = "";
        [JsonProperty("expires")] public string Expires { get; set; } = "";
        [JsonProperty("message")] public string Message { get; set; } = "";
    }

    /// <summary>
    /// Email sign-in &amp; admin allowlist check backed by a free Google Sheets + Apps Script Web App.
    /// Verified session state is stored DPAPI-encrypted in AppSettings.AccessTokenProtected.
    /// </summary>
    public static class EmailAccess
    {
        /// <summary>
        /// Paste your deployed Google Apps Script Web App URL here before building FamilyForge-Setup.exe.
        /// When empty (and no override in settings.json), FamilyForge runs in open local/dev mode without an email gate.
        /// </summary>
        public const string DefaultEndpoint = "https://script.google.com/macros/s/AKfycbzV1n4esTYj2BJcggEUFII2EbHOhiew01ebSTHz105OVPb2JCiBq5a6Pp1iOj7cD7AV/exec";
        public const int OfflineGraceDays = 7;

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        public static string Endpoint(AppSettings s) =>
            !string.IsNullOrWhiteSpace(s?.AuthEndpoint) ? s.AuthEndpoint.Trim() : DefaultEndpoint;

        public static bool IsRequired(AppSettings s) => !string.IsNullOrWhiteSpace(Endpoint(s));

        public static AccessStatus GetStatus(AppSettings s)
        {
            if (!IsRequired(s))
                return new AccessStatus { Required = false, SignedIn = true, Message = "Open mode (no email gate configured)." };

            var tok = s.ReadAccessToken();
            if (tok == null || string.IsNullOrWhiteSpace(tok.Email))
                return new AccessStatus { Required = true, SignedIn = false, Message = "Sign in with an approved email." };

            if (!string.IsNullOrWhiteSpace(tok.Expires) && DateTime.TryParse(tok.Expires, out var exp) && DateTime.UtcNow.Date > exp.Date)
                return new AccessStatus { Required = true, SignedIn = false, Email = tok.Email, Expires = tok.Expires, Message = "Access expired. Contact the admin." };

            if ((DateTime.UtcNow - tok.VerifiedUtc).TotalDays > OfflineGraceDays)
                return new AccessStatus { Required = true, SignedIn = false, Email = tok.Email, Expires = tok.Expires, Message = "Session check expired. Re-verify online." };

            return new AccessStatus { Required = true, SignedIn = true, Email = tok.Email, Expires = tok.Expires, Message = "Signed in." };
        }

        public static void EnsureAllowed(AppSettings s)
        {
            var st = GetStatus(s);
            if (st.Required && !st.SignedIn)
                throw new InvalidOperationException(st.Message);
        }

        public static async Task<AccessStatus> RequestCodeAsync(AppSettings s, string email, CancellationToken ct = default)
        {
            string url = Endpoint(s);
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("No auth endpoint configured.");
            email = (email ?? "").Trim().ToLowerInvariant();
            if (!email.Contains("@") || !email.Contains(".")) throw new InvalidOperationException("Enter a valid email address.");

            var res = await PostAsync(url, new JObject { ["action"] = "requestCode", ["email"] = email }, ct).ConfigureAwait(false);
            bool ok = (bool?)res["ok"] ?? false;
            string msg = (string)res["message"] ?? (ok ? "Verification code sent." : "Request denied.");
            if (!ok) throw new InvalidOperationException(msg);
            return new AccessStatus { Required = true, SignedIn = false, Email = email, Message = msg };
        }

        public static async Task<AccessStatus> VerifyCodeAsync(AppSettings s, string email, string code, CancellationToken ct = default)
        {
            string url = Endpoint(s);
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("No auth endpoint configured.");
            email = (email ?? "").Trim().ToLowerInvariant();
            code = (code ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Enter the 6-digit verification code from your email.");

            var res = await PostAsync(url, new JObject { ["action"] = "verifyCode", ["email"] = email, ["code"] = code }, ct).ConfigureAwait(false);
            bool ok = (bool?)res["ok"] ?? false;
            string msg = (string)res["message"] ?? (ok ? "Signed in." : "Verification failed.");
            if (!ok) throw new InvalidOperationException(msg);

            string exp = (string)res["expires"] ?? "";
            s.WriteAccessToken(new AccessToken { Email = email, Expires = exp, VerifiedUtc = DateTime.UtcNow });
            s.Save();
            return GetStatus(s);
        }

        public static async Task<AccessStatus> RefreshCheckAsync(AppSettings s, CancellationToken ct = default)
        {
            if (!IsRequired(s)) return GetStatus(s);
            var tok = s.ReadAccessToken();
            if (tok == null || string.IsNullOrWhiteSpace(tok.Email)) return GetStatus(s);

            try
            {
                var res = await PostAsync(Endpoint(s), new JObject { ["action"] = "check", ["email"] = tok.Email }, ct).ConfigureAwait(false);
                bool ok = (bool?)res["ok"] ?? false;
                if (!ok)
                {
                    s.WriteAccessToken(null);
                    s.Save();
                    return new AccessStatus { Required = true, SignedIn = false, Email = tok.Email, Message = (string)res["message"] ?? "Access revoked by admin." };
                }
                tok.VerifiedUtc = DateTime.UtcNow;
                tok.Expires = (string)res["expires"] ?? tok.Expires;
                s.WriteAccessToken(tok);
                s.Save();
                return GetStatus(s);
            }
            catch
            {
                // Offline: honour the 7-day grace period in GetStatus(s).
                return GetStatus(s);
            }
        }

        public static void SignOut(AppSettings s)
        {
            s.WriteAccessToken(null);
            s.Save();
        }

        private static async Task<JObject> PostAsync(string url, JObject payload, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException($"Auth server returned {(int)resp.StatusCode}.");
                    return JObject.Parse(body);
                }
            }
        }
    }

    public sealed class AccessToken
    {
        [JsonProperty("email")] public string Email { get; set; } = "";
        [JsonProperty("expires")] public string Expires { get; set; } = "";
        [JsonProperty("verifiedUtc")] public DateTime VerifiedUtc { get; set; }
    }
}

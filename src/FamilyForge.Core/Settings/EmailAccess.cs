using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
        [JsonProperty("deviceName")] public string DeviceName { get; set; } = "";
        [JsonProperty("message")] public string Message { get; set; } = "";
    }

    /// <summary>
    /// Email sign-in, single-device session lock &amp; admin allowlist check backed by Google Sheets + Apps Script.
    /// Verified session state is stored DPAPI-encrypted in AppSettings.AccessTokenProtected.
    /// </summary>
    public static class EmailAccess
    {
        public const string DefaultEndpoint = "https://script.google.com/macros/s/AKfycbwuulHTUNPK1Ado4FCibj15LxyH0yzhshJove-9pXG9WAId0D1ZgRF2d8PTqWq-gZFg/exec";
        public const string AppKey = "FF2_9f8a7c6e4d2b1a0987654321fedcba98";
        public const string SupportEmail = "tyrotechsupport@gmail.com";
        public const int OfflineGraceDays = 7;

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private static string _cachedDeviceId;

        public static string Endpoint(AppSettings s)
        {
            string ep = s?.AuthEndpoint?.Trim();
            if (string.IsNullOrWhiteSpace(ep) || ep.EndsWith("/macros/s/demo/exec", StringComparison.OrdinalIgnoreCase))
                return DefaultEndpoint;
            return ep;
        }

        public static bool IsRequired(AppSettings s) => !string.IsNullOrWhiteSpace(Endpoint(s));

        public static string GetDeviceId(AppSettings s)
        {
            if (!string.IsNullOrWhiteSpace(_cachedDeviceId)) return _cachedDeviceId;
            if (!string.IsNullOrWhiteSpace(s?.DeviceId))
            {
                _cachedDeviceId = s.DeviceId.Trim();
                return _cachedDeviceId;
            }
            string raw = Environment.MachineName + "|" + Environment.UserName + "|" + Guid.NewGuid().ToString("N");
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2"));
                _cachedDeviceId = sb.ToString();
            }
            if (s != null) { s.DeviceId = _cachedDeviceId; try { s.Save(); } catch { } }
            return _cachedDeviceId;
        }

        public static AccessStatus GetStatus(AppSettings s)
        {
            if (!IsRequired(s))
                return new AccessStatus { Required = false, SignedIn = true, Message = "Open mode (no email gate configured)." };

            var tok = s.ReadAccessToken();
            if (tok == null || string.IsNullOrWhiteSpace(tok.Email) || string.IsNullOrWhiteSpace(tok.SessionToken))
                return new AccessStatus { Required = true, SignedIn = false, Message = "Sign in with an approved email." };

            string devId = GetDeviceId(s);
            if (!string.IsNullOrWhiteSpace(tok.DeviceId) && !string.Equals(tok.DeviceId, devId, StringComparison.OrdinalIgnoreCase))
                return new AccessStatus { Required = true, SignedIn = false, Email = tok.Email, Message = "Session belongs to another device. Please sign in again." };

            if (!string.IsNullOrWhiteSpace(tok.Expires) && DateTime.TryParse(tok.Expires, out var exp) && DateTime.UtcNow.Date > exp.Date)
                return new AccessStatus { Required = true, SignedIn = false, Email = tok.Email, Expires = tok.Expires, Message = $"Your 30-day FamilyForge access has expired. Contact {SupportEmail} to renew or extend access." };

            if ((DateTime.UtcNow - tok.VerifiedUtc).TotalDays > OfflineGraceDays)
                return new AccessStatus { Required = true, SignedIn = false, Email = tok.Email, Expires = tok.Expires, Message = "Session check expired. Re-verify online." };

            return new AccessStatus
            {
                Required = true,
                SignedIn = true,
                Email = tok.Email,
                Expires = tok.Expires,
                DeviceName = Environment.MachineName,
                Message = "Signed in.",
            };
        }

        public static void EnsureAllowed(AppSettings s)
        {
            var st = GetStatus(s);
            if (st.Required && !st.SignedIn)
                throw new InvalidOperationException(st.Message);
        }

        public static async Task<AccessStatus> EnsureAllowedLiveAsync(AppSettings s, CancellationToken ct = default)
        {
            EnsureAllowed(s);
            if (!IsRequired(s)) return GetStatus(s);
            var tok = s.ReadAccessToken();
            if (tok != null && (DateTime.UtcNow - tok.VerifiedUtc).TotalMinutes >= 3)
            {
                var st = await RefreshCheckAsync(s, ct).ConfigureAwait(false);
                if (st.Required && !st.SignedIn) throw new InvalidOperationException(st.Message);
                return st;
            }
            return GetStatus(s);
        }

        public static async Task<AccessStatus> RequestCodeAsync(AppSettings s, string email, CancellationToken ct = default)
        {
            string url = Endpoint(s);
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("No auth endpoint configured.");
            email = (email ?? "").Trim().ToLowerInvariant();
            if (!email.Contains("@") || !email.Contains(".")) throw new InvalidOperationException("Enter a valid email address.");

            var res = await PostAsync(url, new JObject
            {
                ["appKey"] = AppKey,
                ["action"] = "requestCode",
                ["email"] = email,
                ["deviceId"] = GetDeviceId(s),
                ["deviceName"] = Environment.MachineName,
            }, ct).ConfigureAwait(false);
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

            string devId = GetDeviceId(s);
            var res = await PostAsync(url, new JObject
            {
                ["appKey"] = AppKey,
                ["action"] = "verifyCode",
                ["email"] = email,
                ["code"] = code,
                ["deviceId"] = devId,
                ["deviceName"] = Environment.MachineName,
            }, ct).ConfigureAwait(false);
            bool ok = (bool?)res["ok"] ?? false;
            string msg = (string)res["message"] ?? (ok ? "Signed in." : "Verification failed.");
            if (!ok) throw new InvalidOperationException(msg);

            string exp = (string)res["expires"] ?? "";
            string token = (string)res["sessionToken"] ?? "";
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Server did not issue a session token.");

            s.WriteAccessToken(new AccessToken
            {
                Email = email,
                Expires = exp,
                DeviceId = devId,
                SessionToken = token,
                VerifiedUtc = DateTime.UtcNow,
            });
            s.Save();
            return GetStatus(s);
        }

        public static async Task<AccessStatus> RefreshCheckAsync(AppSettings s, CancellationToken ct = default)
        {
            if (!IsRequired(s)) return GetStatus(s);
            var tok = s.ReadAccessToken();
            if (tok == null || string.IsNullOrWhiteSpace(tok.Email) || string.IsNullOrWhiteSpace(tok.SessionToken))
                return GetStatus(s);

            try
            {
                var res = await PostAsync(Endpoint(s), new JObject
                {
                    ["appKey"] = AppKey,
                    ["action"] = "check",
                    ["email"] = tok.Email,
                    ["deviceId"] = GetDeviceId(s),
                    ["deviceName"] = Environment.MachineName,
                    ["sessionToken"] = tok.SessionToken,
                }, ct).ConfigureAwait(false);
                bool ok = (bool?)res["ok"] ?? false;
                if (!ok)
                {
                    s.WriteAccessToken(null);
                    s.Save();
                    return new AccessStatus
                    {
                        Required = true,
                        SignedIn = false,
                        Email = tok.Email,
                        Message = (string)res["message"] ?? "Access revoked or signed in on another device.",
                    };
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

        public static async Task SignOutAsync(AppSettings s, CancellationToken ct = default)
        {
            var tok = s.ReadAccessToken();
            if (tok != null && !string.IsNullOrWhiteSpace(tok.Email) && !string.IsNullOrWhiteSpace(tok.SessionToken) && IsRequired(s))
            {
                try
                {
                    await PostAsync(Endpoint(s), new JObject
                    {
                        ["appKey"] = AppKey,
                        ["action"] = "signOut",
                        ["email"] = tok.Email,
                        ["deviceId"] = GetDeviceId(s),
                        ["sessionToken"] = tok.SessionToken,
                    }, ct).ConfigureAwait(false);
                }
                catch { /* best effort */ }
            }
            s.WriteAccessToken(null);
            s.Save();
        }

        public static string SanitizeDiagnostics(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string clean = text;
            clean = Regex.Replace(clean, @"sk-ant-[A-Za-z0-9_-]+", "[REDACTED]");
            clean = Regex.Replace(clean, @"sk-[A-Za-z0-9_-]{16,}", "[REDACTED]");
            clean = Regex.Replace(clean, @"AIza[A-Za-z0-9_-]{20,}", "[REDACTED]");
            clean = Regex.Replace(clean, @"Bearer\s+[A-Za-z0-9._-]{16,}", "Bearer [REDACTED]", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean, @"data:image/[a-zA-Z0-9.+-]+;base64,[A-Za-z0-9+/=]+", "[IMAGE_OMITTED]", RegexOptions.IgnoreCase);
            return clean;
        }

        public static async Task<string> SendIssueReportAsync(AppSettings s, IssueReport report, CancellationToken ct = default)
        {
            string url = Endpoint(s);
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException($"No support endpoint configured. Email {SupportEmail} directly.");
            report = report ?? new IssueReport();
            var tok = s?.ReadAccessToken();
            string email = !string.IsNullOrWhiteSpace(tok?.Email) ? tok.Email.Trim().ToLowerInvariant() : (report.Email ?? "").Trim().ToLowerInvariant();

            var res = await PostAsync(url, new JObject
            {
                ["appKey"] = AppKey,
                ["action"] = "reportIssue",
                ["email"] = email,
                ["deviceId"] = GetDeviceId(s),
                ["deviceName"] = Environment.MachineName,
                ["appVersion"] = (report.AppVersion ?? "").Trim(),
                ["revitVersion"] = (report.RevitVersion ?? "").Trim(),
                ["provider"] = (report.Provider ?? "").Trim(),
                ["model"] = (report.Model ?? "").Trim(),
                ["errorSummary"] = SanitizeDiagnostics(report.ErrorSummary ?? ""),
                ["userNote"] = SanitizeDiagnostics(report.UserNote ?? ""),
                ["diagnostics"] = SanitizeDiagnostics(report.Diagnostics ?? ""),
            }, ct).ConfigureAwait(false);

            bool ok = (bool?)res["ok"] ?? false;
            string msg = (string)res["message"] ?? (ok ? $"Issue report sent to {SupportEmail}." : "Could not send issue report.");
            if (!ok) throw new InvalidOperationException(msg);
            return msg;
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

    public sealed class IssueReport
    {
        public string Email { get; set; } = "";
        public string AppVersion { get; set; } = "";
        public string RevitVersion { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string ErrorSummary { get; set; } = "";
        public string UserNote { get; set; } = "";
        public string Diagnostics { get; set; } = "";
    }

    public sealed class AccessToken
    {
        [JsonProperty("email")] public string Email { get; set; } = "";
        [JsonProperty("expires")] public string Expires { get; set; } = "";
        [JsonProperty("deviceId")] public string DeviceId { get; set; } = "";
        [JsonProperty("sessionToken")] public string SessionToken { get; set; } = "";
        [JsonProperty("verifiedUtc")] public DateTime VerifiedUtc { get; set; }
    }
}

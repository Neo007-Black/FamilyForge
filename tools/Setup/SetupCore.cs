using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FamilyForge.Setup
{
    /// <summary>Installs and removes the add-in per Revit year, from the payload embedded in this exe.</summary>
    public static class SetupCore
    {
        public static readonly string[] SupportedYears = { "2018", "2019", "2020", "2021", "2022", "2023", "2024", "2025", "2026" };

        /// <summary>Zip entry names may use '\' (zips made by Windows PowerShell 5.1): treat both separators the same.</summary>
        public static string Norm(string name) => name.Replace('\\', '/');

        public static ZipArchive OpenPayload()
        {
            var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
            if (s == null) throw new InvalidOperationException("This installer has no add-in files inside. Rebuild it with make-installer.cmd.");
            return new ZipArchive(s, ZipArchiveMode.Read);
        }

        public static List<string> PayloadYears(ZipArchive zip) =>
            zip.Entries.Select(e => Norm(e.FullName).Split('/')[0]).Where(n => Regex.IsMatch(n, @"^\d{4}$")).Distinct().OrderBy(n => n).ToList();

        public static string AppData()
        {
            var env = Environment.GetEnvironmentVariable("APPDATA");
            return !string.IsNullOrEmpty(env) ? env : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
        public static string AddinsFolder(string year) => Path.Combine(AppData(), "Autodesk", "Revit", "Addins", year);

        /// <summary>Revit counts as installed when its program folder exists (Revit.exe), or the user's add-ins folder for that year does.</summary>
        public static bool RevitFound(string year)
        {
            var pf = Environment.GetEnvironmentVariable("ProgramFiles");
            if (!string.IsNullOrEmpty(pf) && File.Exists(Path.Combine(pf, "Autodesk", "Revit " + year, "Revit.exe"))) return true;
            return Directory.Exists(AddinsFolder(year));
        }

        public static bool FamilyForgeInstalled(string year) => File.Exists(Path.Combine(AddinsFolder(year), "FamilyForge.addin"));

        public static Version InstalledVersion(string year)
        {
            if (!FamilyForgeInstalled(year)) return null;
            var dll = Path.Combine(AddinsFolder(year), "FamilyForge", "FamilyForge.Revit.dll");
            try { return AssemblyName.GetAssemblyName(dll).Version; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (BadImageFormatException) { return null; }
        }

        // The refreshed 3.1.0 release replaces the original 3.1.0 and its two local test builds.
        public static bool CanReplace(Version installed, string productVersion, Version setupVersion) =>
            installed != null && (installed <= setupVersion ||
                (setupVersion.ToString(3) == "3.1.0" &&
                    (productVersion == "3.1.1-beta" || productVersion == "3.1.2-beta")));

        public static bool CanReplaceInstalled(string year, Version installed, Version setupVersion)
        {
            if (installed == null) return false;
            if (installed <= setupVersion) return true;
            var dll = Path.Combine(AddinsFolder(year), "FamilyForge", "FamilyForge.Revit.dll");
            try { return CanReplace(installed, FileVersionInfo.GetVersionInfo(dll).ProductVersion, setupVersion); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static List<string> UpgradeYears(IEnumerable<string> years, Version setupVersion) =>
            years.Where(year => CanReplaceInstalled(year, InstalledVersion(year), setupVersion)).ToList();

        public static bool RevitRunning() { try { return Process.GetProcessesByName("Revit").Length > 0; } catch { return false; } }

        public static void InstallYear(ZipArchive zip, string year)
        {
            var addins = AddinsFolder(year);
            var target = Path.Combine(addins, "FamilyForge");
            var manifestPath = Path.Combine(addins, "FamilyForge.addin");
            var staging = Path.Combine(addins, ".FamilyForge-" + Guid.NewGuid().ToString("N"));
            var stagedFiles = Path.Combine(staging, "new");
            var stagedManifest = Path.Combine(staging, "FamilyForge.addin");
            var backup = Path.Combine(staging, "previous");
            bool previousMoved = false, newMoved = false, keepBackup = false;
            try
            {
                string manifest = ExtractYear(zip, year, stagedFiles);
                var dll = Path.Combine(target, "FamilyForge.Revit.dll");
                string assemblyTag = "<Assembly>" + System.Security.SecurityElement.Escape(dll) + "</Assembly>";
                File.WriteAllText(stagedManifest, Regex.Replace(manifest, @"<Assembly>.*?</Assembly>", _ => assemblyTag, RegexOptions.Singleline), new UTF8Encoding(false));

                if (Directory.Exists(target))
                {
                    Directory.Move(target, backup);
                    previousMoved = true;
                }
                Directory.Move(stagedFiles, target);
                newMoved = true;
                if (File.Exists(manifestPath)) File.Replace(stagedManifest, manifestPath, null);
                else File.Move(stagedManifest, manifestPath);
            }
            catch
            {
                keepBackup = previousMoved;
                if (newMoved) Directory.Move(target, stagedFiles);
                if (previousMoved) Directory.Move(backup, target);
                keepBackup = false;
                throw;
            }
            finally
            {
                if (!keepBackup)
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }

        private static string ExtractYear(ZipArchive zip, string year, string target)
        {
            var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(target);
            string manifest = null;
            foreach (var e in zip.Entries)
            {
                var name = Norm(e.FullName);
                if (!name.StartsWith(year + "/", StringComparison.Ordinal) || name.EndsWith("/")) continue;
                var rel = name.Substring(year.Length + 1);
                if (rel.Equals("FamilyForge.addin", StringComparison.OrdinalIgnoreCase)) { using (var r = new StreamReader(e.Open(), Encoding.UTF8)) manifest = r.ReadToEnd(); continue; }
                var dest = Path.GetFullPath(Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // never write outside the add-in folder
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using (var src = e.Open()) using (var dst = File.Create(dest)) src.CopyTo(dst);
            }
            if (manifest == null) throw new InvalidOperationException("the add-in manifest for Revit " + year + " is missing from the installer");
            if (!File.Exists(Path.Combine(target, "FamilyForge.Revit.dll")))
                throw new InvalidOperationException("the add-in binary for Revit " + year + " is missing from the installer");
            return manifest;
        }

        public static bool UninstallYear(string year)
        {
            var addins = AddinsFolder(year);
            var manifest = Path.Combine(addins, "FamilyForge.addin");
            var target = Path.Combine(addins, "FamilyForge");
            bool any = false;
            if (File.Exists(manifest)) { File.Delete(manifest); any = true; }
            if (Directory.Exists(target)) { Directory.Delete(target, true); any = true; }
            return any;
        }
    }

    /// <summary>One AI provider FamilyForge can use. Kind is the AiProviderKind name written to settings.json.</summary>
    public sealed class Provider
    {
        public string Kind, Title, Note, Exe, PathField, KeyField, KeyHint, InstallHint, InstallerUrl, LoginArgs, StatusArgs;
        public string[] KnownPaths = new string[0];
        public bool IsKey => KeyField != null;

        public static readonly Provider[] All =
        {
            new Provider { Kind = "ClaudeCode", Title = "Claude Code", Note = "Your Claude subscription, through the Claude Code CLI", Exe = "claude", PathField = "ClaudePath",
                KnownPaths = new[] { @"%USERPROFILE%\.local\bin\claude.exe", @"%APPDATA%\npm\claude.cmd", @"%LOCALAPPDATA%\Programs\claude\claude.exe" },
                InstallerUrl = "https://claude.ai/install.ps1", LoginArgs = "auth login", StatusArgs = "auth status",
                InstallHint = "Install Claude Code from claude.com/code, run 'claude' once and sign in, then check again." },
            new Provider { Kind = "Codex", Title = "Codex (ChatGPT)", Note = "Your ChatGPT subscription, through the Codex CLI", Exe = "codex", PathField = "CodexPath",
                KnownPaths = new[] { @"%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe", @"%APPDATA%\npm\codex.cmd", @"%USERPROFILE%\.local\bin\codex.exe" },
                InstallerUrl = "https://chatgpt.com/codex/install.ps1", LoginArgs = "login", StatusArgs = "login status",
                InstallHint = "Install with 'npm i -g @openai/codex', run 'codex' once and sign in with ChatGPT, then check again." },
            new Provider { Kind = "Antigravity", Title = "Antigravity (Google)", Note = "Your Google account, through the Antigravity CLI", Exe = "agy", PathField = "AntigravityPath",
                KnownPaths = new[] { @"%LOCALAPPDATA%\agy\bin\agy.exe", @"%LOCALAPPDATA%\Programs\antigravity-cli\agy.exe", @"%USERPROFILE%\.local\bin\agy.exe", @"%APPDATA%\npm\agy.cmd" },
                InstallerUrl = "https://antigravity.google/cli/install.ps1", LoginArgs = "login", StatusArgs = "login --status",
                InstallHint = "Install the Antigravity CLI, run 'agy' once and sign in, then check again." },
            new Provider { Kind = "AnthropicApi", Title = "Anthropic API key", Note = "Pay per use with your own key", KeyField = "AnthropicKeyProtected", KeyHint = "sk-ant-..." },
            new Provider { Kind = "OpenAiApi", Title = "OpenAI API key", Note = "Pay per use with your own key", KeyField = "OpenAiKeyProtected", KeyHint = "sk-..." },
        };
    }

    public sealed class CheckResult
    {
        public bool Ok; public string Message; public string Path;
        public static CheckResult Good(string m, string path = null) => new CheckResult { Ok = true, Message = m, Path = path };
        public static CheckResult Bad(string m) => new CheckResult { Ok = false, Message = m };
    }

    /// <summary>Checks that the chosen AI really works on this PC before FamilyForge is installed.</summary>
    public static class AiCheck
    {
        public static string FindExe(Provider p)
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
                {
                    try { var f = System.IO.Path.Combine(dir.Trim().Trim('"'), p.Exe + ext); if (System.IO.Path.IsPathRooted(f) && File.Exists(f)) return f; } catch (ArgumentException) { }
                }
            }
            foreach (var k in p.KnownPaths) { var f = Environment.ExpandEnvironmentVariables(k); if (File.Exists(f)) return f; }
            return null;
        }

        // Only an explicit setup action may install software or open the sign-in window.
        public static Task<CheckResult> CheckCliAsync(Provider p, bool connect = false,
            IProgress<string> progress = null) => Task.Run(() =>
        {
            try
            {
                var exe = FindExe(p);
                if (exe == null)
                {
                    if (!connect) return CheckResult.Bad("CLI missing. Choose Install & sign in.");
                    progress?.Report("Downloading and installing " + p.Title + "…");
                    var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                    var command = "-NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; " +
                        "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; " +
                        "Invoke-RestMethod -Uri '" + p.InstallerUrl + "' | Invoke-Expression\"";
                    int result = Run(powershell, command, 600);
                    exe = FindExe(p);
                    if (result != 0 || exe == null)
                        return CheckResult.Bad("Install failed. Check your network and retry. " + p.InstallHint);
                }

                progress?.Report("Checking CLI and sign-in…");
                if (Run(exe, "--version", 30) != 0)
                    return CheckResult.Bad("CLI failed to start. " + p.InstallHint);
                if (Run(exe, p.StatusArgs, 30) != 0)
                {
                    if (!connect) return CheckResult.Bad("CLI installed. Choose Sign in to connect your account.");
                    progress?.Report("Complete sign-in in the browser or terminal, then return here.");
                    Run(exe, p.LoginArgs, 600, interactive: true);
                    if (Run(exe, p.StatusArgs, 30) != 0)
                        return CheckResult.Bad("Sign-in unconfirmed. Retry or update the CLI. " + p.InstallHint);
                }
                return CheckResult.Good("Ready · Signed in", exe);
            }
            catch (Exception e) { return CheckResult.Bad(e.Message + " Retry or check the CLI manually."); }
        });

        static int Run(string exe, string args, int seconds, bool interactive = false)
        {
            bool script = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                          exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo
            {
                FileName = script ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : exe,
                Arguments = script ? "/d /s /c \"\"" + exe + "\" " + args + "\"" : args,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = false,
                CreateNoWindow = !interactive,
                RedirectStandardOutput = !interactive,
                RedirectStandardError = !interactive,
            };
            using (var process = Process.Start(start))
            {
                // Drain both pipes without retaining account details or login URLs.
                if (!interactive)
                {
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                }
                if (process.WaitForExit(seconds * 1000)) return process.ExitCode;
                try { process.Kill(); } catch (InvalidOperationException) { }
                throw new TimeoutException("The operation timed out.");
            }
        }

        /// <summary>An API key: asks the provider for its model list, which only works with a valid key.</summary>
        public static async Task<CheckResult> CheckKeyAsync(Provider p, string key)
        {
            key = (key ?? "").Trim();
            if (key.Length < 20) return CheckResult.Bad("Paste your API key first.");
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, p.Kind == "AnthropicApi" ? "https://api.anthropic.com/v1/models?limit=1" : "https://api.openai.com/v1/models");
                    if (p.Kind == "AnthropicApi") { req.Headers.Add("x-api-key", key); req.Headers.Add("anthropic-version", "2023-06-01"); }
                    else req.Headers.Add("Authorization", "Bearer " + key);
                    var res = await http.SendAsync(req).ConfigureAwait(false);
                    if (res.IsSuccessStatusCode) return CheckResult.Good("Key works");
                    if ((int)res.StatusCode == 401 || (int)res.StatusCode == 403) return CheckResult.Bad("The key was refused. Check it and try again.");
                    return CheckResult.Bad("The provider answered " + (int)res.StatusCode + ". Try again in a moment.");
                }
            }
            catch (Exception e) { return CheckResult.Bad("Could not reach the provider: " + (e.InnerException?.Message ?? e.Message)); }
        }
    }

    /// <summary>
    /// Writes the chosen provider into %APPDATA%\FamilyForge\settings.json, keeping every other setting the user already has.
    /// Keys are encrypted for this Windows user (DPAPI), the same way FamilyForge stores them.
    /// </summary>
    public static class SettingsWriter
    {
        public static string FilePath => Path.Combine(SetupCore.AppData(), "FamilyForge", "settings.json");

        public static void Save(Provider p, string exePath, string key)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string json = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "{\n}";
            if (!Regex.IsMatch(json, @"^\s*\{[\s\S]*\}\s*$")) json = "{\n}";
            json = Set(json, "Provider", p.Kind);
            json = Set(json, "Model", "");
            if (p.PathField != null && exePath != null) json = Set(json, p.PathField, exePath);
            if (p.KeyField != null && !string.IsNullOrWhiteSpace(key)) json = Set(json, p.KeyField, Protect(key.Trim()));
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }

        /// <summary>Set a top-level string field: replace it if present, otherwise add it after the opening brace.</summary>
        public static string Set(string json, string field, string value)
        {
            var esc = Esc(value);
            var rx = new Regex("(\"" + Regex.Escape(field) + "\"\\s*:\\s*)(\"(?:[^\"\\\\]|\\\\.)*\"|null|-?\\d+|true|false)");
            if (rx.IsMatch(json)) return rx.Replace(json, m => m.Groups[1].Value + "\"" + esc + "\"", 1);
            int i = json.IndexOf('{');
            bool empty = Regex.IsMatch(json.Substring(i + 1), @"^\s*\}");
            return json.Substring(0, i + 1) + "\n  \"" + field + "\": \"" + esc + "\"" + (empty ? "" : ",") + json.Substring(i + 1);
        }

        private static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static string Protect(string plain)
        {
#if NETFRAMEWORK
            var entropy = Encoding.UTF8.GetBytes("FamilyForge.v1");
            return Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
#else
            return "TEST:" + plain;   // the real installer is .NET Framework; this only lets the logic be tested elsewhere
#endif
        }
    }
}

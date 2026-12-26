using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.AI
{
    /// <summary>
    /// Shared plumbing for subscription CLIs: a private temp folder, reference images written as files,
    /// the system text folded into the prompt, and the prompt sent on stdin.
    /// </summary>
    public abstract class CliProviderBase : IAiProvider
    {
        protected readonly string ConfiguredPath;
        protected CliProviderBase(string configuredPath) { ConfiguredPath = configuredPath; }

        public abstract AiProviderKind Kind { get; }
        public abstract string DisplayName { get; }
        protected abstract string ExeName { get; }
        protected abstract string[] KnownPaths { get; }
        protected abstract string InstallHint { get; }

        public virtual string ResolveExe()
        {
            var exe = ProcessRunner.Find(ConfiguredPath, ExeName, KnownPaths);
            if (exe == null) throw new AiException($"{DisplayName} was not found. {InstallHint}");
            return exe;
        }

        public async Task<AiResponse> CompleteAsync(AiRequest req, CancellationToken ct)
        {
            string exe = ResolveExe();
            string work = Path.Combine(Path.GetTempPath(), "FamilyForge", "ai", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                var imagePaths = new List<string>();
                int i = 1;
                foreach (var img in req.Images)
                {
                    string f = Path.Combine(work, $"ref{i++:00}{img.Extension}");
                    File.WriteAllBytes(f, img.Bytes);
                    imagePaths.Add(f);
                }
                var sw = Stopwatch.StartNew();
                string text = await RunAsync(exe, work, ComposePrompt(req, imagePaths), imagePaths, req, ct).ConfigureAwait(false);
                return new AiResponse { Text = text, Provider = Kind, Model = string.IsNullOrEmpty(req.Model) ? "default" : req.Model, Elapsed = sw.Elapsed };
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { /* temp cleanup is best effort */ }
            }
        }

        protected virtual string ComposePrompt(AiRequest req, List<string> imagePaths)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(req.System))
                sb.AppendLine("<instructions>").AppendLine(req.System.Trim()).AppendLine("</instructions>").AppendLine();
            if (imagePaths.Count > 0 && !AttachesImagesNatively)
            {
                sb.AppendLine("Reference images (open and look at each one before answering):");
                foreach (var p in imagePaths) sb.AppendLine("- " + p);
                sb.AppendLine();
            }
            sb.AppendLine(req.Prompt);
            sb.AppendLine();
            sb.AppendLine("Do not create, edit or run any files or commands. Reply with the requested content only.");
            return sb.ToString();
        }

        protected virtual bool AttachesImagesNatively => false;

        protected abstract Task<string> RunAsync(string exe, string work, string prompt, List<string> images, AiRequest req, CancellationToken ct);

        public async Task<string> CheckAsync(CancellationToken ct)
        {
            var r = await CompleteAsync(new AiRequest { Prompt = "Reply with exactly: OK", Timeout = TimeSpan.FromMinutes(2), Purpose = "check" }, ct).ConfigureAwait(false);
            return $"{DisplayName} answered in {r.Elapsed.TotalSeconds:0.0} s ({ResolveExe()}).";
        }

        /// <summary>Known model names for CLIs that cannot list them; users can still type any other name.</summary>
        protected virtual string[] KnownModels => new string[0];

        public virtual Task<List<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult(KnownModels.ToList());

        protected static string Fail(string tool, ProcessResult r)
        {
            string detail = (r.StdErr + "\n" + r.StdOut).Trim();
            if (detail.Length > 1500) detail = detail.Substring(0, 1500) + "…";
            string lower = detail.ToLowerInvariant();
            string hint = lower.Contains("login") || lower.Contains("auth") || lower.Contains("sign in") || lower.Contains("credential")
                ? $" Open a terminal, run '{tool}' once and sign in, then try again." : "";
            return $"{tool} exited with code {r.ExitCode}.{hint}\n{detail}";
        }
    }

    /// <summary>claude -p --output-format json  (prompt on stdin).</summary>
    public sealed class ClaudeCodeCliProvider : CliProviderBase
    {
        public ClaudeCodeCliProvider(string path) : base(path) { }
        public override AiProviderKind Kind => AiProviderKind.ClaudeCode;
        public override string DisplayName => "Claude Code";
        protected override string ExeName => "claude";
        protected override string[] KnownPaths => new[] { @"%USERPROFILE%\.local\bin\claude.exe", @"%APPDATA%\npm\claude.cmd", @"%LOCALAPPDATA%\Programs\claude\claude.exe" };
        protected override string InstallHint => "Install Claude Code (https://code.claude.com), run 'claude' once to sign in, or set its path in Settings.";
        protected override string[] KnownModels => new[] { "opus", "sonnet", "haiku", "claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5" };

        protected override async Task<string> RunAsync(string exe, string work, string prompt, List<string> images, AiRequest req, CancellationToken ct)
        {
            var args = new List<string> { "-p", "--output-format", "json" };
            if (!string.IsNullOrWhiteSpace(req.Model)) { args.Add("--model"); args.Add(req.Model); }
            if (images.Count > 0)
            {
                // Only allow reading the reference images in our temp folder.
                args.AddRange(new[] { "--add-dir", work, "--allowedTools", "Read" });
            }
            var r = await ProcessRunner.RunAsync(exe, args, prompt, work, req.Timeout, ct).ConfigureAwait(false);
            if (r.ExitCode != 0 && string.IsNullOrWhiteSpace(r.StdOut)) throw new AiException(Fail("claude", r));

            JToken root;
            try { root = JToken.Parse(r.StdOut.Trim()); }
            catch { if (r.ExitCode == 0) return r.StdOut; throw new AiException(Fail("claude", r)); }
            // Single result object, or (some versions) an array of events ending in a result.
            var result = root is JArray arr ? arr.LastOrDefault(t => (string)t["type"] == "result") : root;
            if (result == null) throw new AiException("Claude Code returned no result.");
            if ((bool?)result["is_error"] == true) throw new AiException("Claude Code: " + ((string)result["result"] ?? (string)result["subtype"] ?? "error"));
            return (string)result["result"] ?? "";
        }
    }

    /// <summary>codex exec … -o last.txt -  (prompt on stdin, images via -i).</summary>
    public sealed class CodexCliProvider : CliProviderBase
    {
        public CodexCliProvider(string path) : base(path) { }
        public override AiProviderKind Kind => AiProviderKind.Codex;
        public override string DisplayName => "ChatGPT (Codex CLI)";
        protected override string ExeName => "codex";
        protected override string[] KnownPaths => new[]
        {
            @"%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe", @"%APPDATA%\npm\codex.cmd",
            @"%USERPROFILE%\.local\bin\codex.exe",
            @"%LOCALAPPDATA%\Microsoft\WindowsApps\codex.exe"
        };
        protected override string InstallHint => "Install the Codex CLI (npm i -g @openai/codex), run 'codex' once and sign in with ChatGPT, or set its path in Settings.";
        protected override bool AttachesImagesNatively => true;
        protected override string[] KnownModels => new[] { "gpt-5.5" };

        public override Task<List<string>> ListModelsAsync(CancellationToken ct)
        {
            string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "models_cache.json");
            try
            {
                var models = JObject.Parse(File.ReadAllText(cache))["models"]
                    .Where(model => (string)model["visibility"] == "list")
                    .Select(model => (string)model["slug"])
                    .Where(slug => !string.IsNullOrWhiteSpace(slug))
                    .ToList();
                if (models.Count > 0) return Task.FromResult(models);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Newtonsoft.Json.JsonException) { }
            return base.ListModelsAsync(ct);
        }

        public override string ResolveExe()
        {
            var exe = ProcessRunner.Find(ConfiguredPath, ExeName, KnownPaths);
            if (exe != null) return exe;

            string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            try
            {
                foreach (string package in Directory.GetDirectories(packages, "OpenAI.Codex_*"))
                {
                    string candidate = Path.Combine(package, "app", "resources", "codex.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (DirectoryNotFoundException) { }

            throw new AiException($"{DisplayName} was not found. {InstallHint}");
        }

        protected override async Task<string> RunAsync(string exe, string work, string prompt, List<string> images, AiRequest req, CancellationToken ct)
        {
            string outFile = Path.Combine(work, "last-message.txt");
            var args = new List<string> { "exec", "--skip-git-repo-check", "--sandbox", "read-only", "--color", "never", "--ephemeral" };
            if (!string.IsNullOrWhiteSpace(req.Model)) { args.Add("-m"); args.Add(req.Model); }
            if (images.Count > 0) { args.Add("-i"); args.Add(string.Join(",", images)); }
            args.AddRange(new[] { "-o", outFile, "-" });
            var r = await ProcessRunner.RunAsync(exe, args, prompt, work, req.Timeout, ct).ConfigureAwait(false);
            if (File.Exists(outFile))
            {
                string text = File.ReadAllText(outFile, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
            if (r.ExitCode != 0) throw new AiException(Fail("codex", r));
            return r.StdOut;
        }
    }

    /// <summary>agy --output-format json  (non-TTY stdin → headless print mode).</summary>
    public sealed class AntigravityCliProvider : CliProviderBase
    {
        public AntigravityCliProvider(string path) : base(path) { }
        public override AiProviderKind Kind => AiProviderKind.Antigravity;
        public override string DisplayName => "Antigravity CLI";
        protected override string ExeName => "agy";
        protected override string[] KnownPaths => new[] { @"%LOCALAPPDATA%\agy\bin\agy.exe", @"%LOCALAPPDATA%\Programs\antigravity-cli\agy.exe", @"%USERPROFILE%\.local\bin\agy.exe", @"%APPDATA%\npm\agy.cmd" };
        protected override string InstallHint => "Install the Antigravity CLI, run 'agy' once interactively to sign in, or set its path in Settings.";

        /// <summary>Runs "agy models" and keeps the model slugs (first token of each line that looks like one).</summary>
        public override async Task<List<string>> ListModelsAsync(CancellationToken ct)
        {
            string exe = ResolveExe();
            var r = await ProcessRunner.RunAsync(exe, new[] { "models" }, "", Path.GetTempPath(), TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            if (r.ExitCode != 0) throw new AiException(Fail("agy models", r));
            return ParseModelList(r.StdOut);
        }

        public static List<string> ParseModelList(string text)
        {
            var list = new List<string>();
            foreach (var raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim().TrimStart('*', '-', '•', '>', ' ');
                var m = System.Text.RegularExpressions.Regex.Match(line, @"^([a-z][a-z0-9]*(?:[-.][a-z0-9]+)+)\b");
                if (m.Success && !list.Contains(m.Groups[1].Value)) list.Add(m.Groups[1].Value);
            }
            return list;
        }

        protected override async Task<string> RunAsync(string exe, string work, string prompt, List<string> images, AiRequest req, CancellationToken ct)
        {
            // -p would swallow the next flag as its prompt, so the prompt is piped instead.
            var args = new List<string> { "--output-format", "json", "--print-timeout", $"{Math.Max(1, (int)req.Timeout.TotalMinutes)}m" };
            if (!string.IsNullOrWhiteSpace(req.Model)) { args.Add("--model"); args.Add(req.Model); }
            if (images.Count > 0) { args.Add("--add-dir"); args.Add(work); }
            var r = await ProcessRunner.RunAsync(exe, args, prompt, work, req.Timeout, ct).ConfigureAwait(false);
            if (r.ExitCode != 0 && string.IsNullOrWhiteSpace(r.StdOut)) throw new AiException(Fail("agy", r));
            string outText = r.StdOut.Trim();
            try
            {
                var root = JToken.Parse(outText);
                if (root is JObject o)
                {
                    foreach (var key in new[] { "result", "response", "text", "output", "content" })
                        if (o[key] != null && o[key].Type == JTokenType.String) return (string)o[key];
                    if (o["error"] != null) throw new AiException("Antigravity: " + o["error"]);
                }
            }
            catch (Newtonsoft.Json.JsonReaderException) { /* plain text output */ }
            return outText;
        }
    }
}

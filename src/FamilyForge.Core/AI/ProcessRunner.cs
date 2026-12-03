using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FamilyForge.Core.AI
{
    public class ProcessResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; } = "";
        public string StdErr { get; set; } = "";
    }

    /// <summary>Runs a CLI with the prompt on stdin (avoids Windows command-line length and quoting limits).</summary>
    public static class ProcessRunner
    {
        public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, string stdin, string workingDir,
            TimeSpan timeout, CancellationToken ct, IDictionary<string, string> env = null)
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = workingDir ?? Path.GetTempPath(),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            string argLine = string.Join(" ", args.Select(Quote));
            string ext = Path.GetExtension(exe).ToLowerInvariant();
            if (ext == ".cmd" || ext == ".bat")
            {
                // npm-installed CLIs are .cmd shims; they must run through cmd.exe.
                psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                psi.Arguments = "/d /s /c \"" + Quote(exe) + " " + argLine + "\"";
            }
            else
            {
                psi.FileName = exe;
                psi.Arguments = argLine;
            }
            if (env != null) foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;

            using (var p = new Process { StartInfo = psi, EnableRaisingEvents = true })
            {
                var stdout = new StringBuilder();
                var stderr = new StringBuilder();
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
                p.Exited += (s, e) => exited.TrySetResult(true);

                try { p.Start(); }
                catch (Exception e) { throw new AiException($"Could not start '{exe}': {e.Message}", e); }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                // Write without a BOM, then close so the CLI sees end of input.
                var utf8 = new UTF8Encoding(false);
                using (var w = new StreamWriter(p.StandardInput.BaseStream, utf8))
                {
                    await w.WriteAsync(stdin ?? "").ConfigureAwait(false);
                }

                using (var timeoutCts = new CancellationTokenSource(timeout))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
                {
                    var cancelled = new TaskCompletionSource<bool>();
                    using (linked.Token.Register(() => cancelled.TrySetResult(true)))
                    {
                        var done = await Task.WhenAny(exited.Task, cancelled.Task).ConfigureAwait(false);
                        if (done != exited.Task)
                        {
                            KillTree(p);
                            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                            throw new AiException($"{Path.GetFileName(exe)} did not answer within {timeout.TotalMinutes:0} min.");
                        }
                    }
                }
                p.WaitForExit(); // flush async readers
                return new ProcessResult { ExitCode = p.ExitCode, StdOut = stdout.ToString(), StdErr = stderr.ToString() };
            }
        }

        private static void KillTree(Process p)
        {
            try
            {
                if (p.HasExited) return;
                using (var k = Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {p.Id}") { CreateNoWindow = true, UseShellExecute = false }))
                    k?.WaitForExit(5000);
            }
            catch { try { p.Kill(); } catch { } }
        }

        public static string Quote(string a)
        {
            if (string.IsNullOrEmpty(a)) return "\"\"";
            if (a.IndexOfAny(new[] { ' ', '\t', '"', '&', '|', '<', '>', '^', ',' }) < 0) return a;
            // Standard Windows argv quoting: backslashes are literal unless they precede a quote.
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); }
                else { sb.Append('\\', slashes).Append(c); }
                slashes = 0;
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }

        /// <summary>Find an executable: explicit setting, then PATH (.exe/.cmd/.bat), then known install locations.</summary>
        public static string Find(string configured, string name, params string[] knownPaths)
        {
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
            var exts = new[] { ".exe", ".cmd", ".bat", "" };
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                foreach (var e in exts)
                {
                    try
                    {
                        string f = Path.Combine(dir.Trim(), name + e);
                        if (File.Exists(f)) return f;
                    }
                    catch (ArgumentException) { }
                }
            }
            foreach (var k in knownPaths)
            {
                string f = Environment.ExpandEnvironmentVariables(k);
                if (File.Exists(f)) return f;
            }
            return null;
        }
    }
}

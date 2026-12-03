using System;
using System.IO;
using FamilyForge.Core.Settings;
using Newtonsoft.Json;

namespace FamilyForge.Core.AI
{
    /// <summary>Append-only JSONL log of AI calls (no image bytes, no keys) in %APPDATA%\FamilyForge\ai-activity.jsonl.</summary>
    public static class ActivityLog
    {
        private static readonly object Gate = new object();
        public static string FilePath => Path.Combine(AppSettings.Folder, "ai-activity.jsonl");

        public static void Write(string purpose, AiProviderKind provider, string model, TimeSpan elapsed, bool ok, string note, int promptChars, int replyChars, int images)
        {
            try
            {
                var line = JsonConvert.SerializeObject(new
                {
                    at = DateTime.Now.ToString("s"),
                    purpose,
                    provider = provider.ToString(),
                    model,
                    seconds = Math.Round(elapsed.TotalSeconds, 1),
                    ok,
                    note,
                    promptChars,
                    replyChars,
                    images,
                });
                lock (Gate)
                {
                    Directory.CreateDirectory(AppSettings.Folder);
                    File.AppendAllText(FilePath, line + Environment.NewLine);
                }
            }
            catch { /* logging must never break generation */ }
        }
    }
}

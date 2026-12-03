using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FamilyForge.Core.AI
{
    public enum AiProviderKind
    {
        /// <summary>Claude Code CLI (claude.exe) on the user's Claude subscription.</summary>
        ClaudeCode,
        /// <summary>OpenAI Codex CLI (codex) on the user's ChatGPT subscription.</summary>
        Codex,
        /// <summary>Google Antigravity CLI (agy) on the user's Google account.</summary>
        Antigravity,
        /// <summary>Anthropic Messages API with an API key.</summary>
        AnthropicApi,
        /// <summary>OpenAI Responses API with an API key.</summary>
        OpenAiApi,
    }

    public class AiImage
    {
        public string Name { get; set; } = "image.png";
        public string MediaType { get; set; } = "image/png";
        public byte[] Bytes { get; set; }

        public static AiImage FromDataUrl(string name, string dataUrl)
        {
            // data:image/png;base64,....
            int comma = dataUrl.IndexOf(',');
            if (!dataUrl.StartsWith("data:", StringComparison.Ordinal) || comma < 0) throw new FormatException("Not a data URL");
            string meta = dataUrl.Substring(5, comma - 5);
            string media = meta.Split(';')[0];
            return new AiImage { Name = name, MediaType = string.IsNullOrEmpty(media) ? "image/png" : media, Bytes = Convert.FromBase64String(dataUrl.Substring(comma + 1)) };
        }

        public string Extension => MediaType == "image/jpeg" ? ".jpg" : MediaType == "image/webp" ? ".webp" : MediaType == "image/gif" ? ".gif" : ".png";
    }

    public class AiRequest
    {
        public string System { get; set; } = "";
        public string Prompt { get; set; } = "";
        public List<AiImage> Images { get; set; } = new List<AiImage>();
        /// <summary>Empty = provider default.</summary>
        public string Model { get; set; }
        public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);
        public int MaxOutputTokens { get; set; } = 32000;
        /// <summary>Short label for the activity log, e.g. "design", "review".</summary>
        public string Purpose { get; set; } = "request";
    }

    public class AiResponse
    {
        public string Text { get; set; } = "";
        public AiProviderKind Provider { get; set; }
        public string Model { get; set; }
        public TimeSpan Elapsed { get; set; }
    }

    public class AiException : Exception
    {
        public AiException(string message, Exception inner = null) : base(message, inner) { }
    }

    public interface IAiProvider
    {
        AiProviderKind Kind { get; }
        string DisplayName { get; }
        Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct);
        /// <summary>Quick round trip to confirm the CLI is installed and signed in, or the key works.</summary>
        Task<string> CheckAsync(CancellationToken ct);
        /// <summary>Models this provider offers, best first. CLIs without a list command return their known aliases.</summary>
        Task<List<string>> ListModelsAsync(CancellationToken ct);
    }
}

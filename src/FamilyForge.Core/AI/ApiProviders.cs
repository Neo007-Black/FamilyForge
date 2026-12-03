using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.AI
{
    public abstract class ApiProviderBase : IAiProvider
    {
        protected static readonly HttpClient Http = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        protected readonly string ApiKey;
        protected ApiProviderBase(string apiKey) { ApiKey = apiKey; }

        public abstract AiProviderKind Kind { get; }
        public abstract string DisplayName { get; }
        public abstract string DefaultModel { get; }
        public abstract Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct);

        public async Task<string> CheckAsync(CancellationToken ct)
        {
            var r = await CompleteAsync(new AiRequest { Prompt = "Reply with exactly: OK", MaxOutputTokens = 20, Timeout = TimeSpan.FromMinutes(1), Purpose = "check" }, ct).ConfigureAwait(false);
            return $"{DisplayName} answered in {r.Elapsed.TotalSeconds:0.0} s (model {r.Model}).";
        }

        public abstract Task<List<string>> ListModelsAsync(CancellationToken ct);

        protected async Task<JObject> GetAsync(string url, Action<HttpRequestMessage> headers, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(ApiKey)) throw new AiException($"Add an API key for {DisplayName} first.");
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(30));
                var msg = new HttpRequestMessage(HttpMethod.Get, url);
                headers(msg);
                var resp = await Http.SendAsync(msg, cts.Token).ConfigureAwait(false);
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    string err = text;
                    try { err = (string)JObject.Parse(text).SelectToken("error.message") ?? text; } catch { }
                    throw new AiException($"{DisplayName} returned {(int)resp.StatusCode}: {err}");
                }
                return JObject.Parse(text);
            }
        }

        protected async Task<JObject> PostAsync(string url, JObject body, Action<HttpRequestMessage> headers, TimeSpan timeout, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(ApiKey)) throw new AiException($"No API key is set for {DisplayName}. Add it in Settings.");
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout);
                var msg = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json") };
                headers(msg);
                HttpResponseMessage resp;
                try { resp = await Http.SendAsync(msg, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                { throw new AiException($"{DisplayName} did not answer within {timeout.TotalMinutes:0} min."); }
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    string err = text;
                    try { err = (string)JObject.Parse(text).SelectToken("error.message") ?? text; } catch { }
                    throw new AiException($"{DisplayName} returned {(int)resp.StatusCode}: {err}");
                }
                return JObject.Parse(text);
            }
        }
    }

    /// <summary>Anthropic Messages API: POST /v1/messages.</summary>
    public sealed class AnthropicApiProvider : ApiProviderBase
    {
        public AnthropicApiProvider(string apiKey) : base(apiKey) { }
        public override AiProviderKind Kind => AiProviderKind.AnthropicApi;
        public override string DisplayName => "Anthropic API";
        public override string DefaultModel => "claude-sonnet-5-5";

        public override async Task<List<string>> ListModelsAsync(CancellationToken ct)
        {
            var json = await GetAsync("https://api.anthropic.com/v1/models?limit=100", m =>
            {
                m.Headers.Add("x-api-key", ApiKey);
                m.Headers.Add("anthropic-version", "2023-06-01");
            }, ct).ConfigureAwait(false);
            return (json["data"] ?? new JArray()).Select(d => (string)d["id"]).Where(id => !string.IsNullOrEmpty(id)).ToList();
        }

        public override async Task<AiResponse> CompleteAsync(AiRequest req, CancellationToken ct)
        {
            string model = string.IsNullOrWhiteSpace(req.Model) ? DefaultModel : req.Model;
            var content = new JArray();
            foreach (var img in req.Images)
                content.Add(new JObject
                {
                    ["type"] = "image",
                    ["source"] = new JObject { ["type"] = "base64", ["media_type"] = img.MediaType, ["data"] = Convert.ToBase64String(img.Bytes) }
                });
            content.Add(new JObject { ["type"] = "text", ["text"] = req.Prompt });
            var body = new JObject
            {
                ["model"] = model,
                ["max_tokens"] = req.MaxOutputTokens,
                ["messages"] = new JArray(new JObject { ["role"] = "user", ["content"] = content }),
            };
            if (!string.IsNullOrWhiteSpace(req.System)) body["system"] = req.System;

            var sw = Stopwatch.StartNew();
            var json = await PostAsync("https://api.anthropic.com/v1/messages", body, m =>
            {
                m.Headers.Add("x-api-key", ApiKey);
                m.Headers.Add("anthropic-version", "2023-06-01");
            }, req.Timeout, ct).ConfigureAwait(false);
            string text = string.Concat(json["content"]?.Where(c => (string)c["type"] == "text").Select(c => (string)c["text"]) ?? Enumerable.Empty<string>());
            if ((string)json["stop_reason"] == "max_tokens") throw new AiException("The answer was cut off (max tokens). Simplify the request or raise the limit.");
            return new AiResponse { Text = text, Provider = Kind, Model = (string)json["model"] ?? model, Elapsed = sw.Elapsed };
        }
    }

    /// <summary>OpenAI Responses API: POST /v1/responses.</summary>
    public sealed class OpenAiApiProvider : ApiProviderBase
    {
        public OpenAiApiProvider(string apiKey) : base(apiKey) { }
        public override AiProviderKind Kind => AiProviderKind.OpenAiApi;
        public override string DisplayName => "OpenAI API";
        public override string DefaultModel => "gpt-5.5";

        public override async Task<List<string>> ListModelsAsync(CancellationToken ct)
        {
            var json = await GetAsync("https://api.openai.com/v1/models", m => m.Headers.Add("Authorization", "Bearer " + ApiKey), ct).ConfigureAwait(false);
            return FilterOpenAiModels((json["data"] ?? new JArray()).Select(d => (string)d["id"]));
        }

        /// <summary>Keep text/vision chat models; drop embeddings, audio, image, moderation and dated snapshots.</summary>
        public static List<string> FilterOpenAiModels(IEnumerable<string> ids)
        {
            var skip = new[] { "embedding", "audio", "realtime", "tts", "whisper", "dall-e", "image", "moderation", "transcribe", "search", "babbage", "davinci", "instruct" };
            return ids.Where(id => !string.IsNullOrEmpty(id))
                .Where(id => id.StartsWith("gpt-") || id.StartsWith("o") && id.Length > 1 && char.IsDigit(id[1]) || id.StartsWith("chatgpt"))
                .Where(id => !skip.Any(k => id.Contains(k)))
                .Where(id => !System.Text.RegularExpressions.Regex.IsMatch(id, @"-\d{4}-\d{2}-\d{2}$"))
                .Distinct().OrderByDescending(id => id).ToList();
        }

        public override async Task<AiResponse> CompleteAsync(AiRequest req, CancellationToken ct)
        {
            string model = string.IsNullOrWhiteSpace(req.Model) ? DefaultModel : req.Model;
            var content = new JArray { new JObject { ["type"] = "input_text", ["text"] = req.Prompt } };
            foreach (var img in req.Images)
                content.Add(new JObject { ["type"] = "input_image", ["image_url"] = $"data:{img.MediaType};base64,{Convert.ToBase64String(img.Bytes)}" });
            var body = new JObject
            {
                ["model"] = model,
                ["max_output_tokens"] = req.MaxOutputTokens,
                ["input"] = new JArray(new JObject { ["role"] = "user", ["content"] = content }),
            };
            if (!string.IsNullOrWhiteSpace(req.System)) body["instructions"] = req.System;

            var sw = Stopwatch.StartNew();
            var json = await PostAsync("https://api.openai.com/v1/responses", body,
                m => m.Headers.Add("Authorization", "Bearer " + ApiKey), req.Timeout, ct).ConfigureAwait(false);
            var sb = new StringBuilder();
            foreach (var item in json["output"] ?? new JArray())
                foreach (var c in item["content"] ?? new JArray())
                    if ((string)c["type"] == "output_text") sb.Append((string)c["text"]);
            if (sb.Length == 0 && (string)json["status"] == "incomplete")
                throw new AiException("The answer was incomplete: " + json.SelectToken("incomplete_details.reason"));
            return new AiResponse { Text = sb.ToString(), Provider = Kind, Model = (string)json["model"] ?? model, Elapsed = sw.Elapsed };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FamilyForge.Core.AI;
using FamilyForge.Core.Settings;
using FamilyForge.Core.Spec;
using FamilyForge.Core.Standards;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Generation
{
    public class GenerationRequest
    {
        public string Description { get; set; } = "";
        public string Mode { get; set; } = SpecModes.Parametric;
        public string Units { get; set; } = "metric";
        public string Category { get; set; } = "Auto";
        public List<AiImage> References { get; set; } = new List<AiImage>();
        public string Model { get; set; }
        /// <summary>The user's own approved families closest to this request (from ExampleLibrary), best first.</summary>
        public List<FamilyForge.Core.Settings.SavedExample> OwnExamples { get; set; } = new List<FamilyForge.Core.Settings.SavedExample>();
        /// <summary>Edit existing .rfa: the open family's parameters, planes and types, merged into the AI's additions before checking.</summary>
        public FamilySpec BaseSpec { get; set; }
    }

    public class GenerationResult
    {
        public FamilySpec Spec { get; set; }
        public ValidationResult Validation { get; set; }
        public CheckReport Checks { get; set; }
        public int Attempts { get; set; }
        public TimeSpan Elapsed { get; set; }
        public string RawReply { get; set; }
    }

    public class ReviewResult
    {
        [JsonProperty("score")] public double Score { get; set; }
        [JsonProperty("good")] public List<string> Good { get; set; } = new List<string>();
        [JsonProperty("issues")] public List<string> Issues { get; set; } = new List<string>();
        /// <summary>After a change request: did the change do what was asked? Null when not asked.</summary>
        [JsonProperty("requestMet", NullValueHandling = NullValueHandling.Ignore)] public bool? RequestMet { get; set; }
        [JsonProperty("requestNote", NullValueHandling = NullValueHandling.Ignore)] public string RequestNote { get; set; }
        /// <summary>How many renders were judged (3D, front, side…).</summary>
        [JsonProperty("views")] public int Views { get; set; }
    }

    /// <summary>prompt → AI → JSON → normalise/validate → bounded repair loop.</summary>
    public class FamilyGenerator
    {
        private readonly IAiProvider _ai;
        private readonly FirmStandards _standards;
        private readonly int _maxRepairs;
        private readonly TimeSpan _timeout;
        public event Action<string> Progress;

        public FamilyGenerator(IAiProvider ai, FirmStandards standards, int maxRepairs = 3, TimeSpan? timeout = null)
        {
            _ai = ai; _standards = standards ?? new FirmStandards(); _maxRepairs = Math.Max(0, maxRepairs);
            _timeout = timeout ?? TimeSpan.FromMinutes(10);
        }

        public Task<GenerationResult> GenerateAsync(GenerationRequest req, CancellationToken ct)
        {
            string system = Prompts.DesignSystem(req.Mode, req.Units, _standards.PromptSection());
            string user = Prompts.DesignUser(req.Description, req.Category, req.References.Count, Examples.For(req.Category, req.Mode),
                req.OwnExamples?.Select(e => (e.Name, e.Spec.ToString(Newtonsoft.Json.Formatting.None))).ToList());
            Action<FamilySpec> prepare = null;
            if (req.BaseSpec != null) prepare = spec => EditMerge.Merge(spec, req.BaseSpec);
            return RunLoopAsync(system, user, req.References, req.Mode, req.Model, "design", ct, prepare);
        }

        /// <summary>
        /// Before the one design attempt: the critical questions the request leaves open (usually none).
        /// Tidied like the spec's questions: at most 3, ids filled in, 2-4 distinct options, the best guess first in line.
        /// </summary>
        public async Task<List<QuestionSpec>> QuestionsAsync(string description, string category, List<AiImage> references, string model, CancellationToken ct)
        {
            Progress?.Invoke("Checking whether anything critical is unclear…");
            var req = new AiRequest
            {
                System = Prompts.QuestionsSystem,
                Prompt = Prompts.DesignUser(description, category, references?.Count ?? 0),
                Images = references ?? new List<AiImage>(), Model = model, Timeout = _timeout, MaxOutputTokens = 1500, Purpose = "questions",
            };
            AiResponse reply;
            try { reply = await _ai.CompleteAsync(req, ct).ConfigureAwait(false); }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                // Questions are a courtesy: if the call fails, design with best guesses.
                ActivityLog.Write("questions", _ai.Kind, model, TimeSpan.Zero, false, e.Message, req.System.Length + req.Prompt.Length, 0, req.Images.Count);
                return new List<QuestionSpec>();
            }
            ActivityLog.Write("questions", reply.Provider, reply.Model, reply.Elapsed, true, null, req.System.Length + req.Prompt.Length, reply.Text.Length, req.Images.Count);
            List<QuestionSpec> qs;
            try { qs = (JsonExtract.FirstObject(reply.Text)["questions"] as JArray)?.ToObject<List<QuestionSpec>>() ?? new List<QuestionSpec>(); }
            catch (Exception e) when (e is FormatException || e is JsonException) { return new List<QuestionSpec>(); }
            int n = 0;
            qs = qs.Where(q => q != null && !string.IsNullOrWhiteSpace(q.Question)).Take(3).ToList();
            foreach (var q in qs)
            {
                n++;
                if (string.IsNullOrWhiteSpace(q.Id)) q.Id = "q" + n;
                q.Question = q.Question.Trim();
                q.Options = (q.Options ?? new List<string>()).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct().Take(4).ToList();
                if (q.Assumed != null && !q.Options.Contains(q.Assumed.Trim())) q.Assumed = q.Options.FirstOrDefault();
            }
            return qs.Where(q => q.Options.Count >= 2).ToList();
        }

        /// <summary>
        /// Ready-made 2D symbols for this family (asked for by the user): 3-5 named options, each checked like a spec's
        /// symbols; options that fail are dropped. asWhat is lines | detail | annotation (annotation = printed size).
        /// </summary>
        public async Task<List<SavedSymbol>> SuggestSymbolsAsync(FamilySpec spec, string description, string asWhat, IEnumerable<string> avoid, string model, CancellationToken ct)
        {
            Progress?.Invoke("AI is drawing ready-made symbols…");
            var res = new SpecResolver(spec, spec.Types.FirstOrDefault());
            var boxes = spec.Solids.Where(s => !s.IsVoid).SelectMany(s => { try { return res.ResolveAll(s); } catch (FormatException) { return new List<ResolvedSolid>(); } }).ToList();
            double[] min = boxes.Count > 0 ? new[] { boxes.Min(b => b.Min[0]), boxes.Min(b => b.Min[1]) } : new[] { -250.0, -250 };
            double[] max = boxes.Count > 0 ? new[] { boxes.Max(b => b.Max[0]), boxes.Max(b => b.Max[1]) } : new[] { 250.0, 250 };
            var req = new AiRequest
            {
                System = Prompts.SymbolSuggestSystem,
                Prompt = Prompts.SymbolSuggestUser(Summary(spec), description, asWhat, min, max, avoid),
                Images = new List<AiImage>(), Model = model, Timeout = _timeout, MaxOutputTokens = 4000, Purpose = "symbols",
            };
            var reply = await _ai.CompleteAsync(req, ct).ConfigureAwait(false);
            ActivityLog.Write("symbols", reply.Provider, reply.Model, reply.Elapsed, true, null, req.System.Length + req.Prompt.Length, reply.Text.Length, 0);
            JArray options;
            try { options = JsonExtract.FirstObject(reply.Text)["options"] as JArray ?? new JArray(); }
            catch (Exception e) when (e is FormatException || e is JsonException) { throw new InvalidOperationException("The AI's symbols could not be read: " + e.Message); }
            var list = new List<SavedSymbol>();
            foreach (var o in options.OfType<JObject>().Take(6))
            {
                List<SymbolSpec> symbols;
                try { symbols = (o["symbols"] as JArray)?.ToObject<List<SymbolSpec>>(); } catch (JsonException) { continue; }
                if (symbols == null || symbols.Count == 0) continue;
                var test = spec.Clone();
                test.Symbols = symbols;
                test.PlanSymbol = new PlanSymbolSpec { Show = PlanSymbols.Only, As = asWhat };
                if (!SpecValidator.Validate(test).Ok) continue;   // a broken option is not shown
                list.Add(new SavedSymbol { Name = ((string)o["name"] ?? "Symbol").Trim(), As = test.PlanSymbol.As, Symbols = test.Symbols });
            }
            return list;
        }

        /// <summary>"Change with AI": edit an existing spec.</summary>
        public Task<GenerationResult> ChangeAsync(FamilySpec current, string request, IEnumerable<string> reviewNotes,
            List<AiImage> references, string units, string model, CancellationToken ct)
        {
            string system = Prompts.DesignSystem(current.Mode, units, _standards.PromptSection());
            string user = Prompts.Change(current.ToJson(), request, reviewNotes);
            return RunLoopAsync(system, user, references ?? new List<AiImage>(), current.Mode, model, "change", ct);
        }

        private async Task<GenerationResult> RunLoopAsync(string system, string user, List<AiImage> images, string mode, string model, string purpose, CancellationToken ct, Action<FamilySpec> prepare = null)
        {
            var sw = Stopwatch.StartNew();
            string prompt = user;
            List<string> lastErrors = null;
            for (int attempt = 1; attempt <= _maxRepairs + 1; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Progress?.Invoke(attempt == 1 ? "AI is designing the family…" : $"Repairing the spec (attempt {attempt}/{_maxRepairs + 1})…");
                var request = new AiRequest
                {
                    System = system, Prompt = prompt, Model = model, Timeout = _timeout, Purpose = purpose,
                    // Images only on the first call; repairs are about the JSON.
                    Images = attempt == 1 ? images : new List<AiImage>(),
                };
                AiResponse reply;
                try { reply = await _ai.CompleteAsync(request, ct).ConfigureAwait(false); }
                catch (Exception e) when (!(e is OperationCanceledException))
                {
                    ActivityLog.Write(purpose, _ai.Kind, model, sw.Elapsed, false, e.Message, system.Length + prompt.Length, 0, request.Images.Count);
                    throw;
                }
                ActivityLog.Write(purpose, reply.Provider, reply.Model, reply.Elapsed, true, $"attempt {attempt}", system.Length + prompt.Length, reply.Text.Length, request.Images.Count);

                FamilySpec spec = null;
                string json = reply.Text;
                try
                {
                    JObject obj = JsonExtract.FirstObject(reply.Text);
                    json = obj.ToString(Formatting.Indented);
                    spec = obj.ToObject<FamilySpec>();
                    prepare?.Invoke(spec);
                }
                catch (Exception e) when (e is FormatException || e is JsonException)
                {
                    lastErrors = new List<string> { "The reply was not valid JSON: " + e.Message };
                }

                if (spec != null)
                {
                    var v = SpecValidator.Validate(spec, mode);
                    // FamilyForge makes 3D families; 2D goes in as a plan symbol (familyKind is only for the nested detail component).
                    if (spec.FamilyKind != null)
                        v.Errors.Add("Leave out 'familyKind' and make a 3D family; draw any 2D symbol with 'symbols' and 'planSymbol'.");
                    if (v.Ok)
                    {
                        return new GenerationResult
                        {
                            Spec = spec, Validation = v, Checks = SpecChecks.Run(spec, v),
                            Attempts = attempt, Elapsed = sw.Elapsed, RawReply = reply.Text,
                        };
                    }
                    lastErrors = v.Errors;
                }
                prompt = Prompts.Repair(json.Length > 60000 ? json.Substring(0, 60000) : json, lastErrors);
            }
            throw new AiException("The AI could not produce a valid family spec:\n" + string.Join("\n", (lastErrors ?? new List<string>()).Take(12).Select(e => "• " + e)));
        }

        /// <summary>
        /// Visual review: references + renders of the family (3D, front, side) → score and actionable issues.
        /// After a change request, also checks that the change did what was asked.
        /// </summary>
        public async Task<ReviewResult> ReviewAsync(FamilySpec spec, string description, List<AiImage> references, List<AiImage> renders, string model,
            CancellationToken ct, string changeRequest = null, ChangeSummary changes = null, List<string> renderCaptions = null)
        {
            Progress?.Invoke("AI is reviewing the result…");
            renders = (renders ?? new List<AiImage>()).Where(r => r != null).ToList();
            var images = new List<AiImage>(references ?? new List<AiImage>());
            images.AddRange(renders);
            var req = new AiRequest
            {
                System = Prompts.ReviewSystem,
                Prompt = Prompts.ReviewUser(description, Summary(spec), renders.Count, changeRequest, changes?.ToText(), renderCaptions),
                Images = images, Model = model, Timeout = _timeout, MaxOutputTokens = 4000, Purpose = "review",
            };
            var reply = await _ai.CompleteAsync(req, ct).ConfigureAwait(false);
            ActivityLog.Write("review", reply.Provider, reply.Model, reply.Elapsed, true, null, req.System.Length + req.Prompt.Length, reply.Text.Length, images.Count);
            ReviewResult result;
            try { result = JsonExtract.FirstObject(reply.Text).ToObject<ReviewResult>() ?? new ReviewResult(); }
            catch (Exception e) when (e is FormatException || e is JsonException)
            {
                result = new ReviewResult { Issues = new List<string> { "The review could not be read: " + e.Message } };
            }
            result.Good = result.Good ?? new List<string>();
            result.Issues = result.Issues ?? new List<string>();
            if (string.IsNullOrWhiteSpace(changeRequest)) { result.RequestMet = null; result.RequestNote = null; }
            result.Views = renders.Count;
            return result;
        }

        public static string Summary(FamilySpec s)
        {
            var checks = SpecChecks.Run(s);
            var sz = checks.OverallSize ?? new double[3];
            return $"{s.Name} ({s.Category}, {s.Mode}); overall {sz[0]} x {sz[1]} x {sz[2]} mm; " +
                   $"{s.Solids.Count} solids; parameters: {string.Join(", ", s.Parameters.Select(p => p.Name))}; " +
                   $"materials: {string.Join(", ", s.Materials.Select(m => $"{m.Name} {m.Color}"))}; " +
                   $"types: {string.Join(", ", s.Types.Select(t => t.Name))}.";
        }
    }
}

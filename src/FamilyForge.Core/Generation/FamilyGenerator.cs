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
        /// <summary>True when a user-supplied Types from Excel table will populate family types after generation.</summary>
        public bool HasTypeTable { get; set; }
        public string ParameterControl { get; set; }
        public List<string> MainParameters { get; set; }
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
            var own = req.OwnExamples?.Take(1).Select(e => (e.Name, e.Spec.ToString(Formatting.None))).ToList();
            string user = req.BaseSpec != null
                ? Prompts.DesignUser(req.Description, null, req.References.Count)
                : Prompts.DesignUser(req.Description, req.Category, req.References.Count,
                    own?.Count > 0 ? null : Examples.For(req.Category, req.Mode, req.Description), own);
            Action<FamilySpec> prepare = spec =>
            {
                if (req.BaseSpec != null) EditMerge.Merge(spec, req.BaseSpec);
                if (req.HasTypeTable) spec.HasTypeTable = true;
                if (req.BaseSpec == null && req.Mode == SpecModes.Parametric && req.ParameterControl != null)
                {
                    spec.ParameterControl = req.ParameterControl == "all" ? "all" : "main";
                    spec.MainParameters = req.MainParameters?.ToList();
                }
                SpecValidator.ApplyModeParameterRules(spec, preserveTypes: spec.HasTypeTable);
            };
            Action<FamilySpec, ValidationResult> check = req.BaseSpec == null
                ? (Action<FamilySpec, ValidationResult>)((spec, validation) => validation.Errors.AddRange(HardwareNesting.Check(spec)))
                : null;
            if (req.BaseSpec == null && req.Mode == SpecModes.Parametric && req.ParameterControl != null)
                check = (spec, validation) =>
                {
                    validation.Errors.AddRange(HardwareNesting.Check(spec));
                    ParametricDesign.SetControl(spec, req.ParameterControl, req.MainParameters);
                    foreach (var name in req.MainParameters ?? new List<string>())
                        if (!ParametricDesign.MainInputs(spec).Contains(name, StringComparer.OrdinalIgnoreCase))
                            validation.Errors.Add($"Keep the user's selected main parameter '{name}' as an independent size input.");
                    validation.Errors.AddRange(ParametricDesign.Check(spec));
                };
            return RunLoopAsync(system, user, req.References, req.Mode, req.Model, "design", ct, prepare, check,
                preserveContext: check != null);
        }

        /// <summary>
        /// Before the one design attempt: the critical questions the request leaves open (plus parameter control in Parametric 'ask' mode).
        /// Tidied like the spec's questions: at most 3, ids filled in, distinct options, best guesses preselected.
        /// </summary>
        public async Task<List<QuestionSpec>> QuestionsAsync(string description, string category, List<AiImage> references, string model, CancellationToken ct,
            string mode = null, string paramScope = null)
        {
            Progress?.Invoke(mode == SpecModes.Parametric && (string.IsNullOrEmpty(paramScope) || paramScope == "ask")
                ? "Checking parametric options and any critical questions…"
                : "Checking whether anything critical is unclear…");
            var req = new AiRequest
            {
                System = Prompts.BuildQuestionsSystem(mode, paramScope),
                Prompt = Prompts.DesignUser(description, category, references?.Count ?? 0),
                Images = references ?? new List<AiImage>(), Model = model, Timeout = _timeout, MaxOutputTokens = 1800, Purpose = "questions",
            };
            AiResponse reply;
            try { reply = await _ai.CompleteAsync(req, ct).ConfigureAwait(false); }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                // Questions are a courtesy: if the call fails, design with best guesses.
                ActivityLog.Write("questions", _ai.Kind, model, TimeSpan.Zero, false, e.Message, req.System.Length + req.Prompt.Length, 0, req.Images.Count);
                return FallbackParametricQuestions(mode, paramScope);
            }
            ActivityLog.Write("questions", reply.Provider, reply.Model, reply.Elapsed, true, null, req.System.Length + req.Prompt.Length, reply.Text.Length, req.Images.Count);
            List<QuestionSpec> qs;
            try { qs = (JsonExtract.FirstObject(reply.Text)["questions"] as JArray)?.ToObject<List<QuestionSpec>>() ?? new List<QuestionSpec>(); }
            catch (Exception e) when (e is FormatException || e is JsonException) { return FallbackParametricQuestions(mode, paramScope); }
            int n = 0;
            qs = qs.Where(q => q != null && !string.IsNullOrWhiteSpace(q.Question)).Take(3).ToList();
            foreach (var q in qs)
            {
                n++;
                if (string.IsNullOrWhiteSpace(q.Id)) q.Id = "q" + n;
                q.Question = q.Question.Trim();
                int cap = q.Multi || q.Id == "param_scope" ? 10 : 4;
                if (q.Id == "param_scope") q.Multi = true;
                q.Options = (q.Options ?? new List<string>()).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct().Take(cap).ToList();
                if (q.Multi)
                {
                    if (!q.Options.Any(o => string.Equals(o, Prompts.AllManualOption, StringComparison.OrdinalIgnoreCase)))
                        q.Options.Insert(0, Prompts.AllManualOption);
                    q.AssumedList = (q.AssumedList ?? new List<string>())
                        .Where(a => !string.IsNullOrWhiteSpace(a))
                        .Select(a => a.Trim())
                        .Where(a => q.Options.Contains(a) && !string.Equals(a, Prompts.AllManualOption, StringComparison.OrdinalIgnoreCase))
                        .Distinct().ToList();
                    if (q.AssumedList.Count == 0)
                        q.AssumedList = q.Options.Where(o => !string.Equals(o, Prompts.AllManualOption, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
                }
                else if (q.Assumed != null && !q.Options.Contains(q.Assumed.Trim())) q.Assumed = q.Options.FirstOrDefault();
            }
            var valid = qs.Where(q => q.Options.Count >= 2).ToList();
            if (valid.Count == 0) return FallbackParametricQuestions(mode, paramScope);
            return valid;
        }

        private static List<QuestionSpec> FallbackParametricQuestions(string mode, string paramScope)
        {
            if (mode != SpecModes.Parametric || (!string.IsNullOrEmpty(paramScope) && paramScope != "ask"))
                return new List<QuestionSpec>();
            return new List<QuestionSpec>
            {
                new QuestionSpec
                {
                    Id = "param_scope",
                    Multi = true,
                    Question = "Which parameters should be main for Parametric mode, or should all parameters be manually adjustable?",
                    Options = new List<string> { Prompts.AllManualOption, "Width", "Depth", "Height" },
                    AssumedList = new List<string> { "Width", "Depth", "Height" },
                }
            };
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
            List<AiImage> references, string units, string model, CancellationToken ct, bool verifySpec = false)
        {
            string system = Prompts.DesignSystem(current.Mode, units, _standards.PromptSection());
            string user = Prompts.Change(current.ToJson(), request, reviewNotes, verifySpec);
            Action<FamilySpec> prepare = s =>
            {
                if (current.EditExisting) s.EditExisting = true;
                if (current.HasTypeTable) s.HasTypeTable = true;
                s.ParameterControl = current.ParameterControl;
                s.MainParameters = current.MainParameters?.ToList();
                SpecValidator.ApplyModeParameterRules(s, preserveTypes: s.HasTypeTable);
            };
            return RunLoopAsync(system, user, references ?? new List<AiImage>(), current.Mode, model, "change", ct, prepare,
                (s, validation) =>
                {
                    validation.Errors.AddRange(HardwareNesting.Check(s));
                    if (!s.EditExisting && s.ParameterControl != null) validation.Errors.AddRange(ParametricDesign.Check(s));
                }, preserveContext: true);
        }

        /// <summary>Repair native flex failures while protecting every existing physical part and size definition.</summary>
        public Task<GenerationResult> RepairFlexAsync(FamilySpec current, IEnumerable<string> diagnostics,
            List<AiImage> references, string units, string model, CancellationToken ct)
        {
            var main = ParametricDesign.MainInputs(current);
            string system = Prompts.DesignSystem(current.Mode, units, _standards.PromptSection()) + Prompts.FlexRepairRules;
            string original = current.ToJson(false);
            string user = Prompts.Change(original, "Repair all reported flex failures and connect every part to the main size controls: " +
                string.Join(", ", main) + ". Preserve the reference appearance and all size chart values.", diagnostics, verifySpec: true);
            return RunLoopAsync(system, user, references ?? new List<AiImage>(), current.Mode, model, "flex-repair", ct,
                s =>
                {
                    s.EditExisting = current.EditExisting;
                    s.HasTypeTable = current.HasTypeTable;
                    s.ParameterControl = current.ParameterControl ?? "main";
                    s.MainParameters = main.ToList();
                    SpecValidator.ApplyModeParameterRules(s, preserveTypes: true);
                },
                (s, validation) =>
                {
                    validation.Errors.AddRange(FlexRepairGuard.Check(current, s));
                    validation.Errors.AddRange(HardwareNesting.Check(s));
                    validation.Errors.AddRange(ParametricDesign.Check(s));
                }, preserveContext: true);
        }
        public async Task<(FamilySpec Spec, List<string> Changed, string Note, bool RequiresReview)> RefinePartsAsync(FamilySpec current,
            List<PartSelection> parts, string instruction, string units, string model, CancellationToken ct)
        {
            PartRefinement.CheckSelection(current, parts);
            Progress?.Invoke("AI is refining the selected geometry…");
            var request = new AiRequest
            {
                System = Prompts.DesignSystem(current.Mode, units, _standards.PromptSection()) + @"

PART REFINEMENT RESPONSE FORMAT
For this request, return one JSON object with an ""edits"" array, an optional ""parameterEdits"" array, and an optional ""note"".
Each edit has ""id"", optional ""nestedId"" (only for a nested component), and EITHER:
- ""solid"" (the complete replacement SolidSpec with the same id), OR
- ""remove"": true (when the user asks to remove or delete that selected part; omit ""solid"").
You may edit and/or remove one or multiple selected solids in the same ""edits"" array. Keep at least one non-void solid in the family.
Edit or remove only selected solids. Read the complete spec to understand the geometry, formulas and existing parameter names.
Prefer changing selected solid expressions. If a shared parent parameter value must change, include it in ""parameterEdits"" as {""name"": ""Existing Parameter"", ""value"": 25}, optionally with ""type"" naming an existing family type. Only propose changes to existing editable numeric or Yes/No values. Note which other parts may be affected.
If the request needs other changes outside the selection, explain the dependency in note and leave the edit arrays empty.",
                Prompt = "Selected solids:\n" + JsonConvert.SerializeObject(parts) +
                    "\n\nRequested change:\n" + instruction + "\n\nCurrent family spec:\n" + current.ToJson(indented: false),
                Model = model, Timeout = _timeout, Purpose = "part-refine",
            };
            var reply = await _ai.CompleteAsync(request, ct).ConfigureAwait(false);
            ActivityLog.Write(request.Purpose, reply.Provider, reply.Model, reply.Elapsed, true, null,
                request.System.Length + request.Prompt.Length, reply.Text.Length, 0);
            var response = JsonExtract.FirstObject(reply.Text);
            if (!(response["edits"] is JArray edits)) throw new AiException("The AI did not return a part edit list.");
            if (response["parameterEdits"] != null && !(response["parameterEdits"] is JArray))
                throw new AiException("The AI did not return a valid shared parameter edit list.");
            var revised = PartRefinement.Apply(current, parts, edits.ToObject<List<PartEdit>>(), out var changed);
            var shared = PartRefinement.ApplyParameterEdits(revised, response["parameterEdits"] as JArray);
            var check = SpecValidator.Validate(revised, current.Mode, recoverNestedLinks: true);
            if (!check.Ok)
                throw new AiException("The proposed part edits failed validation:\n" + string.Join("\n", check.Errors.Take(8)));
            bool review = shared.Count > 0;
            if (!review && changed.Count > 0)
            {
                var baseline = current.Clone();
                SpecValidator.Validate(baseline, current.Mode);
                review = PartRefinement.HasChangesOutsideSelection(baseline, revised, parts);
                if (review) shared.Add("Validation also changed family settings outside the selection.");
            }
            changed.InsertRange(0, shared);
            return (revised, changed, response.Value<string>("note"), review);
        }

        private async Task<GenerationResult> RunLoopAsync(string system, string user, List<AiImage> images, string mode, string model, string purpose, CancellationToken ct, Action<FamilySpec> prepare = null, Action<FamilySpec, ValidationResult> check = null, bool preserveContext = false)
        {
            var sw = Stopwatch.StartNew();
            string prompt = user;
            List<string> lastErrors = null;
            JObject draft = null;
            for (int attempt = 1; attempt <= _maxRepairs + 1; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Progress?.Invoke(attempt == 1 ? "AI is designing the family…" : $"Repairing the spec (attempt {attempt}/{_maxRepairs + 1})…");
                var request = new AiRequest
                {
                    System = system, Prompt = prompt, Model = model, Timeout = _timeout, Purpose = purpose,
                    // Images only on the first call; repairs are about the JSON.
                    Images = attempt == 1 || preserveContext ? images : new List<AiImage>(),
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
                    if (attempt > 1 && obj.TryGetValue("repair", out var edits))
                    {
                        if (draft == null) throw new FormatException("A repair patch needs an existing JSON draft.");
                        obj = SpecRepair.Apply(draft, edits);
                    }
                    draft = obj;
                    spec = draft.ToObject<FamilySpec>();
                    prepare?.Invoke(spec);
                }
                catch (Exception e) when (e is FormatException || e is JsonException)
                {
                    lastErrors = new List<string> { "The reply could not be read as a family or repair: " + e.Message };
                }

                if (spec != null)
                {
                    var validationClock = Stopwatch.StartNew();
                    int declaredPlanes = spec.Planes?.Count ?? 0;
                    var v = SpecValidator.Validate(spec, mode, recoverNestedLinks: true);
                    if (draft != null && spec.Planes.Count > declaredPlanes)
                        draft["planes"] = JArray.FromObject(spec.Planes);
                    if (draft != null && v.Fixes.Any(fix => fix.StartsWith("Nested '", StringComparison.Ordinal)))
                    {
                        // Retain recovered associations when a later AI repair fixes an unrelated field.
                        draft["parameters"] = JArray.FromObject(spec.Parameters);
                        draft["nested"] = JArray.FromObject(spec.Nested);
                    }
                    // FamilyForge makes 3D families; 2D goes in as a plan symbol (familyKind is only for the nested detail component).
                    if (spec.FamilyKind != null)
                        v.Errors.Add("Leave out 'familyKind' and make a 3D family; draw any 2D symbol with 'symbols' and 'planSymbol'.");
                    if (v.Ok) check?.Invoke(spec, v);
                    string validationNote = $"attempt {attempt}; {v.Errors.Count} errors";
                    if (!v.Ok)
                    {
                        string diagnostic = v.Errors.FirstOrDefault(e => e.Contains("formula of '")) ?? v.Errors.First();
                        validationNote += "; " + diagnostic.Substring(0, Math.Min(diagnostic.Length, 500));
                    }
                    ActivityLog.Write(purpose + "-validation", reply.Provider, reply.Model, validationClock.Elapsed,
                        v.Ok, validationNote, 0, 0, 0);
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
                if (draft != null) json = draft.ToString(Formatting.None);
                bool patchable = draft != null && json.Length <= 60000;
                prompt = Prompts.Repair(json.Length > 60000 ? json.Substring(0, 60000) : json, lastErrors, patchable);
                if (preserveContext) prompt += "\n\nOriginal protected design and repair request:\n" + user;
            }
            throw new AiException("The AI could not produce a valid family spec:\n" + string.Join("\n", (lastErrors ?? new List<string>()).Take(12).Select(e => "• " + e)));
        }

        public Task<ReviewResult> ReviewSpecAsync(FamilySpec spec, string description, IEnumerable<string> diagnostics,
            List<AiImage> references, string model, CancellationToken ct)
        {
            Progress?.Invoke("AI is checking the current JSON spec…");
            return RunReviewAsync(new AiRequest
            {
                System = Prompts.SpecReviewSystem,
                Prompt = Prompts.SpecReviewUser(spec.ToJson(indented: false), description, diagnostics),
                Images = references ?? new List<AiImage>(), Model = model, Timeout = _timeout,
                MaxOutputTokens = 4000, Purpose = "spec-review",
            }, ct);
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
            var result = await RunReviewAsync(req, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(changeRequest)) { result.RequestMet = null; result.RequestNote = null; }
            result.Views = renders.Count;
            return result;
        }

        private async Task<ReviewResult> RunReviewAsync(AiRequest req, CancellationToken ct)
        {
            var reply = await _ai.CompleteAsync(req, ct).ConfigureAwait(false);
            ActivityLog.Write(req.Purpose, reply.Provider, reply.Model, reply.Elapsed, true, null, req.System.Length + req.Prompt.Length, reply.Text.Length, req.Images.Count);
            ReviewResult result;
            try { result = JsonExtract.FirstObject(reply.Text).ToObject<ReviewResult>() ?? new ReviewResult(); }
            catch (Exception e) when (e is FormatException || e is JsonException)
            {
                result = new ReviewResult { Issues = new List<string> { "The review could not be read: " + e.Message } };
            }
            result.Good = result.Good ?? new List<string>();
            result.Issues = result.Issues ?? new List<string>();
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


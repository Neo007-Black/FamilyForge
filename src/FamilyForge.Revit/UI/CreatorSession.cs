using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Document = Autodesk.Revit.DB.Document;
using XYZ = Autodesk.Revit.DB.XYZ;
using Autodesk.Revit.UI;
using FamilyForge.Core.AI;
using FamilyForge.Core.Generation;
using FamilyForge.Core.Settings;
using FamilyForge.Core.Spec;
using FamilyForge.Core.Standards;
using FamilyForge.Revit.RevitOps;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.UI
{
    /// <summary>
    /// One Family Creator window's state and workflow:
    /// Describe → AI spec → validate and preview → refine or update → create in Revit.
    /// Runs on the WPF (Revit UI) thread; AI work is awaited, Revit work goes through the dispatcher.
    /// </summary>
    public sealed class CreatorSession : IDisposable
    {
        private readonly UIApplication _uiapp;
        private readonly FamilyCreatorWindow _window;
        private readonly Action<string> _post;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JToken>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<JToken>>();
        private CancellationTokenSource _cts;
        private readonly HashSet<string> _pickedTemplates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _installedTemplates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _templateInventoryRequest;
        private const int MaxCachedTemplateReviews = 12;
        private readonly Dictionary<string, TemplateReview> _templateReviews = new Dictionary<string, TemplateReview>(StringComparer.Ordinal);
        private CancellationTokenSource _templateInspection;
        private string _templateInspectionId;
        private TemplateReview _reviewedTemplate;
        private string _reviewToken;
        private readonly Stopwatch _clock = new Stopwatch();
        /// <summary>Edit existing .rfa: the open family being added to (its title and file), or null for a new family.</summary>
        private string _editTitle, _editPath;

        // Current draft
        private Draft _current;
        private (string Id, string Original, FamilySpec Spec, string Request, List<string> Changes) _partProposal;
        private readonly Stack<Draft> _history = new Stack<Draft>();
        private string _previewRevision;
        private string _description = "", _units = "metric", _mode = SpecModes.Parametric, _category = "Auto";
        private readonly HistoryStore _historyStore = new HistoryStore();
        private bool _simplifiedPlan;
        private List<AiImage> _references = new List<AiImage>();
        /// <summary>Images of the 2D plan symbol (a drawing or the user's sketch), kept apart from the 3D references.</summary>
        private List<AiImage> _symbolRefs = new List<AiImage>();
        private string _lastError = "";

        private sealed class Draft
        {
            public FamilySpec Spec;
            public ValidationResult Validation;
            public CheckReport Checks;
            public BuildReport Build;
            public HistoryEntry Saved;
            public ReviewResult Review;
            public int Attempts;
            public ChangeSummary Changes;   // what the last update or refine changed
            public string ChangeRequest;    // the user's words for that change
        }

        private sealed class TemplateReview
        {
            public string Key;
            public string ResolvedPath;
            public string Revision;
            public string Error;
            public double[] OriginMm;
            public JObject Result;
        }

        public CreatorSession(UIApplication uiapp, FamilyCreatorWindow window, Action<string> post)
        {
            _uiapp = uiapp; _window = window; _post = post;
        }

        public void Dispose()
        {
            _cts?.Cancel();
            CancelTemplateInspection();
        }

        // ------------------------------------------------------------------ messaging

        private void Send(string type, object payload = null)
        {
            var o = payload == null ? new JObject() : JObject.FromObject(payload);
            o["type"] = type;
            _post(o.ToString(Formatting.None));
        }

        private void Step(string text, string state = "run") =>
            Send("progress", new { text, state, seconds = Math.Round(_clock.Elapsed.TotalSeconds) });

        public async void OnMessage(string json)
        {
            JObject m;
            try { m = JObject.Parse(json); } catch { return; }
            string type = (string)m["type"];
            try
            {
                switch (type)
                {
                    case "ready": SendInit(); break;
                    case "generate": await RunAsync(() => GenerateAsync(m)); break;
                    case "update": await RunAsync(() => UpdateAsync(m)); break;
                    case "refine": await RunAsync(() => RefineAsync()); break;
                    case "editExisting": await RunAsync(() => EditExistingAsync(m)); break;
                    case "analyzeExisting": await RunAsync(() => AnalyzeExistingAsync((bool?)m["auto"] ?? false)); break;
                    case "pickRfa": await RunAsync(() => PickRfaAsync()); break;
                    case "refineFix": await RunAsync(() => RefineFixAsync(m)); break;
                    case "fixFlex": await RunAsync(() => FixFlexAsync()); break;
                    case "refineParts": await RunAsync(() => RefinePartsAsync(m)); break;
                    case "applyPartRefinement": ApplyPartRefinement((string)m["id"]); break;
                    case "discardPartRefinement": if (_partProposal.Id == (string)m["id"]) _partProposal = default; break;
                    case "create": await RunAsync(() => CreateAsync(m)); break;
                    case "previous": Previous(); break;
                    case "stop": _cts?.Cancel(); Step("Stopping…"); break;
                    case "renameParam": Rename(m, param: true); break;
                    case "renameMaterial": Rename(m, param: false); break;
                    case "saveSettings": SaveSettings(m["settings"] as JObject); break;
                    case "checkProvider": await CheckProviderAsync(); break;
                    case "browseFolder": BrowseFolder((string)m["target"], (string)m["current"]); break;
                    case "openInBrowser": OpenInBrowser((string)m["typeName"]); break;
                    case "openActivity": OpenFile(ActivityLog.FilePath); break;
                    case "newWindow": _window.OpenAnother(); break;
                    case "fullscreen": _window.ToggleFullScreen(m["on"] == null ? (bool?)null : (bool)m["on"]); break;
                    case "loadSpec": LoadSpec((string)m["json"], (string)m["description"]); break;
                    case "exportSpec": ExportSpec(); break;
                    case "openFamily": await OpenFamilyAsync(); break;
                    case "setParam": SetParam(m); break;
                    case "symbol": await RunAsync(() => SymbolAsync(m)); break;
                    case "saveSymbol": await RunAsync(() => SaveSymbolAsync((string)m["name"])); break;
                    case "suggestSymbols": await RunAsync(() => SuggestSymbolsAsync(m)); break;
                    case "listModels": await ListModelsAsync((string)m["provider"]); break;
                    case "templateInfo": await TemplateInfoAsync(); break;
                    case "inspectTemplateMetadata": await InspectTemplateMetadataAsync(m); break;
                    case "cancelTemplateInspection":
                        if ((string)m["requestId"] == _templateInspectionId) CancelTemplateInspection();
                        break;
                    case "browseTemplate": BrowseTemplate(); break;
                    case "openHistory": OpenHistory((string)m["id"]); break;
                    case "deleteHistory": _historyStore.Delete((string)m["id"] ?? ""); SendHistory(); break;
                    case "learn": Learn((string)m["name"], (string)m["revision"]); break;
                    case "openUrl": OpenUrl((string)m["url"]); break;
                    case "skipUpdate": { var st = AppSettings.Load(); st.SkipUpdateVersion = (string)m["version"] ?? ""; st.Save(); } break;
                    case "examples": SendExamples(); break;
                    case "deleteExample": ExampleLibrary.Delete((string)m["name"]); SendExamples(); break;
                    case "requestEmailCode": await RequestEmailCodeAsync((string)m["email"]); break;
                    case "verifyEmailCode": await VerifyEmailCodeAsync((string)m["email"], (string)m["code"]); break;
                    case "checkEmailAccess": await RefreshAccessAsync(showToast: true); break;
                    case "signOutEmail": await SignOutEmailAsync(); break;
                    case "reportIssue": await ReportIssueAsync(m); break;
                    case "snapshot":
                        if (_pending.TryRemove((string)m["id"] ?? "", out var tcs)) tcs.TrySetResult(m["dataUrls"] ?? m["dataUrl"]);
                        break;
                }
            }
            catch (Exception e) { _lastError = $"{e.GetType().Name}: {e.Message}"; Send("error", new { message = e.Message }); }
        }

        private async Task RunAsync(Func<Task> work)
        {
            if (_cts != null) { Send("toast", new { message = "Already working — wait or press Stop." }); return; }
            _cts = new CancellationTokenSource();
            _clock.Restart();
            Send("busy", new { busy = true });
            try { await work(); }
            catch (OperationCanceledException) { Step("Stopped. The last good version is kept.", "error"); }
            catch (Exception e)
            {
                _lastError = $"{e.GetType().Name}: {e.Message}";
                Step(e.Message, "error");
                Send("error", new { message = e.Message });
            }
            finally
            {
                _cts.Dispose(); _cts = null;
                Send("busy", new { busy = false });
                SendState();
            }
        }

        // ------------------------------------------------------------------ init and settings

        private static string AppVersionDisplay()
        {
            var asm = typeof(CreatorSession).Assembly;
            var info = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(asm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            string raw = info?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                int plus = raw.IndexOf('+');
                return plus > 0 ? raw.Substring(0, plus) : raw;
            }
            return asm.GetName().Version.ToString(3);
        }

        private void SendInit()
        {
            var s = AppSettings.Load();
            Send("init", new
            {
                version = AppVersionDisplay(),
                revit = _uiapp.Application.VersionNumber,
                categories = new[] { "Auto" }.Concat(Prompts.Categories),
                settings = SettingsView(s),
                access = EmailAccess.GetStatus(s),
            });
            SendState();
            SendHistory();
            if (_current != null) SendResult(_current);
            _ = CheckForUpdateAsync();
            _ = RefreshAccessAsync(showToast: false);
        }

        private async Task RequestEmailCodeAsync(string email)
        {
            var s = AppSettings.Load();
            var st = await EmailAccess.RequestCodeAsync(s, email, CancellationToken.None);
            Send("emailCodeSent", new { email = st.Email, message = st.Message });
        }

        private async Task VerifyEmailCodeAsync(string email, string code)
        {
            var s = AppSettings.Load();
            var st = await EmailAccess.VerifyCodeAsync(s, email, code, CancellationToken.None);
            Send("accessStatus", st);
            Send("toast", new { message = $"Signed in as {st.Email}" });
        }

        private async Task RefreshAccessAsync(bool showToast)
        {
            var s = AppSettings.Load();
            var st = await EmailAccess.RefreshCheckAsync(s, CancellationToken.None);
            Send("accessStatus", st);
            if (showToast) Send("toast", new { message = st.SignedIn ? $"Access verified ({st.Email})" : st.Message });
        }

        private async Task SignOutEmailAsync()
        {
            var s = AppSettings.Load();
            await EmailAccess.SignOutAsync(s, CancellationToken.None);
            Send("accessStatus", EmailAccess.GetStatus(s));
            Send("toast", new { message = "Signed out." });
        }

        private async Task ReportIssueAsync(JObject m)
        {
            try
            {
                var s = AppSettings.Load();
                string appVer = AppVersionDisplay();
                string revitVer = _uiapp?.Application?.VersionNumber ?? "";
                string userNote = ((string)m["userNote"] ?? "").Trim();
                string errorSummary = ((string)m["errorSummary"] ?? "").Trim();
                bool includeSpec = (bool?)m["includeSpec"] ?? true;

                if (string.IsNullOrWhiteSpace(errorSummary))
                {
                    if (_current?.Build?.Errors != null && _current.Build.Errors.Count > 0)
                        errorSummary = string.Join("\n", _current.Build.Errors);
                    else if (!string.IsNullOrWhiteSpace(_lastError))
                        errorSummary = _lastError;
                }

                var diag = new StringBuilder();
                diag.AppendLine($"App: FamilyForge {appVer} | Revit: {revitVer} | OS: {Environment.OSVersion}");
                diag.AppendLine($"Provider: {s.Provider} | Model: {s.Model} | Mode: {_mode} | Category: {_category} | Units: {_units}");
                if (!string.IsNullOrWhiteSpace(_editTitle))
                    diag.AppendLine($"Editing RFA: {_editTitle}");
                if (!string.IsNullOrWhiteSpace(_lastError) && !string.Equals(_lastError, errorSummary, StringComparison.Ordinal))
                    diag.AppendLine($"Last Exception: {_lastError}");

                if (_current != null)
                {
                    diag.AppendLine($"Draft: Name={_current.Spec?.Name}, Category={_current.Spec?.Category}, Template={_current.Spec?.TemplateKind}, Solids={_current.Spec?.Solids?.Count ?? 0}");
                    if (_current.Validation != null && _current.Validation.Errors.Count > 0)
                        diag.AppendLine("Validation Errors:\n- " + string.Join("\n- ", _current.Validation.Errors));
                    if (_current.Checks != null && _current.Checks.Notes.Count > 0)
                        diag.AppendLine("Check Notes:\n- " + string.Join("\n- ", _current.Checks.Notes));
                    if (_current.Build != null)
                    {
                        diag.AppendLine($"Build: Ok={_current.Build.Ok}, Forms={_current.Build.FormCount}, Template={_current.Build.Template}");
                        if (_current.Build.Errors.Count > 0)
                            diag.AppendLine("Build Errors:\n- " + string.Join("\n- ", _current.Build.Errors));
                        if (_current.Build.Warnings.Count > 0)
                            diag.AppendLine("Build Warnings:\n- " + string.Join("\n- ", _current.Build.Warnings));
                    }
                }

                var stepsArr = m["recentSteps"] as JArray;
                if (stepsArr != null && stepsArr.Count > 0)
                {
                    diag.AppendLine("\nRecent UI Steps:");
                    foreach (var stepItem in stepsArr)
                        diag.AppendLine("  " + (string)stepItem);
                }

                try
                {
                    if (File.Exists(ActivityLog.FilePath))
                    {
                        var tail = File.ReadAllLines(ActivityLog.FilePath)
                            .Where(l => !string.IsNullOrWhiteSpace(l))
                            .Reverse()
                            .Take(15)
                            .Reverse()
                            .ToList();
                        if (tail.Count > 0)
                        {
                            diag.AppendLine("\nRecent AI Activity Log:");
                            foreach (var line in tail) diag.AppendLine("  " + line);
                        }
                    }
                }
                catch { /* log read is best effort */ }

                if (includeSpec && _current?.Spec != null)
                {
                    string specJson = _current.Spec.ToJson();
                    if (specJson.Length > 20000) specJson = specJson.Substring(0, 20000) + "\n... [SPEC_TRUNCATED]";
                    diag.AppendLine("\nCurrent Family Spec JSON:");
                    diag.AppendLine(specJson);
                }

                if (string.IsNullOrWhiteSpace(errorSummary) && string.IsNullOrWhiteSpace(userNote))
                    errorSummary = "Manual user report";

                var report = new IssueReport
                {
                    AppVersion = appVer,
                    RevitVersion = revitVer,
                    Provider = s.Provider.ToString(),
                    Model = s.Model ?? "",
                    ErrorSummary = EmailAccess.SanitizeDiagnostics(errorSummary),
                    UserNote = EmailAccess.SanitizeDiagnostics(userNote),
                    Diagnostics = EmailAccess.SanitizeDiagnostics(diag.ToString()),
                };

                string msg = await EmailAccess.SendIssueReportAsync(s, report, CancellationToken.None);
                Send("issueReportResult", new { ok = true, message = msg });
            }
            catch (Exception ex)
            {
                Send("issueReportResult", new { ok = false, message = ex.Message });
            }
        }

        /// <summary>Once a day: is a newer FamilyForge on GitHub Releases? Shows a banner; quiet on any problem.</summary>
        private async Task CheckForUpdateAsync()
        {
            try
            {
                var s = AppSettings.Load();
                string current = typeof(CreatorSession).Assembly.GetName().Version.ToString(3);
                var r = await UpdateCheck.NewerAsync(current, s);
                var fresh = AppSettings.Load(); fresh.LastUpdateCheck = s.LastUpdateCheck; fresh.Save();
                if (r != null) Send("update", new { version = r.Version, page = r.Page, download = r.Download, current });
            }
            catch (Exception) { /* an update check never gets in the way */ }
        }

        private static object SettingsView(AppSettings s) => new
        {
            provider = s.Provider.ToString(),
            model = s.Model,
            claudePath = s.ClaudePath, codexPath = s.CodexPath, antigravityPath = s.AntigravityPath,
            hasAnthropicKey = !string.IsNullOrEmpty(s.AnthropicKey),
            hasOpenAiKey = !string.IsNullOrEmpty(s.OpenAiKey),
            standardsFolder = s.StandardsFolder, saveFolder = s.SaveFolder,
            cutVoids = s.CutVoids, timeoutMinutes = s.TimeoutMinutes,
            theme = string.IsNullOrEmpty(s.Theme) ? "dark" : s.Theme,
        };

        /// <summary>Partial update: only the fields present in the message change.</summary>
        private void SaveSettings(JObject j)
        {
            if (j == null) return;
            var s = AppSettings.Load();
            string Str(string key, string current) => j[key] != null && j[key].Type == JTokenType.String ? ((string)j[key]).Trim() : current;
            if (j["provider"] != null && Enum.TryParse((string)j["provider"], out AiProviderKind kind)) s.Provider = kind;
            s.Model = Str("model", s.Model);
            s.ClaudePath = Str("claudePath", s.ClaudePath);
            s.CodexPath = Str("codexPath", s.CodexPath);
            s.AntigravityPath = Str("antigravityPath", s.AntigravityPath);
            s.StandardsFolder = Str("standardsFolder", s.StandardsFolder);
            s.SaveFolder = Str("saveFolder", s.SaveFolder);
            if (j["cutVoids"] != null && j["cutVoids"].Type == JTokenType.Boolean) s.CutVoids = (bool)j["cutVoids"];
            string theme = Str("theme", s.Theme);
            if (theme == "dark" || theme == "light" || theme == "system") s.Theme = theme;
            if (j["timeoutMinutes"] != null && j["timeoutMinutes"].Type == JTokenType.Integer) s.TimeoutMinutes = Math.Max(1, Math.Min(60, (int)j["timeoutMinutes"]));
            // Keys are only sent when the user typed a new one.
            if (j["anthropicKey"] != null && j["anthropicKey"].Type == JTokenType.String) s.AnthropicKey = ((string)j["anthropicKey"]).Trim();
            if (j["openAiKey"] != null && j["openAiKey"].Type == JTokenType.String) s.OpenAiKey = ((string)j["openAiKey"]).Trim();
            s.Save();
            Send("settings", new { settings = SettingsView(s) });
        }

        private async Task CheckProviderAsync()
        {
            var s = AppSettings.Load();
            Send("providerStatus", new { state = "checking", text = "Checking…" });
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
                {
                    string text = await s.CreateProvider().CheckAsync(cts.Token);
                    Send("providerStatus", new { state = "ok", text });
                }
            }
            catch (Exception e) { Send("providerStatus", new { state = "error", text = e.Message }); }
        }

        private FamilyGenerator NewGenerator(out AppSettings settings, out FirmStandards standards)
        {
            settings = AppSettings.Load();
            EmailAccess.EnsureAllowed(settings);
            standards = FirmStandards.Load(settings.StandardsFolder);
            foreach (var w in standards.Warnings) Send("toast", new { message = w });
            var gen = new FamilyGenerator(settings.CreateProvider(), standards, Math.Min(1, Math.Max(0, settings.MaxRepairAttempts)), TimeSpan.FromMinutes(settings.TimeoutMinutes));
            gen.Progress += t => Step(t);
            return gen;
        }

        // ------------------------------------------------------------------ workflow

        private async Task GenerateAsync(JObject m)
        {
            await EmailAccess.EnsureAllowedLiveAsync(AppSettings.Load(), _cts.Token);
            _description = (string)m["description"] ?? "";
            _editTitle = _editPath = null; Send("editMode", new { title = (string)null });
            _units = (string)m["units"] == "imperial" ? "imperial" : "metric";
            _mode = (string)m["mode"] == SpecModes.Complex ? SpecModes.Complex : SpecModes.Parametric;
            _category = (string)m["category"] ?? "Auto";
            _simplifiedPlan = (bool?)m["simplifiedPlan"] ?? false;
            var sym = m["symbol"] as JObject;
            string symbolSource = ((string)sym?["source"] ?? "none").Trim().ToLowerInvariant();
            var wanted = symbolSource == "none" ? null : SymbolSettings(sym);
            string partType = ((string)m["partType"] ?? "").Trim();
            if (partType.Length > 0 && !_description.Contains("Part Type:")) _description = _description.TrimEnd() + $"\nPart Type: {partType}";
            _references = ParseImages(m["references"] as JArray);
            _symbolRefs = wanted == null ? new List<AiImage>() : ParseImages(sym?["references"] as JArray);
            if (string.IsNullOrWhiteSpace(_description) && _references.Count == 0)
                throw new InvalidOperationException("Describe the family or attach a reference first.");

            Step($"Preparing references… ({_references.Count + _symbolRefs.Count})", "done");
            var gen = NewGenerator(out var settings, out _);
            string request = _description;
            // A symbol the user saved for this kind of family is used as it is; the AI does not draw one.
            var saved = wanted != null && symbolSource != "reference" ? SymbolLibrary.Match(_description) : null;
            if (saved != null)
                request = request.TrimEnd() + "\nLeave out \"symbols\" and \"planSymbol\": the user's saved 2D symbol is added afterwards.";
            else if (wanted != null)
                request = request.TrimEnd() + "\n" + SymbolRequest(symbolSource == "reference" && _symbolRefs.Count > 0, wanted, _references.Count, _symbolRefs.Count);

            var table = TypeTable.Parse((string)m["typeTable"]);
            if (!table.IsEmpty) request = request.TrimEnd() + "\n" + table.ToPrompt();

            string paramScope = ((string)m["paramScope"] ?? "ask").Trim().ToLowerInvariant();
            string mainParams = ((string)m["mainParams"] ?? "").Trim();

            // Critical questions (and parametric control when paramScope == 'ask') come before the one design attempt.
            var answers = ParseAnswers(m);
            bool skip = (bool?)m["skipQuestions"] ?? false;
            string preTemplate = FamilyTemplates.FromRequest(_description);
            bool isDoorOrWindow = FamilyTemplates.IsDoorOrWindowRequest(_category, _description);
            bool askWallMount = !isDoorOrWindow
                && string.Equals(preTemplate, "wall based", StringComparison.OrdinalIgnoreCase)
                && FamilyTemplates.WallMountFromRequest(_description) == null;
            bool askFrameDepth = isDoorOrWindow
                && FamilyTemplates.FrameDepthFromRequest(_description) == null;
            if (answers == null && !skip)
            {
                var questions = await gen.QuestionsAsync(request, _category, _references.Concat(_symbolRefs).ToList(), settings.Model, _cts.Token, _mode, paramScope);
                if (askWallMount && !questions.Any(q => string.Equals(q.Id, "wall_mount", StringComparison.OrdinalIgnoreCase)))
                {
                    questions.Insert(0, new QuestionSpec
                    {
                        Id = "wall_mount",
                        Question = "How should this wall-based family mount on the Placement Side?",
                        Options = new List<string>
                        {
                            "On wall (surface-mounted on Placement Side)",
                            "Recessed (into wall from Placement Side)",
                        },
                        Assumed = "On wall (surface-mounted on Placement Side)",
                    });
                }
                if (askFrameDepth && !questions.Any(q => string.Equals(q.Id, "frame_depth", StringComparison.OrdinalIgnoreCase)))
                {
                    questions.Insert(0, new QuestionSpec
                    {
                        Id = "frame_depth",
                        Question = "How should the outer frame depth fit the host wall?",
                        Options = new List<string>
                        {
                            "Match host wall thickness (locked to Interior & Exterior wall faces)",
                            "Fixed frame depth (independent of wall thickness)",
                        },
                        Assumed = "Match host wall thickness (locked to Interior & Exterior wall faces)",
                    });
                }
                if (questions.Count > 0)
                {
                    Send("preQuestions", new { questions });
                    Step($"{questions.Count} question{(questions.Count > 1 ? "s" : "")} before building · choose your parameter control or skip to use best guesses.", "done");
                    return;
                }
            }
            string paramRule = BuildParametricSection(_mode, paramScope, mainParams, answers);
            if (!string.IsNullOrEmpty(paramRule)) request = request.TrimEnd() + "\n" + paramRule;
            var otherAnswers = answers?.Where(a => !string.Equals(a.id, "param_scope", StringComparison.OrdinalIgnoreCase)).ToList();
            if (otherAnswers != null && otherAnswers.Count > 0)
                request = request.TrimEnd() + "\nAnswers to the critical questions (build to match):\n" + string.Join("\n", otherAnswers.Select(a => $"- {a.q} → {a.a}"));
            else if (skip)
                request = request.TrimEnd() + "\nWhere something is unclear, use your best guess.";

            string templateKind = FamilyTemplates.FromRequest(_description)
                ?? FamilyTemplates.FromRequest(string.Join("\n", otherAnswers?.Select(a => a.a) ?? Enumerable.Empty<string>()));
            if (isDoorOrWindow)
            {
                string frameDepthAnswer = otherAnswers?
                    .FirstOrDefault(a => string.Equals(a.id, "frame_depth", StringComparison.OrdinalIgnoreCase)).a;
                string frameDepth = FamilyTemplates.FrameDepthFromRequest(frameDepthAnswer)
                    ?? FamilyTemplates.FrameDepthFromRequest(_description)
                    ?? FamilyTemplates.FrameDepthMatchWall;
                request += frameDepth == FamilyTemplates.FrameDepthFixed
                    ? "\nFrame depth choice: FIXED FRAME DEPTH. Model the outer frame/jamb with an explicit frame depth dimension (independent of host wall thickness), positioned relative to Center (Front/Back) or Exterior rather than stretching from Interior to Exterior."
                    : "\nFrame depth choice: MATCH HOST WALL THICKNESS. Bind the outer frame/jamb Y faces directly to the template's \"Interior\" and \"Exterior\" reference planes so the frame adapts automatically to any host wall thickness in a project.";
            }
            if (templateKind != null)
            {
                request += $"\nUse {templateKind} family placement. FamilyForge will select the Revit template separately from the category.";
                if (!isDoorOrWindow && string.Equals(templateKind, "wall based", StringComparison.OrdinalIgnoreCase))
                {
                    string wallMountAnswer = otherAnswers?
                        .FirstOrDefault(a => string.Equals(a.id, "wall_mount", StringComparison.OrdinalIgnoreCase)).a;
                    string wallMount = FamilyTemplates.WallMountFromRequest(wallMountAnswer)
                        ?? FamilyTemplates.WallMountFromRequest(_description)
                        ?? FamilyTemplates.WallOnSurface;
                    request += wallMount == FamilyTemplates.WallRecessed
                        ? "\nWall mounting: RECESSED into the wall from \"Placement Side\" (Y = 0). Keep the front bezel/flange at Y = 0 (or -Y) and extend the recessed housing into +Y (and include a matching recess void into +Y if it cuts the wall)."
                        : "\nWall mounting: ON WALL (surface-mounted on \"Placement Side\" at Y = 0). Place the back face at Y = 0 (\"Placement Side\") and build all geometry outward on the Placement Side (Y <= 0, projecting toward -Y).";
                }
            }

            var own = ExampleLibrary.Matches(_description, _category, _mode).Take(1).ToList();
            if (own.Count > 0) Step("Using your approved example: " + own[0].Name, "done");
            string estimate = settings.DesignEstimate();
            if (estimate != null) Step($"Designing · usually {estimate} (from your last runs)", "done");
            var designClock = Stopwatch.StartNew();
            var r = await gen.GenerateAsync(new GenerationRequest
            {
                Description = request, Mode = _mode, Units = _units, Category = _category,
                References = _references.Concat(_symbolRefs).ToList(), Model = settings.Model, OwnExamples = own,
                HasTypeTable = !table.IsEmpty,
                ParameterControl = SelectedParametricScope(_mode, paramScope, mainParams, answers).scope,
                MainParameters = SelectedParametricScope(_mode, paramScope, mainParams, answers).names,
            }, _cts.Token);
            r.Spec.TemplateKind = TwoD.Is2D(r.Spec) ? null : templateKind ?? r.Spec.TemplateKind;
            if (!TwoD.Is2D(r.Spec) && Categories.TryGet(_category, null, out var targetCategory))
            {
                r.Spec.Category = _category;
                r.Spec.BuiltInCategory = targetCategory.ToString();
            }
            try { var fresh = AppSettings.Load(); fresh.RecordDesignTime(designClock.Elapsed.TotalSeconds); fresh.Save(); } catch { /* the estimate is a nicety */ }
            if (saved != null)
            {
                r.Spec.Symbols = saved.Symbols;
                r.Spec.PlanSymbol = new PlanSymbolSpec { Show = wanted.Show, As = saved.As };
                Step($"2D symbol: your saved '{saved.Name}'.", "done");
            }
            else if (wanted != null) KeepSymbolSettings(r.Spec, wanted);
            if (!table.IsEmpty)
            {
                var notes = table.Apply(r.Spec);
                Step($"Types from your table: {table.Rows.Count} type(s) set" + (notes.Count > 0 ? " · " + string.Join(" ", notes.Take(4)) : ""), notes.Count > 0 ? "error" : "done");
            }
            if (_references.Count > 0 && r.Spec.ImageParts != null && r.Spec.ImageParts.Count > 0)
            {
                var parts = r.Spec.ImageParts;
                int est = parts.Count(x => string.Equals(x.Source, "estimated", StringComparison.OrdinalIgnoreCase));
                var guessed = parts.Where(x => string.Equals(x.Source, "estimated", StringComparison.OrdinalIgnoreCase)).Select(x => x.Part).Take(5).ToList();
                Step($"{parts.Count} part(s) read from your images" + (est > 0 ? $" · {est} estimated (not clear in the images): {string.Join(", ", guessed)}{(est > guessed.Count ? "…" : "")}" : ""), "done");
            }
            Step($"Spec ready after {r.Attempts} attempt(s)", "done");

            // Preview only: nothing is built in Revit until the user clicks Create family.
            _history.Clear();
            var draft = NewDraft(r.Spec, r.Attempts);
            _current = draft;
            SendResult(draft);
            Step($"Ready for review · {_clock.Elapsed.TotalMinutes:0}m {_clock.Elapsed.Seconds:00}s" +
                 ". Check the preview, then Create family builds it in Revit.", "done");
        }

        private async Task UpdateAsync(JObject m)
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            string text = (string)m["text"] ?? "";
            var extra = ParseImages(m["references"] as JArray);
            if (string.IsNullOrWhiteSpace(text) && extra.Count == 0) throw new InvalidOperationException("Describe the change first.");

            var gen = NewGenerator(out var settings, out _);
            var refs = _references.Concat(extra).ToList();
            var r = await gen.ChangeAsync(_current.Spec, text, null, refs, _units, settings.Model, _cts.Token);
            await ApplyChangeAsync(gen, settings, r, text);
        }

        /// <summary>
        /// Refine, step 1: inspect the current JSON and use Check and Revit diagnostics to trace failures.
        /// </summary>
        private async Task RefineAsync()
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            var draft = _current;
            var diagnostics = RevitProblems(draft.Build).Concat(draft.Validation.Errors).Concat(draft.Checks.Notes);
            var gen = NewGenerator(out var settings, out _);
            var r = await gen.ReviewSpecAsync(draft.Spec, _description, diagnostics, _references, settings.Model, _cts.Token);
            Send("refineResult", new { good = r.Good, issues = r.Issues, score = r.Score });
            Step(r.Issues.Count == 0 ? "Refine · no issues found in the JSON spec" : $"Refine · {r.Issues.Count} finding(s). Select the ones to address, then click Fix.", "done");
        }

        /// <summary>Refine, step 2: one fix pass for the ticked mismatches plus the user's own notes.</summary>
        private async Task RefineFixAsync(JObject m)
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            string notes = ((string)m["notes"] ?? "").Trim();
            var issues = (m["issues"] as JArray)?.Select(t => (string)t).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new List<string>();
            if (issues.Count == 0 && notes.Length == 0) throw new InvalidOperationException("Tick at least one mismatch or write a note.");
            var gen = NewGenerator(out var settings, out _);
            var r = await gen.ChangeAsync(_current.Spec, notes, issues, _references, _units, settings.Model, _cts.Token, verifySpec: true);
            await ApplyChangeAsync(gen, settings, r, notes.Length > 0 ? notes : "Fix the mismatches found by Refine");
        }

        private async Task FixFlexAsync()
        {
            var draft = _current;
            if (draft?.Build == null || draft.Build.FlexFailures.Count + draft.Build.FlexFixedParts.Count + draft.Build.FlexUnverifiedParts.Count == 0)
                throw new InvalidOperationException("Create the family and run its Revit parametric checks first.");
            var diagnostics = RevitProblems(draft.Build);
            diagnostics.AddRange(draft.Build.FlexFixedParts.Select(id => $"Part '{id}' has no predicted geometry or visibility change across the tested sizes. Connect its geometry or placement to the main size parameters while preserving its existing shape."));
            diagnostics.AddRange(draft.Build.FlexUnverifiedParts.Select(id => $"Part '{id}' could not be fully measured in at least one native size test. Review its geometry and constraints."));

            Step("Repairing Revit parametric tests and reviewing fixed parts…");
            var gen = NewGenerator(out var settings, out _);
            var result = await gen.RepairFlexAsync(draft.Spec, diagnostics, _references, _units, settings.Model, _cts.Token);
            await ApplyChangeAsync(gen, settings, result, "Fix failed Revit parametric tests");
            Step("Updated the design. Create family again to rebuild and repeat the Revit tests.", "done");
        }

        private async Task RefinePartsAsync(JObject message)
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            string instruction = ((string)message["text"] ?? "").Trim();
            if (instruction.Length == 0) throw new InvalidOperationException("Describe the change for the selected parts.");
            _partProposal = default;
            var originalDraft = _current;
            var originalJson = originalDraft.Spec.ToJson(false);
            var original = originalDraft.Spec.Clone();
            var parts = (message["parts"] as JArray)?.ToObject<List<PartSelection>>();
            var gen = NewGenerator(out var settings, out _);
            var result = await gen.RefinePartsAsync(original, parts, instruction, _units, settings.Model, _cts.Token);
            _cts.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_current, originalDraft) || _current?.Spec.ToJson(false) != originalJson)
                throw new InvalidOperationException("The family changed while refining. Select the parts again.");
            if (result.Changed.Count > 0 && !result.RequiresReview)
            {
                CommitPartRefinement(result.Spec, instruction, result.Changed);
                return;
            }
            if (result.Changed.Count > 0)
                _partProposal = (Guid.NewGuid().ToString("N"), originalJson, result.Spec, instruction, result.Changed);
            Send("partProposal", new { id = _partProposal.Id, changes = result.Changed, note = result.Note });
        }

        private void ApplyPartRefinement(string id)
        {
            if (_cts != null || _partProposal.Id == null || _partProposal.Id != id ||
                _current?.Spec.ToJson(false) != _partProposal.Original)
                throw new InvalidOperationException("This proposal has expired. Review the selected parts again.");
            CommitPartRefinement(_partProposal.Spec, _partProposal.Request, _partProposal.Changes);
            SendState();
        }

        private void CommitPartRefinement(FamilySpec spec, string request, List<string> fields)
        {
            var draft = NewDraft(spec, 1);
            draft.Changes = SpecDiff.Compare(_current.Spec, draft.Spec);
            if (fields != null) draft.Changes.Changed = fields;
            draft.ChangeRequest = request;
            _history.Push(_current);
            _current = draft;
            SendResult(draft);
            Step("Applied the selected part changes. Use Undo to restore the previous version.", "done");
        }

        /// <summary>
        /// Compare the size Revit built with the preview's size (first type): each of width, depth and height matches
        /// within 1% (at least 2 mm), or is reported with both numbers.
        /// </summary>
        private void SendSizeCheck(BuildReport build, JArray expected)
        {
            if (build?.MeasuredSize == null || expected == null || expected.Count < 3) return;
            string[] names = { "Width", "Depth", "Height" };
            var items = new List<object>();
            int bad = 0;
            for (int i = 0; i < 3; i++)
            {
                double want = (double)expected[i], got = build.MeasuredSize[i];
                bool ok = Math.Abs(got - want) <= Math.Max(2, 0.01 * Math.Max(Math.Abs(want), Math.Abs(got)));
                if (!ok) bad++;
                items.Add(new { name = names[i], ok, preview = Math.Round(want, 1), revit = Math.Round(got, 1) });
            }
            Send("sizeCheckRevit", new { items, ok = bad == 0, type = _current?.Spec?.Types?.FirstOrDefault()?.Name });
            Step(bad == 0 ? "Size check in Revit: width, depth and height match the preview." : $"Size check in Revit: {bad} size(s) differ from the preview (see Size check).", bad == 0 ? "done" : "error");
        }

        /// <summary>Edit existing .rfa, step 0: pick a family file, open it in Revit, analyse it and ask what to update.</summary>
        private async Task PickRfaAsync()
        {
            string path = null;
            using (var dlg = new System.Windows.Forms.OpenFileDialog { Filter = "Revit family (*.rfa)|*.rfa", Title = "Choose the family to edit" })
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) path = dlg.FileName;
            if (path == null) return;
            Step($"Opening {Path.GetFileName(path)} in Revit…");
            string title = await App.Dispatcher.InvokeAsync(app => app.OpenAndActivateDocument(path)?.Document?.Title);
            Send("rfaOpened", new { title });
            await AnalyzeExistingAsync(silentIfNone: false);
        }

        /// <summary>Edit existing .rfa, step 1: inspect the active family's geometry, parameters and behaviour, then prompt for updates.</summary>
        private async Task AnalyzeExistingAsync(bool silentIfNone)
        {
            var check = await App.Dispatcher.InvokeAsync(app =>
            {
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null || !doc.IsFamilyDocument) return null;
                return FamilyReader.Read(doc);
            });
            if (check == null)
            {
                Send("familyAnalyzed", new { analysis = (JObject)null });
                if (!silentIfNone) throw new InvalidOperationException("Open a family (.rfa) in Revit first, and make it the active window.");
                return;
            }
            Send("familyAnalyzed", new { analysis = check.Details });
            int solids = (int?)check.Details["counts"]?["solids"] ?? 0;
            int voids = (int?)check.Details["counts"]?["voids"] ?? 0;
            int prms = (int?)check.Details["counts"]?["params"] ?? 0;
            int types = (int?)check.Details["counts"]?["types"] ?? 0;
            Step($"Analysed {check.Title}: {solids} solid(s), {voids} void(s), {prms} parameter(s), {types} type(s). What things need to update?", "done");
        }

        /// <summary>
        /// Edit existing .rfa, step 2: read the open family's full geometry/parameter/behaviour analysis, let the AI design
        /// the requested updates/additions/deletions, and merge them with the family's existing parameters, planes and types.
        /// </summary>
        private async Task EditExistingAsync(JObject m)
        {
            await EmailAccess.EnsureAllowedLiveAsync(AppSettings.Load(), _cts.Token);
            string change = ((string)m["description"] ?? "").Trim();
            _units = (string)m["units"] == "imperial" ? "imperial" : "metric";
            _mode = (string)m["mode"] == SpecModes.Complex ? SpecModes.Complex : SpecModes.Parametric;
            string paramScope = ((string)m["paramScope"] ?? "ask").Trim().ToLowerInvariant();
            string mainParams = ((string)m["mainParams"] ?? "").Trim();
            _references = ParseImages(m["references"] as JArray);
            _symbolRefs = new List<AiImage>();
            if (change.Length == 0 && _references.Count == 0) throw new InvalidOperationException("Tell FamilyForge what things need to update first.");
            Step("Analysing the open family's geometry, parameters and behaviour…");
            var info = await App.Dispatcher.InvokeAsync(app => FamilyReader.Read(app.ActiveUIDocument?.Document));
            Send("familyAnalyzed", new { analysis = info.Details });
            Step($"Analysed {info.Title}: {info.Details["counts"]?["solids"]} solid(s), {info.Skeleton.Parameters.Count} parameter(s), {info.Skeleton.Planes.Count} named plane(s), {info.Skeleton.Types.Count} type(s).", "done");

            var gen = NewGenerator(out var settings, out _);
            var answers = ParseAnswers(m);
            bool skip = (bool?)m["skipQuestions"] ?? false;
            if (_mode == SpecModes.Parametric && paramScope == "ask" && answers == null && !skip)
            {
                string qContext = $"Editing existing family '{info.Title}' ({info.Category}).\nExisting parameters: " +
                                  string.Join(", ", info.Skeleton.Parameters.Select(p => p.Name)) +
                                  $"\nRequested updates:\n{change}";
                var questions = await gen.QuestionsAsync(qContext, info.Category, _references, settings.Model, _cts.Token, _mode, paramScope);
                if (questions.Count > 0)
                {
                    Send("preQuestions", new { questions });
                    Step($"{questions.Count} question{(questions.Count > 1 ? "s" : "")} before editing · choose your parameter control or skip to use best guesses.", "done");
                    return;
                }
            }

            string effectiveChange = change;
            string paramRule = BuildParametricSection(_mode, paramScope, mainParams, answers);
            if (!string.IsNullOrEmpty(paramRule)) effectiveChange = effectiveChange.TrimEnd() + "\n" + paramRule;
            var otherAnswers = answers?.Where(a => !string.Equals(a.id, "param_scope", StringComparison.OrdinalIgnoreCase)).ToList();
            if (otherAnswers != null && otherAnswers.Count > 0)
                effectiveChange = effectiveChange.TrimEnd() + "\nAnswers to the critical questions:\n" + string.Join("\n", otherAnswers.Select(a => $"- {a.q} → {a.a}"));

            string skeleton = JObject.FromObject(info.Skeleton, JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })).ToString(Formatting.None);
            var r = await gen.GenerateAsync(new GenerationRequest
            {
                Description = Prompts.EditRequest(info.Summary, skeleton, effectiveChange), Mode = _mode, Units = _units, Category = info.Category,
                References = _references, Model = settings.Model, BaseSpec = info.Skeleton,
            }, _cts.Token);
            r.Spec.Name = info.Skeleton.Name;
            _description = change;
            _category = info.Category;
            _editTitle = info.Title; _editPath = info.Path;
            _history.Clear();
            _current = NewDraft(r.Spec, r.Attempts);
            SendResult(_current);
            Send("editMode", new { title = _editTitle });
            Step($"Updates for {_editTitle} are ready. Apply updates to modify the open family and save it.", "done");
        }

        private static List<(string id, string q, string a)> ParseAnswers(JObject m) =>
            (m["answers"] as JArray)?.OfType<JObject>()
                .Select(a => (id: ((string)a["id"] ?? "").Trim(), q: ((string)a["question"] ?? "").Trim(), a: ((string)a["answer"] ?? "").Trim()))
                .Where(a => a.q.Length > 0 && a.a.Length > 0).ToList();

        private static (string scope, List<string> names) SelectedParametricScope(string mode, string paramScope, string mainParams, List<(string id, string q, string a)> answers)
        {
            if (mode != SpecModes.Parametric) return (null, null);
            string scope = (paramScope ?? "ask").Trim().ToLowerInvariant();
            string selected = scope == "main" ? mainParams : answers?.FirstOrDefault(a => a.id == "param_scope").a;
            if (scope == "all" || (selected ?? "").IndexOf(Prompts.AllManualOption, StringComparison.OrdinalIgnoreCase) >= 0)
                return ("all", null);
            return ("main", (selected ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n.Trim()).Where(n => n.Length > 0).ToList());
        }
        private static string BuildParametricSection(string mode, string paramScope, string mainParams, List<(string id, string q, string a)> answers)
        {
            if (mode != SpecModes.Parametric) return "";
            string scope = (paramScope ?? "ask").Trim().ToLowerInvariant();
            if (scope == "all") return Prompts.ParametricControlInstruction("all", null);
            if (scope == "main") return Prompts.ParametricControlInstruction("main", mainParams);
            if (answers != null)
            {
                var hit = answers.FirstOrDefault(x => string.Equals(x.id, "param_scope", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(hit.a)) return Prompts.ParametricControlInstruction("main", hit.a);
            }
            return Prompts.ParametricControlInstruction("main", null);
        }

        private void Learn(string name, string revision)
        {
            var saved = _current?.Saved;
            if (_cts != null || saved?.Spec == null || revision != _previewRevision || !File.Exists(saved.RfaPath))
                throw new InvalidOperationException("Save the current family before adding it to My examples.");
            name = string.IsNullOrWhiteSpace(name) ? saved.Name : name.Trim();
            if (string.IsNullOrWhiteSpace(name)) name = "My family";
            ExampleLibrary.Save(new SavedExample
            {
                Name = name, Category = saved.Spec.Category ?? "", Mode = saved.Spec.Mode, Description = saved.Description ?? "",
                Spec = JObject.FromObject(saved.Spec, JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })),
            });
            Send("toast", new { message = $"Learned from '{name}'. Similar requests will follow it." });
            SendExamples();
        }

        private void SendExamples() =>
            Send("examples", new { items = ExampleLibrary.List().Select(e => new { name = e.Name, category = e.Category, mode = e.Mode, saved = e.Saved }) });

        /// <summary>Remembered templates are kept per Revit version ("2023|Pipe Fittings"): a template from a newer Revit cannot be opened by an older one.</summary>
        private string TemplateKey(string category) => _uiapp.Application.VersionNumber + "|" + category;

        /// <summary>Make the AI's changed spec the current version, show what changed, and check it did what was asked.</summary>
        private async Task ApplyChangeAsync(FamilyGenerator gen, AppSettings settings, GenerationResult r, string request)
        {
            r.Spec.TemplateKind = TwoD.Is2D(r.Spec) || _editTitle != null
                ? null : FamilyTemplates.FromRequest(request) ?? _current.Spec.TemplateKind;
            var draft = NewDraft(r.Spec, r.Attempts);
            draft.Changes = SpecDiff.Compare(_current.Spec, r.Spec);
            draft.ChangeRequest = request;
            _history.Push(_current);
            _current = draft;
            SendResult(draft);
            string what = draft.Changes.Empty ? "nothing changed" : $"{draft.Changes.Added.Count + draft.Changes.Changed.Count + draft.Changes.Removed.Count} change(s)";
            Step($"Updated · {what}", "done");
        }

        // ------------------------------------------------------------------ 2D plan symbol

        private static PlanSymbolSpec SymbolSettings(JObject j) => new PlanSymbolSpec
        {
            Show = (string)j?["show"] == PlanSymbols.With3D ? PlanSymbols.With3D : PlanSymbols.Only,
            As = (string)j?["as"] == PlanSymbols.Detail ? PlanSymbols.Detail : (string)j?["as"] == PlanSymbols.Annotation ? PlanSymbols.Annotation : PlanSymbols.Lines,
        };

        /// <summary>What the AI is told about the plan symbol: drawn from the 3D, or traced from the symbol images that follow the 3D references.</summary>
        private static string SymbolRequest(bool fromImages, PlanSymbolSpec ps, int firstRefs, int symbolRefs)
        {
            string settings = $"\"planSymbol\": {{ \"show\": \"{ps.Show}\", \"as\": \"{ps.As}\" }}";
            if (!fromImages) return $"2D plan symbol: draw one from the 3D with \"symbols\" and set {settings}.";
            string which = symbolRefs == 1 ? $"Image {firstRefs + 1} is" : $"Images {firstRefs + 1}-{firstRefs + symbolRefs} are";
            return $"2D plan symbol: {which} the plan symbol to use (a 2D drawing or sketch, not a view of the object). " +
                   $"Trace its lines, marks and text into \"symbols\", scaled to the family's plan size, and set {settings}.";
        }

        /// <summary>The user's choices win over the AI's: plan symbol settings are set as chosen.</summary>
        private void KeepSymbolSettings(FamilySpec spec, PlanSymbolSpec wanted)
        {
            spec.PlanSymbol = new PlanSymbolSpec { Show = wanted.Show, As = wanted.As };
            if (spec.Symbols == null || spec.Symbols.Count == 0)
            {
                spec.PlanSymbol = null;
                Step("The AI drew no 2D symbol; use Redraw under 2D symbol to try again.", "error");
            }
        }

        /// <summary>
        /// The 2D symbol card: change how it shows (no AI), remove it, or have the AI redraw it from the 3D,
        /// from an image or from a sketch.
        /// </summary>
        private async Task SymbolAsync(JObject m)
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            string action = ((string)m["action"] ?? "").Trim().ToLowerInvariant();
            var settingsNow = _current.Spec.PlanSymbol ?? SymbolSettings(m);
            if (action == "settings" || action == "remove" || action == "set")
            {
                var spec = _current.Spec.Clone();
                if (action == "remove") { spec.Symbols = null; spec.PlanSymbol = null; }
                else if (action == "set")
                {
                    // Drawn in the sketch over the family's plan (or on the printed-size grid): used as it is, no AI.
                    spec.Symbols = (m["symbols"] as JArray)?.ToObject<List<SymbolSpec>>() ?? new List<SymbolSpec>();
                    if (spec.Symbols.Count == 0) throw new InvalidOperationException("Draw the symbol first.");
                    spec.PlanSymbol = SymbolSettings(m);
                }
                else if (spec.PlanSymbol != null) spec.PlanSymbol = SymbolSettings(m);
                else return;
                var v = SpecValidator.Validate(spec);
                if (!v.Ok) { Send("toast", new { message = v.Errors.First() }); SendResult(_current); return; }
                var draft = NewDraft(spec, _current.Attempts);
                draft.Changes = SpecDiff.Compare(_current.Spec, spec);
                draft.ChangeRequest = action == "remove" ? "Remove the 2D symbol" : action == "set" ? "2D symbol from your sketch" : "2D symbol settings";
                draft.Review = _current.Review;
                _history.Push(_current);
                _current = draft;
                SendResult(draft);
                string asText = spec.PlanSymbol?.As == PlanSymbols.Detail ? "a detail item" : spec.PlanSymbol?.As == PlanSymbols.Annotation ? "a generic annotation" : "symbolic lines";
                Step(action == "remove" ? "2D symbol removed." : $"2D symbol{(action == "set" ? $" from your sketch ({spec.Symbols.Count} items)" : "")}: {(spec.PlanSymbol.Show == PlanSymbols.Only ? "symbol only" : "symbol and 3D")} in plan, as {asText}.", "done");
                return;
            }
            var images = action == "redraw" ? new List<AiImage>() : ParseImages(m["references"] as JArray);
            if (action != "redraw" && images.Count == 0) throw new InvalidOperationException("Attach an image or draw a sketch of the symbol first.");
            if (images.Count > 0) _symbolRefs = images;
            var gen = NewGenerator(out var settings, out _);
            Step(action == "redraw" ? "Redrawing the 2D symbol…" : "Tracing the 2D symbol…");
            string text = "Replace the 2D plan symbol (\"symbols\") and change nothing else. " +
                          SymbolRequest(images.Count > 0, settingsNow, _references.Count, images.Count);
            var r = await gen.ChangeAsync(_current.Spec, text, null, _references.Concat(images).ToList(), _units, settings.Model, _cts.Token);
            KeepSymbolSettings(r.Spec, settingsNow);
            await ApplyChangeAsync(gen, settings, r, action == "redraw" ? "Redraw the 2D symbol" : "2D symbol from your " + (action == "sketch" ? "sketch" : "image"));
        }

        /// <summary>
        /// "Save as my symbol": takes the symbol you fixed in Revit (the open "&lt;family&gt; - Plan Tag/Plan Symbol", or the
        /// active annotation or detail item family) or, when none is open, the current family's symbol, and keeps it in your
        /// library. The current family takes it too. Next time a family whose description names it is made, it is used.
        /// </summary>
        private async Task SaveSymbolAsync(string name)
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            name = (name ?? "").Trim();
            if (name.Length == 0) throw new InvalidOperationException("Give the symbol a name.");
            string familyName = string.IsNullOrWhiteSpace(_current.Spec.Name) ? null : _current.Spec.Name;
            var fromRevit = await App.Dispatcher.InvokeAsync(app =>
            {
                var d = SymbolReader.Find(app, familyName);
                return d == null ? null : new { title = d.Title, kind = SymbolReader.KindOf(d), symbols = SymbolReader.Read(d) };
            });
            List<SymbolSpec> symbols;
            string kind, source;
            if (fromRevit != null && fromRevit.symbols.Count > 0)
            { symbols = fromRevit.symbols; kind = fromRevit.kind; source = $"'{fromRevit.title}' in Revit"; }
            else
            {
                symbols = _current.Spec.Symbols ?? new List<SymbolSpec>();
                kind = _current.Spec.PlanSymbol?.As ?? PlanSymbols.Lines;
                source = "this family";
            }
            if (symbols.Count == 0) throw new InvalidOperationException("There is no symbol to save: open the fixed Plan Tag family in Revit, or add a 2D symbol first.");
            var entry = new SavedSymbol { Name = name, As = kind, Symbols = symbols };
            SymbolLibrary.Save(entry);

            // The family on screen takes the saved symbol too, so the next Create family uses it.
            var spec = _current.Spec.Clone();
            spec.Symbols = JArray.FromObject(symbols).ToObject<List<SymbolSpec>>();
            spec.PlanSymbol = new PlanSymbolSpec { Show = _current.Spec.PlanSymbol?.Show ?? PlanSymbols.Only, As = kind };
            var v = SpecValidator.Validate(spec);
            if (v.Ok)
            {
                var draft = NewDraft(spec, _current.Attempts);
                draft.Changes = SpecDiff.Compare(_current.Spec, spec);
                draft.ChangeRequest = $"2D symbol from {source}";
                _history.Push(_current);
                _current = draft;
                SendResult(draft);
            }
            Send("toast", new { message = $"Saved '{name}' ({symbols.Count} items) from {source}." });
            Step($"Saved your symbol '{name}' from {source}. Families whose description says \"{name}\" will use it.", "done");
        }

        private readonly List<string> _suggested = new List<string>();

        /// <summary>
        /// "Ready-made symbols" (only when the user asks): your saved symbols that match this family, then 3-5 standard
        /// symbols the AI draws for it. "More" asks for different ones.
        /// </summary>
        private async Task SuggestSymbolsAsync(JObject m)
        {
            if (_current == null) throw new InvalidOperationException("Generate a family first.");
            string asWhat = (string)m["as"] == PlanSymbols.Annotation ? PlanSymbols.Annotation : (string)m["as"] == PlanSymbols.Detail ? PlanSymbols.Detail : PlanSymbols.Lines;
            bool more = (bool?)m["more"] ?? false;
            if (!more) _suggested.Clear();
            var items = new JArray();
            if (!more)
                foreach (var s in SymbolLibrary.Matches($"{_current.Spec.Name} {_description}").Where(s => s.As == asWhat).Take(4))
                    items.Add(new JObject { ["name"] = s.Name, ["source"] = "mine", ["as"] = s.As, ["symbols"] = JArray.FromObject(s.Symbols) });
            var gen = NewGenerator(out var settings, out _);
            var ai = await gen.SuggestSymbolsAsync(_current.Spec, _description, asWhat, _suggested, settings.Model, _cts.Token);
            foreach (var s in ai)
            {
                _suggested.Add(s.Name);
                items.Add(new JObject { ["name"] = s.Name, ["source"] = "ai", ["as"] = s.As, ["symbols"] = JArray.FromObject(s.Symbols) });
            }
            Send("symbolSuggestions", new { items, more });
            Step(items.Count == 0 ? "No ready-made symbols came back; try More or draw one." : $"{items.Count} ready-made symbol(s) · click one to use it.", items.Count == 0 ? "error" : "done");
        }

        private Draft NewDraft(FamilySpec spec, int attempts)
        {
            var v = SpecValidator.Validate(spec, recoverNestedLinks: true);
            return new Draft { Spec = spec, Validation = v, Checks = SpecChecks.Run(spec, v), Attempts = attempts };
        }

        private static List<string> RevitProblems(BuildReport b)
        {
            if (b == null) return new List<string>();
            return b.Errors.Concat(b.FlexFailures).Concat(b.Warnings.Where(w => w.Contains("does not flex") || w.Contains("skipped")
                || w.Contains("could not be created") || w.Contains("were not created"))).Distinct().Select(w => "Revit: " + w).ToList();
        }

        private void Previous()
        {
            if (_cts != null || _history.Count == 0) return;
            _current = _history.Pop();
            SendResult(_current);
            Step("Returned to the previous version.", "done");
            SendState();
        }

        /// <summary>Build into the open family or a template, save, load, and place.</summary>
        private async Task CreateAsync(JObject m)
        {
            var draft = _current;
            if (draft?.Spec == null) throw new InvalidOperationException("Generate a family first.");
            var cancellation = _cts.Token;
            if (m["simplifiedPlan"] != null) _simplifiedPlan = (bool)m["simplifiedPlan"]; // the switch as it is now, also for loaded specs
            Step("Checking FamilyForge access…");
            var settings = AppSettings.Load();
            await EmailAccess.EnsureAllowedLiveAsync(settings, cancellation);
            var standards = FirmStandards.Load(settings.StandardsFolder);
            string name = ((string)m["familyName"] ?? "").Trim();
            if (name.Length == 0) name = standards.FamilyName(draft.Spec.Category, draft.Spec.Name);
            string folder = ((string)m["folder"] ?? "").Trim();
            if (folder.Length == 0) folder = standards.Config.SaveFolder ?? settings.SaveFolder;
            if (string.IsNullOrWhiteSpace(folder))
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FamilyForge");
            bool intoActive = (string)m["buildInto"] == "active" || _editTitle != null;
            if (m["projectCheck"] != null && m["projectCheck"].Type != JTokenType.Boolean)
                throw new InvalidOperationException("Test placement must be on or off.");
            bool projectCheck = (bool?)m["projectCheck"] == true;
            if (projectCheck && intoActive)
                throw new InvalidOperationException("The scratch-project test requires a new family built from a template.");
            if (_editTitle != null)
            {
                var activeTitle = await App.Dispatcher.InvokeAsync(app => app.ActiveUIDocument?.Document?.Title, cancellation);
                if (!string.Equals(activeTitle, _editTitle, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Make {_editTitle} the active window in Revit first: the updates are applied directly to it.");
                if (!string.IsNullOrEmpty(_editPath)) { folder = Path.GetDirectoryName(_editPath); name = Path.GetFileNameWithoutExtension(_editPath); }
            }
            string templatePath = intoActive ? null : ((string)m["templatePath"] ?? "").Trim();
            if (string.IsNullOrEmpty(templatePath)) templatePath = null;
            if (templatePath != null) templatePath = RequireKnownTemplate(templatePath);
            var policy = ReadTemplatePolicy(intoActive ? null : (string)m["categoryPolicy"], templatePath);
            var spec = draft.Spec;

            bool imperial = _units == "imperial";
            TemplateReview review = null;
            if (!intoActive)
            {
                string context = TemplateReviewKey(templatePath, policy, imperial, spec);
                if (_reviewedTemplate?.Key != context || string.IsNullOrEmpty(_reviewToken) || (string)m["reviewToken"] != _reviewToken)
                    throw new InvalidOperationException("Inspect the selected template in Review before creating the family.");
                review = _reviewedTemplate;
            }
            string templateName = review == null ? null : Path.GetFileName(review.ResolvedPath);
            var opt = new BuildOptions
            {
                Imperial = imperial, SimplifiedPlan = _simplifiedPlan, SaveFolder = folder, FileName = name,
                ExportImage = false, TemplatePath = review?.ResolvedPath, CutVoids = settings.CutVoids, CategoryPolicy = policy,
                ReviewedTemplateRevision = review?.Revision, ReviewedTemplateWasAutomatic = templatePath == null,
                ReviewedOriginMm = review?.OriginMm,
                TestParametrics = true,
            };
            Step("Preparing geometry and checking family types…");
            var builder = await Task.Run(() =>
            {
                var prepared = new FamilyBuilder(null, spec, opt);
                prepared.Prepare();
                return prepared;
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_current != draft) throw new InvalidOperationException("The draft changed while preparing the family. Create it again from the current draft.");
            if (!intoActive && (_reviewedTemplate != review || (string)m["reviewToken"] != _reviewToken))
                throw new InvalidOperationException("The template selection changed while preparing the family. Create it again from Review.");
            Step("Waiting for Revit to start the build…");
            var build = await App.Dispatcher.InvokeAsync(app =>
            {
                cancellation.ThrowIfCancellationRequested();
                Step((intoActive ? "Building into the open family" : $"Building from {templateName}")
                    + "… Revit may be busy while creating geometry.");
                if (intoActive)
                {
                    var doc = app.ActiveUIDocument?.Document;
                    if (doc == null || !doc.IsFamilyDocument) throw new InvalidOperationException("No family is open in Revit. Open a family template, or choose a template file.");
                    if (_editTitle != null && !string.Equals(doc.Title, _editTitle, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Make {_editTitle} the active window in Revit first.");
                    opt.TargetDocument = doc;
                }
                return builder.Build(app.Application);
            }, cancellation);
            draft.Build = build;
            draft.Saved = null;
            if (_current == draft)
            {
                Send("buildReport", new { build = build.ToJson() });
                SendSizeCheck(build, m["expectedSize"] as JArray);
            }
            if (build.FlexPassed.Count + build.FlexFailures.Count + build.FlexSkipped.Count > 0)
                Step($"Revit parametric tests: {build.FlexPassed.Count} passed, {build.FlexFailures.Count} failed, {build.FlexSkipped.Count} unverified.",
                    build.FlexFailures.Count > 0 ? "error" : "done");
            if (!build.Ok)
            {
                Step("Revit could not build it. The problems are listed under Checks; press Refine to let the AI fix them.", "error");
                return;
            }
            if (templatePath != null && spec.TemplateKind == null && policy == TemplateCategoryPolicy.Target)
            {
                try
                {
                    var fresh = AppSettings.Load();
                    fresh.TemplateByCategory[TemplateKey(spec.BuiltInCategory ?? spec.Category ?? "Generic Models")] = templatePath;
                    fresh.Save();
                }
                catch (IOException e) { Send("toast", new { message = "Could not remember the template: " + e.Message }); }
                catch (UnauthorizedAccessException e) { Send("toast", new { message = "Could not remember the template: " + e.Message }); }
            }
            Step($"Saved {Path.GetFileName(build.RfaPath)} · {build.FormCount} forms", "done");

            if (projectCheck)
            {
                Step("Checking placement in an unsaved Revit project…");
                try
                {
                    await App.Dispatcher.InvokeAsync(app =>
                    {
                        ProjectFamilyCheck.Run(app.Application, spec, build, cancellation);
                        return true;
                    }, cancellation);
                }
                catch (Exception e)
                {
                    build.ProjectChecks.Add(new JObject
                    {
                        ["part"] = "Scratch project", ["status"] = "unsupported",
                        ["message"] = e is OperationCanceledException ? "Placement checks were cancelled." : e.Message
                    });
                }
                Send("buildReport", new { build = build.ToJson() });
                Send("created", new { message = "Family saved. See Checks for scratch-project results.", path = build.RfaPath });
                await SaveToHistoryAsync(draft, spec, name, build);
                Step("Family saved. Scratch-project results are in Checks.", "done");
                return;
            }
            string msg;
            try
            {
                Step("Waiting for Revit to load the saved family…");
                msg = await App.Dispatcher.InvokeAsync(app => ProjectOps.LoadAndPlace(app, build.RfaPath), cancellation);
                Step(msg, "done");
            }
            catch (OperationCanceledException)
            {
                msg = "Family saved. Loading into the project was cancelled.";
                Step(msg, "done");
            }
            catch (Exception e)
            {
                msg = "Family saved. Loading or placement did not finish.";
                Step($"{msg} {e.Message}", "error");
            }
            Send("created", new { message = msg, path = build.RfaPath });
            await SaveToHistoryAsync(draft, spec, name, build);
            if (RevitProblems(build).Count > 0)
                Step(build.FlexFailures.Count > 0 ? "Revit parametric tests failed. Use Fix with AI under Checks, then create the family again to retest."
                    : "Revit reported warnings. Press Refine to check the JSON spec, then Create family again after fixing it.", "error");
        }

        private async Task SaveToHistoryAsync(Draft draft, FamilySpec builtSpec, string name, BuildReport build)
        {
            try
            {
                var entry = new HistoryEntry
                {
                    Name = name, Category = builtSpec.Category, Mode = builtSpec.Mode, Units = _units,
                    Description = _description, RfaPath = build.RfaPath, Spec = builtSpec.Clone(),
                    BuildReport = build.ToJson()
                };
                draft.Saved = entry;
                entry.Thumbnail = (string)(await RequestSnapshotAsync(thumbnail: true) as JValue);
                _historyStore.Save(entry);
                SendHistory();
            }
            catch (Exception e) { Send("toast", new { message = "The RFA was saved. Could not add it to Recent: " + e.Message }); }
        }

        private void SendHistory() => Send("history", new { items = _historyStore.List() });

        private void OpenHistory(string id)
        {
            if (_cts != null) { Send("toast", new { message = "Busy — wait or press Stop." }); return; }
            var e = _historyStore.Get(id ?? "") ?? throw new InvalidOperationException("That family is no longer in the history.");
            var v = SpecValidator.Validate(e.Spec, recoverNestedLinks: true);
            _description = e.Description ?? "";
            _units = e.Units == "imperial" ? "imperial" : "metric";
            _mode = e.Spec.Mode;
            _history.Clear();
            _current = new Draft { Spec = e.Spec, Validation = v, Checks = SpecChecks.Run(e.Spec, v), Saved = e };
            Send("historyOpened", new { name = e.Name, description = _description, units = _units, rfaPath = e.RfaPath });
            SendResult(_current);
            Step($"Opened '{e.Name}' from history.", "done");
            SendState();
        }

        private async Task ListModelsAsync(string provider)
        {
            var s = AppSettings.Load();
            if (Enum.TryParse(provider, out AiProviderKind kind)) s.Provider = kind;
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40)))
                {
                    var models = await s.CreateProvider().ListModelsAsync(cts.Token);
                    Send("models", new { provider = s.Provider.ToString(), models });
                }
            }
            catch (Exception e) { Send("models", new { provider = s.Provider.ToString(), models = new string[0], error = e.Message }); }
        }

        /// <summary>Inventory and cached metadata for Review. Revit is only used on the dispatcher.</summary>
        private async Task TemplateInfoAsync()
        {
            int request = ++_templateInventoryRequest;
            var info = await App.Dispatcher.InvokeAsync(app =>
            {
                var doc = app.ActiveUIDocument?.Document;
                int forms = 0;
                if (doc != null && doc.IsFamilyDocument)
                    forms = new Autodesk.Revit.DB.FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.GenericForm)).GetElementCount();
                return new
                {
                    activeTitle = doc != null && doc.IsFamilyDocument ? doc.Title : null,
                    activeForms = forms,
                    root = app.Application.FamilyTemplatePath,
                    version = app.Application.VersionNumber,
                };
            });
            var installed = await Task.Run(() => TemplateResolver.Inventory(info.root, info.version));
            if (request != _templateInventoryRequest) return;
            if (!_installedTemplates.SetEquals(installed))
            {
                _templateReviews.Clear();
                _installedTemplates = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);
            }
            var paths = installed.Concat(_pickedTemplates).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var templates = await App.Dispatcher.InvokeAsync(_ => paths.Select(path =>
            {
                var metadata = TemplateResolver.Cached(path, info.version);
                return new
                {
                    name = Path.GetFileNameWithoutExtension(path), folder = Path.GetFileName(Path.GetDirectoryName(path)), path,
                    category = metadata?.Category, placement = metadata?.Placement, capability = metadata?.Capability,
                };
            }).ToArray());
            if (request != _templateInventoryRequest) return;
            string remembered = null;
            var spec = _current?.Spec;
            if (spec?.Category != null && spec.TemplateKind == null)
            {
                var configured = AppSettings.Load().TemplateByCategory;
                if (!configured.TryGetValue(TemplateKey(spec.BuiltInCategory ?? spec.Category), out remembered))
                    configured.TryGetValue(TemplateKey(spec.Category), out remembered);
                if (remembered != null && !paths.Contains(remembered, StringComparer.OrdinalIgnoreCase)) remembered = null;
            }
            Send("templates", new { active = info.activeTitle, activeForms = info.activeForms, templates, remembered });
        }

        private static TemplateCategoryPolicy ReadTemplatePolicy(string value, string path)
        {
            if (value == null || value == "target") return TemplateCategoryPolicy.Target;
            if (value == "preserve" && path != null) return TemplateCategoryPolicy.Preserve;
            throw new InvalidOperationException("Choose a valid template category policy.");
        }

        private static string TemplateReviewKey(string path, TemplateCategoryPolicy policy, bool imperial, FamilySpec spec) =>
            new JArray(path?.ToUpperInvariant(), policy.ToString(), imperial, spec.Category, spec.BuiltInCategory,
                spec.TemplateKind, spec.FamilyKind, spec.EditExisting).ToString(Formatting.None);

        private void CancelTemplateInspection()
        {
            _reviewedTemplate = null;
            _reviewToken = null;
            _templateInspectionId = null;
            _templateInspection?.Cancel();
            _templateInspection = null;
        }

        private async Task InspectTemplateMetadataAsync(JObject message)
        {
            if (message["requestId"]?.Type != JTokenType.String) return;
            string requestId = (string)message["requestId"];
            if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 80) return;
            CancelTemplateInspection();
            var inspection = new CancellationTokenSource();
            _templateInspection = inspection;
            _templateInspectionId = requestId;
            var cancellation = inspection.Token;
            try
            {
                if (message["path"] != null && message["path"].Type != JTokenType.Null && message["path"].Type != JTokenType.String)
                    throw new InvalidOperationException("Select an installed or custom .rft.");
                string path = (string)message["path"];
                path = string.IsNullOrEmpty(path) ? null : RequireKnownTemplate(path);
                var policy = ReadTemplatePolicy((string)message["categoryPolicy"], path);
                var spec = _current?.Spec?.Clone();
                if (spec == null) throw new InvalidOperationException("Open or generate a family design before inspecting a template.");
                bool imperial = _units == "imperial";
                string key = TemplateReviewKey(path, policy, imperial, spec);

                // Give quick selection changes a chance to cancel before queuing native document work.
                await Task.Delay(100, cancellation);
                _templateReviews.TryGetValue(key, out var cached);
                var elapsed = Stopwatch.StartNew();
                var review = await App.Dispatcher.InvokeAsync(app =>
                    ReadTemplateReview(app.Application, path, policy, imperial, key, spec, cached, cancellation), cancellation);
                elapsed.Stop();
                cancellation.ThrowIfCancellationRequested();
                if (_templateInspection != inspection || _current?.Spec == null ||
                    key != TemplateReviewKey(path, policy, _units == "imperial", _current.Spec)) return;
                if (review.Error == null)
                {
                    if (_templateReviews.Count >= MaxCachedTemplateReviews && !_templateReviews.ContainsKey(key))
                        _templateReviews.Remove(_templateReviews.Keys.First());
                    _templateReviews[key] = review;
                    _reviewedTemplate = review;
                    _reviewToken = Guid.NewGuid().ToString("N");
                }
                var response = (JObject)review.Result.DeepClone();
                response["requestId"] = requestId;
                response["reviewToken"] = _reviewToken;
                response["cacheHit"] = ReferenceEquals(review, cached);
                response["elapsedMs"] = elapsed.ElapsedMilliseconds;
                Send("templateMetadata", response);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception e)
            {
                if (_templateInspection == inspection)
                    Send("templateMetadata", new { requestId, capability = "unavailable", error = e.Message });
            }
            finally
            {
                if (_templateInspection == inspection) { _templateInspection = null; _templateInspectionId = null; }
                inspection.Dispose();
            }
        }

        private static TemplateReview ReadTemplateReview(Autodesk.Revit.ApplicationServices.Application application,
            string path, TemplateCategoryPolicy policy, bool imperial, string key, FamilySpec spec, TemplateReview cached,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (cached != null && cached.Revision == TemplateResolver.ReviewRevision(cached.ResolvedPath, application.VersionNumber))
                return cached;

            var target = TemplateResolver.TargetCategory(spec);
            var warnings = new List<string>();
            TemplateMetadata metadata;
            Document temporary = null;
            string resolvedPath = path;
            string error = null;
            try
            {
                if (path == null)
                {
                    var options = new BuildOptions { Imperial = imperial, CategoryPolicy = policy };
                    temporary = TemplateResolver.OpenForBuild(application, spec, target, options, warnings, out resolvedPath, out metadata,
                        inspect: true, cancellation: cancellation);
                }
                else
                {
                    temporary = TemplateResolver.OpenReviewed(application, path, out metadata);
                    string placement = TemplateResolver.RequiredPlacement(spec, target, automatic: false);
                    error = TemplateResolver.CompatibilityError(metadata, target, placement, policy,
                        TemplateResolver.AllowsGeneric(target, placement), spec.BuiltInCategory != null);
                    if (error == null && policy == TemplateCategoryPolicy.Target)
                    {
                        try { TemplateResolver.CheckCategory(temporary, target, metadata, application.VersionNumber); }
                        catch (Exception e) { error = $"Revit rejected category '{target}' with this template. {e.Message}"; }
                    }
                }

                cancellation.ThrowIfCancellationRequested();
                XYZ origin = TemplateResolver.BuildOrigin(temporary, spec, metadata);
                var scene = TemplateSceneReader.Read(temporary, metadata, origin, cancellation);
                var originMm = new[] { U.ToMm(origin.X), U.ToMm(origin.Y), U.ToMm(origin.Z) };
                if (!origin.IsAlmostEqualTo(XYZ.Zero))
                    ((JArray)scene["notes"]).Add($"Build origin in the Revit template: X {originMm[0]:0.##}, Y {originMm[1]:0.##}, Z {originMm[2]:0.##} mm. Design coordinates remain relative to this origin.");
                if (metadata.ReviewRevision != TemplateResolver.ReviewRevision(resolvedPath, application.VersionNumber))
                    throw new InvalidOperationException("The template file changed during inspection. Inspect it again.");

                return new TemplateReview
                {
                    Key = key, ResolvedPath = resolvedPath, Revision = metadata.ReviewRevision, Error = error, OriginMm = originMm,
                    Result = new JObject
                    {
                        ["path"] = resolvedPath, ["category"] = metadata.Category, ["placement"] = metadata.Placement,
                        ["nativePlacement"] = metadata.NativePlacement, ["capability"] = metadata.Capability,
                        ["version"] = metadata.RevitVersion, ["error"] = error, ["scene"] = scene, ["warnings"] = new JArray(warnings),
                        ["targetCategory"] = policy == TemplateCategoryPolicy.Preserve ? metadata.Category : Categories.DisplayName(target),
                        ["targetBuiltInCategory"] = policy == TemplateCategoryPolicy.Preserve ? metadata.BuiltInCategory : target.ToString()
                    },
                };
            }
            finally { TemplateResolver.Close(temporary); }
        }

        private string RequireKnownTemplate(string path)
        {
            if (path == null || path.Length > 32767) throw new InvalidOperationException("Select an installed or custom .rft first.");
            string canonical = TemplateResolver.CanonicalPath(path);
            if (!_installedTemplates.Contains(canonical) && !_pickedTemplates.Contains(canonical))
                throw new InvalidOperationException("Select an installed template or browse to choose a custom .rft first.");
            return canonical;
        }

        private void BrowseTemplate()
        {
            using (var dlg = new System.Windows.Forms.OpenFileDialog { Filter = "Revit family template (*.rft)|*.rft", Title = "Choose a family template" })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                string path = TemplateResolver.CanonicalPath(dlg.FileName);
                _pickedTemplates.Add(path);
                Send("templatePicked", new { path, name = Path.GetFileNameWithoutExtension(path) });
            }
        }

        private async Task OpenFamilyAsync()
        {
            string path = _current?.Saved?.RfaPath ?? (_current?.Build?.Ok == true ? _current.Build.RfaPath : null);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) throw new InvalidOperationException("Create the family first.");
            await App.Dispatcher.InvokeAsync(app => ProjectOps.OpenInFamilyEditor(app, path));
        }

        /// <summary>Ask the preview for images: one (string) or one per view (array), or null after 15 s.</summary>
        private async Task<JToken> RequestSnapshotAsync(bool thumbnail = false, string[] views = null, JArray shots = null)
        {
            string id = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            Send("snapshotRequest", new { id, thumbnail, views, shots });
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(thumbnail ? 4 : 30)));
            _pending.TryRemove(id, out _);
            return done == tcs.Task ? tcs.Task.Result : null;
        }

        // ------------------------------------------------------------------ results

        private void SendResult(Draft d)
        {
            _partProposal = default;
            var standards = FirmStandards.Load(AppSettings.Load().StandardsFolder);
            _previewRevision = Guid.NewGuid().ToString("N");
            Send("result", new
            {
                revision = _previewRevision,
                spec = JObject.FromObject(d.Spec),
                targetCategory = Categories.TryGet(d.Spec.Category, d.Spec.BuiltInCategory, out var targetCategory)
                    ? Categories.DisplayName(targetCategory) : d.Spec.BuiltInCategory ?? d.Spec.Category,
                scene = PreviewScene.Build(d.Spec),
                checks = d.Checks,
                build = d.Build?.ToJson() ?? d.Saved?.BuildReport,
                saved = !string.IsNullOrWhiteSpace(d.Saved?.RfaPath),
                review = d.Review,
                familyName = standards.FamilyName(d.Spec.Category, d.Spec.Name),
                attempts = d.Attempts,
                changes = d.Changes == null || d.Changes.Empty && d.ChangeRequest == null ? null : d.Changes,
                changeRequest = d.ChangeRequest,
            });
        }

        private void SendState() => Send("state", new
        {
            busy = _cts != null, canPrevious = _history.Count > 0, hasDraft = _current != null,
            versions = _current == null ? 0 : _history.Count + 1,
        });

        private void Rename(JObject m, bool param)
        {
            if (_current == null) return;
            var spec = _current.Spec.Clone();
            if (param) SpecEdits.RenameParameter(spec, (string)m["old"], (string)m["new"]);
            else SpecEdits.RenameMaterial(spec, (string)m["old"], (string)m["new"]);
            var v = SpecValidator.Validate(spec);
            if (!v.Ok) throw new InvalidOperationException(string.Join("\n", v.Errors));
            // Renames do not change geometry; the next build or Create family applies them.
            _current.Spec = spec; _current.Validation = v; _current.Checks = SpecChecks.Run(spec, v);
            _current.Build = null;
            _current.Saved = null;
            SendResult(_current);
            SendState();
        }

        /// <summary>A slider was released: store the value in the chosen type (the preview already shows it).</summary>
        private void SetParam(JObject m)
        {
            if (_current == null) return;
            if (_cts != null) { Send("toast", new { message = "Busy — the value was not saved." }); SendResult(_current); return; }
            string typeName = (string)m["type"], name = (string)m["name"];
            var spec = _current.Spec.Clone();
            var p = spec.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (p == null || !string.IsNullOrWhiteSpace(p.Formula)) return;
            if (p.Kind == ParamKinds.YesNo)
            {
                if (m["value"]?.Type != JTokenType.Boolean) return;
                bool on = (bool)m["value"];
                var yt = spec.Types.FirstOrDefault(t => t.Name == typeName) ?? spec.Types[0];
                yt.Values[p.Name] = on;
                if (spec.Types.Count == 1) p.Value = on;
                var yv = SpecValidator.Validate(spec);
                if (!yv.Ok) { SendResult(_current); return; }
                _current = new Draft { Spec = spec, Validation = yv, Checks = SpecChecks.Run(spec, yv), Attempts = _current.Attempts, Review = _current.Review, Changes = _current.Changes, ChangeRequest = _current.ChangeRequest };
                SendResult(_current);
                SendState();
                return;
            }
            if (p.Kind == ParamKinds.Text)
            {
                string txt = m["value"]?.Type == JTokenType.Null ? "" : (string)m["value"] ?? "";
                var tt = spec.Types.FirstOrDefault(t => t.Name == typeName) ?? spec.Types[0];
                tt.Values[p.Name] = txt;
                if (spec.Types.Count == 1) p.Value = txt;
                var tv = SpecValidator.Validate(spec);
                if (!tv.Ok) { SendResult(_current); return; }
                _current = new Draft { Spec = spec, Validation = tv, Checks = SpecChecks.Run(spec, tv), Attempts = _current.Attempts, Review = _current.Review, Changes = _current.Changes, ChangeRequest = _current.ChangeRequest };
                SendResult(_current);
                return;
            }
            double value = (double?)m["value"] ?? double.NaN;
            if (double.IsNaN(value) || double.IsInfinity(value)) return;
            if (p.Kind == ParamKinds.Integer) value = Math.Round(value);
            var type = spec.Types.FirstOrDefault(t => t.Name == typeName) ?? spec.Types[0];
            type.Values[p.Name] = value;
            if (spec.Types.Count == 1) p.Value = value; // single type: keep the default in step

            var v = SpecValidator.Validate(spec);
            if (!v.Ok)
            {
                Send("toast", new { message = $"{p.Name} = {value:0.#} does not work: {v.Errors.First()}" });
                SendResult(_current); // snap the slider back
                return;
            }
            var review = _current.Review;
            _current = new Draft { Spec = spec, Validation = v, Checks = SpecChecks.Run(spec, v), Attempts = _current.Attempts, Review = review, Changes = _current.Changes, ChangeRequest = _current.ChangeRequest };
            SendResult(_current);
            SendState();
        }

        private void LoadSpec(string json, string description = null)
        {
            if (description != null) _description = description;
            _editTitle = _editPath = null; Send("editMode", new { title = (string)null });
            var spec = JsonExtract.FirstObject(json).ToObject<FamilySpec>();
            var v = SpecValidator.Validate(spec, recoverNestedLinks: true);
            if (!v.Ok) throw new InvalidOperationException("The spec is not valid:\n" + string.Join("\n", v.Errors.Take(10)));
            _mode = spec.Mode;
            _history.Clear();
            _current = new Draft { Spec = spec, Validation = v, Checks = SpecChecks.Run(spec, v) };
            SendResult(_current);
            Step("Spec loaded. Review the preview, then Create family builds it in Revit.", "done");
            SendState();
        }

        private void ExportSpec()
        {
            if (_current == null) return;
            using (var dlg = new System.Windows.Forms.SaveFileDialog { Filter = "FamilyForge spec (*.json)|*.json", FileName = U.SafeFileName(_current.Spec.Name) + ".json" })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, _current.Spec.ToJson());
                Send("toast", new { message = "Spec saved to " + dlg.FileName });
            }
        }

        // ------------------------------------------------------------------ helpers

        private static List<AiImage> ParseImages(JArray arr)
        {
            var list = new List<AiImage>();
            if (arr == null) return list;
            foreach (var r in arr)
            {
                string url = (string)r["dataUrl"];
                if (string.IsNullOrEmpty(url)) continue;
                var img = AiImage.FromDataUrl((string)r["name"] ?? "reference.png", url);
                if (img.Bytes.Length > 15 * 1024 * 1024) throw new InvalidOperationException($"'{img.Name}' is larger than 15 MB.");
                list.Add(img);
            }
            if (list.Count > 8) throw new InvalidOperationException("Attach at most 8 references.");
            return list;
        }

        private void BrowseFolder(string target, string current)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = Directory.Exists(current) ? current : "" })
            {
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    Send("folder", new { target, path = dlg.SelectedPath });
            }
        }

        private void OpenInBrowser(string typeName)
        {
            if (_current == null) return;
            string dir = Path.Combine(Path.GetTempPath(), "FamilyForge", "previews", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            // One self-contained file: browsers refuse local ES-module imports from file:// pages.
            var data = new JObject { ["scene"] = PreviewScene.Build(_current.Spec), ["type"] = typeName };
            string previewCode = WebAssets.GetBytes("viewer-preview.js") != null
                ? WebAssets.GetText("viewer-preview.js")
                : WebAssets.GetText("preview.js");
            string html = WebAssets.GetText("viewer.html")
                .Replace("/*__STYLES__*/", WebAssets.GetText("styles.css"))
                .Replace("//__GEOM__", WebAssets.GetText("geom.js"))
                .Replace("//__PREVIEW__", previewCode)
                .Replace("//__DATA__", "window.FF_DATA = " + data.ToString(Formatting.None).Replace("</", "<\\/") + ";");
            string file = Path.Combine(dir, "preview.html");
            File.WriteAllText(file, html);
            OpenFile(file);
        }

        /// <summary>Only web links (update page, help) open in the browser.</summary>
        private static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        private static void OpenFile(string path)
        {
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }
}


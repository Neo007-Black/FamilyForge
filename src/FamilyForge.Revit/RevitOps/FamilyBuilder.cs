using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    public class BuildOptions
    {
        public bool Imperial { get; set; }
        public bool SimplifiedPlan { get; set; }
        /// <summary>Join voids to the solids they overlap. Off: voids are left in place for the user to cut in Revit.</summary>
        public bool CutVoids { get; set; }
        /// <summary>Final destination; null = temporary build for review.</summary>
        public string SaveFolder { get; set; }
        public string FileName { get; set; }
        public bool ExportImage { get; set; } = true;
        /// <summary>Build from this .rft instead of the category default.</summary>
        public string TemplatePath { get; set; }
        internal string ReviewedTemplateRevision { get; set; }
        internal bool ReviewedTemplateWasAutomatic { get; set; }
        internal double[] ReviewedOriginMm { get; set; }
        /// <summary>Build into this open family document (the user's own template); it is never closed.</summary>
        public Document TargetDocument { get; set; }
        public TemplateCategoryPolicy CategoryPolicy { get; set; }
        public bool AllowGenericTemplateFallback { get; set; } = true;
        public bool TestParametrics { get; set; }
        internal bool NestedComponent { get; set; }
    }

    public class BuildReport
    {
        public bool Ok { get; set; }
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public List<string> Passed { get; } = new List<string>();
        public List<string> FlexPassed { get; } = new List<string>();
        public List<string> FlexFailures { get; } = new List<string>();
        public List<string> FlexSkipped { get; } = new List<string>();
        public List<string> FlexPartChecks { get; } = new List<string>();
        public List<string> FlexFixedParts { get; } = new List<string>();
        public List<string> FlexUnverifiedParts { get; } = new List<string>();
        /// <summary>Voids left for the user to cut in Revit: "void → solids".</summary>
        public List<string> ToCut { get; } = new List<string>();
        public string RfaPath { get; set; }
        public long FileBytes { get; set; }
        public int FormCount { get; set; }
        public int ParameterCount { get; set; }
        public int TypeCount { get; set; }
        public int LockedFaces { get; set; }
        public byte[] ImagePng { get; set; }
        public string Template { get; set; }
        /// <summary>Overall size of the built solids for the first type, measured in Revit: width (X), depth (Y), height (Z) in mm. Null if nothing solid was measured.</summary>
        public double[] MeasuredSize { get; set; }

        public JArray FlexChecks { get; } = new JArray();
        public JArray ProjectChecks { get; } = new JArray();
        internal string Placement { get; set; }
        internal string BuiltInCategory { get; set; }

        public JObject ToJson() => new JObject
        {
            ["ok"] = Ok, ["errors"] = new JArray(Errors), ["warnings"] = new JArray(Warnings), ["passed"] = new JArray(Passed), ["toCut"] = new JArray(ToCut),
            ["fileBytes"] = FileBytes, ["formCount"] = FormCount, ["parameterCount"] = ParameterCount, ["typeCount"] = TypeCount,
            ["lockedFaces"] = LockedFaces, ["template"] = Template, ["rfaPath"] = RfaPath, ["flexChecks"] = FlexChecks, ["projectChecks"] = ProjectChecks,
            ["flexPassed"] = new JArray(FlexPassed), ["flexFailures"] = new JArray(FlexFailures), ["flexSkipped"] = new JArray(FlexSkipped),
            ["flexPartChecks"] = new JArray(FlexPartChecks), ["flexFixedParts"] = new JArray(FlexFixedParts), ["flexUnverifiedParts"] = new JArray(FlexUnverifiedParts),
        };
    }

    /// <summary>
    /// Spec → .rfa. Parametric: reference planes, labelled dimensions, EQ, native extrusions aligned and locked to planes.
    /// Complex: GeometryCreationUtilities solids (voids subtracted) as FreeFormElements.
    /// Must run on Revit's API thread (inside the dispatcher) with no open transaction.
    /// </summary>
    public sealed partial class FamilyBuilder
    {
        private Application _app;
        private FamilySpec _spec; // replaced once by Flex.Prepare in Parametric mode
        private readonly BuildOptions _opt;
        private readonly BuildReport _rep = new BuildReport();

        private Document _doc;
        private FamilyManager _fm;
        private View _plan, _front;
        private readonly Dictionary<string, Reference> _planeRefs = new Dictionary<string, Reference>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FamilyParameter> _params = new Dictionary<string, FamilyParameter>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ElementId> _materials = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
        private readonly List<(SolidSpec spec, GenericForm form)> _forms = new List<(SolidSpec, GenericForm)>();
        /// <summary>Native forms of each resolved copy ("id", "id#2", …), for labelled arrays.</summary>
        private readonly Dictionary<string, List<GenericForm>> _copyForms = new Dictionary<string, List<GenericForm>>(StringComparer.OrdinalIgnoreCase);
        private SpecResolver _res;
        private double[] _extMin = { -500, -500, 0 }, _extMax = { 500, 500, 1000 };
        private double[] _templateOriginMm = new double[3];
        private bool _ownsDoc = true;
        private readonly Dictionary<string, ReferencePlane> _templatePlanes = new Dictionary<string, ReferencePlane>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The ReferencePlane behind each spec plane name (for fresh references after regeneration).</summary>
        private readonly Dictionary<string, ReferencePlane> _planeElems = new Dictionary<string, ReferencePlane>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Repeated solids turned into nested line-based arrays, kept to rebuild as geometry if the nested route fails.</summary>
        private readonly HashSet<string> _placedNested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ElementId>> _flexNestedElements = new Dictionary<string, List<ElementId>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _radialPatternGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<HorizontalCopy>> _horizontalCopyPlans = new Dictionary<string, List<HorizontalCopy>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _horizontalVisibility = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ElementId> _flexArrayIds = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, List<ElementId>> _flexSymbolElements = new Dictionary<int, List<ElementId>>();
        private readonly Dictionary<int, NativeSymbolMeasurement> _flexSymbolSnapshots = new Dictionary<int, NativeSymbolMeasurement>();
        private bool _flexSymbolComponent;
        private readonly Dictionary<string, SolidSpec> _lineArrayOriginals = new Dictionary<string, SolidSpec>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _labelledParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _isOpeningTemplate;
        private readonly HashSet<long> _templateFormIds = new HashSet<long>();
        private readonly HashSet<string> _templateEqKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _automaticDimensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _shapeDimensionParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _constrainedProfileSolids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private FamilySpec _beforeAutomaticDimensions;
        private bool _retryWithoutAutomaticDimensions;
        private bool _skipAutomaticDimensions;

        private double ShortTolFt => Math.Max(_app != null ? _app.ShortCurveTolerance * 1.15 : 0.00295, U.Mm(0.9));

        private double ShiftedOffset(string planeName, int axis) =>
            _res.PlaneOffset(planeName) + _templateOriginMm[axis];

        private XYZ AtTemplatePoint(double[] point) =>
            U.P(point[0] + _templateOriginMm[0], point[1] + _templateOriginMm[1], point[2] + _templateOriginMm[2]);

        public FamilyBuilder(Application app, FamilySpec spec, BuildOptions opt)
        {
            _app = app; _spec = spec.Clone(); _opt = opt ?? new BuildOptions();
        }

        internal void Prepare()
        {
            var v = SpecValidator.Validate(_spec, recoverNestedLinks: true);
            if (!v.Ok) { _rep.Errors.AddRange(v.Errors); return; }
            _rep.Warnings.AddRange(v.Warnings.Where(w => w.StartsWith("Nested '", StringComparison.Ordinal)));
            Lookups.MarkInstance(_spec);
            Nested.PropagateInstance(_spec);   // Revit refuses type formulas that use instance parameters
            if (_spec.Mode == SpecModes.Parametric) _beforeAutomaticDimensions = _spec;
            var nestedHardware = HardwareNesting.Prepare(_spec, _opt.NestedComponent);
            if (!ReferenceEquals(nestedHardware, _spec))
            {
                var checkedHardware = SpecValidator.Validate(nestedHardware);
                if (!checkedHardware.Ok) { _rep.Errors.AddRange(checkedHardware.Errors); return; }
                _spec = nestedHardware;
            }
            try { PlanHorizontalCopies(); }
            catch (FormatException e) { _rep.Errors.Add(e.Message); return; }
            if (_spec.Mode == SpecModes.Parametric)
            {
                // Curved parts flex through driven planes their flat faces lock to (see Flex).
                // Outlines, curved parts and faces given as expressions flex through driven planes (see Flex).
                // Box faces and part ends only get planes (no FlexLock), so a changed plane count also counts.
                if (!_skipAutomaticDimensions)
                {
                    var placements = _horizontalCopyPlans.SelectMany(kv => kv.Value.Select(c => (id: kv.Key, placement: c.Placement)));
                    var prepared = Flex.Prepare(_spec, out var locks, placements);
                    if (locks.Count > 0 || prepared.Planes.Count != _spec.Planes.Count)
                    {
                        Nested.PropagateInstance(prepared);
                        var v2 = SpecValidator.Validate(prepared);
                        if (v2.Ok)
                        {
                            _automaticDimensions.UnionWith(prepared.Dimensions.Skip(_spec.Dimensions.Count).Select(d => d.Param));
                            _spec = prepared;
                            _flexLocks = locks;
                        }
                        else
                        {
                            _rep.Warnings.Add("Parts sized by formulas will not flex: " + v2.Errors.First());
                            PlanHorizontalCopies();
                        }
                    }
                }
                // Repeats whose count follows a parameter: nested line-based families arrayed in the host (see LineArrays).
                var arrayed = LineArrays.Prepare(_spec, out var made);
                if (made.Count > 0)
                {
                    var v3 = SpecValidator.Validate(arrayed);
                    if (v3.Ok)
                    {
                        foreach (var id in made) _lineArrayOriginals[id] = _spec.Solids.First(x => x.Id == id);
                        _spec = arrayed;
                    }
                    else _rep.Warnings.Add("Repeated parts stay as geometry arrays: " + v3.Errors.First());
                }
            }
            _res = new SpecResolver(_spec, _spec.Types[0]);
            ComputeExtents();
        }

        public BuildReport Build() => Build(_app);

        internal BuildReport Build(Application app)
        {
            var report = BuildOnce(app);
            if (!_retryWithoutAutomaticDimensions) return report;

            var retry = new FamilyBuilder(app, _beforeAutomaticDimensions, _opt) { _skipAutomaticDimensions = true };
            var fallback = retry.BuildOnce(app);
            if (fallback.Ok)
                fallback.Warnings.Insert(0, "Revit rejected automatic formula-driven dimensions. The family was built with its explicit constraints. Affected sizes and offsets stay as built.");
            return fallback.Ok ? fallback : report;
        }

        private BuildReport BuildOnce(Application app)
        {
            if (_res == null && _rep.Errors.Count == 0) Prepare();
            if (_rep.Errors.Count > 0) return _rep;
            _app = app;
            BuiltInCategory target = BuiltInCategory.INVALID;
            TemplateMetadata templateMetadata = null;
            if (_opt.TargetDocument != null)
            {
                if (!_opt.TargetDocument.IsFamilyDocument) { _rep.Errors.Add("The active document is not a family. Open a family template first."); return _rep; }
                _doc = _opt.TargetDocument;
                _ownsDoc = false;
                _rep.Template = "Open family: " + _doc.Title;
            }
            else
            {
                try
                {
                    target = TemplateResolver.TargetCategory(_spec);
                    _doc = TemplateResolver.OpenForBuild(_app, _spec, target, _opt, _rep.Warnings, out string template, out templateMetadata);
                    _rep.Template = Path.GetFileName(template);
                }
                catch (Exception e) { _rep.Errors.Add(e.Message); return _rep; }
            }
            try
            {
                _fm = _doc.FamilyManager;

                using (var t = new Transaction(_doc, "FamilyForge build"))
                {
                    var q = QuietFailures.Attach(t);
                    t.Start();
                    try
                    {
                        if (_spec.EditExisting)
                        {
                            DeleteExistingElements();
                            DeleteExistingTypes();
                            DeleteExistingParameters();
                        }
                        FindViews(templateMetadata);
                        if (_ownsDoc)
                        {
                            if (_opt.CategoryPolicy == TemplateCategoryPolicy.Target) SetCategory(target);
                            else _rep.Passed.Add($"Kept the template's category ({templateMetadata.Category}).");
                        }
                        else if (_spec.EditExisting && (!string.IsNullOrWhiteSpace(_spec.BuiltInCategory) ||
                            (!string.IsNullOrWhiteSpace(_spec.Category) && !string.Equals(_spec.Category, _doc.OwnerFamily.FamilyCategory?.Name, StringComparison.OrdinalIgnoreCase))))
                        {
                            SetCategory(TemplateResolver.TargetCategory(_spec));
                        }
                        else _rep.Passed.Add($"Kept the open family's category ({_doc.OwnerFamily.FamilyCategory?.Name}).");
                        SetPartType();
                        SetFamilyBehavior(templateMetadata);
                        if (_ownsDoc) VerifyTemplateResult(target, templateMetadata);
                        CreateMaterials();
                        CreateParameters();
                        SetTypeValues(_spec.Types[0], first: true);
                        ApplyParameterFormulas();
                        ApplyTemplateFrameMaterials();
                        ImportLookups();
                        if (_spec.Mode == SpecModes.Parametric)
                        {
                            _doc.Regenerate();
                            CreatePlanes(_opt.ReviewedOriginMm != null && templateMetadata?.Placement == "wall based");
                            _doc.Regenerate();
                            foreach (var kv in _planeElems) _planeRefs[kv.Key] = kv.Value.GetReference();
                            CreateDimensions();
                            _doc.Regenerate();
                        }
                        else if (_isOpeningTemplate)
                        {
                            _doc.Regenerate();
                        }
                        if (TwoD.Is2D(_spec)) Draw2D();
                        else
                        {
                            CreateSolids();
                            _doc.Regenerate();
                            if (_spec.Mode == SpecModes.Parametric) { LockFaces(); LockCurvedFaces(); }
                            CutVoids();
                            ApplyVisibility();
                            SetSubcategories();
                            // Last among the edits to forms: Revit groups array members, and grouped members can't be changed afterwards.
                            if (_spec.Mode == SpecModes.Parametric) ArrayRepeats();
                            if (_opt.SimplifiedPlan) SimplifyPlan();
                            if (!PlanSymbols.AsComponent(_spec)) DrawSymbols();
                            CreateConnectors();
                        }
                        if (_ownsDoc) VerifyTemplateResult(target, templateMetadata);
                    }
                    catch (Exception e)
                    {
                        _rep.Errors.Add($"Build stopped: {e.Message}");
                        if (t.RollBack() == TransactionStatus.RolledBack)
                            MarkAutomaticDimensionRetry(_rep.Errors);
                        return _rep;
                    }
                    var status = t.Commit();
                    if (status != TransactionStatus.Committed)
                    {
                        _rep.Errors.AddRange(q.Errors.Count > 0 ? q.Errors : new List<string> { "Revit rolled the build back." });
                        if (status == TransactionStatus.RolledBack)
                            MarkAutomaticDimensionRetry(q.Errors);
                        return _rep;
                    }
                    _rep.Warnings.AddRange(q.Warnings.Distinct());
                }

                // Components are built only now: building another family document while this one is being set up
                // left its plane references unusable for dimensions.
                PlaceComponents(BuildComponents());
                if (PlanSymbols.AsComponent(_spec)) PlaceSymbolComponent();
                FallbackSolids(_lineArrayOriginals.Keys.Where(id => !_placedNested.Contains(id)).ToList());
                FlexTypes();
                if (_opt.TestParametrics && _spec.Mode == SpecModes.Parametric)
                {
                    var forms = _forms.Where(f => f.form.IsValidObject)
                        .GroupBy(f => f.spec.Id, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Select(f => f.form.Id).ToList(), StringComparer.OrdinalIgnoreCase);
                    new ParametricFlexTester(_doc, _beforeAutomaticDimensions ?? _spec, forms,
                        _flexNestedElements, _flexArrayIds, _radialPatternGroups, _flexSymbolElements, _flexSymbolSnapshots, _flexSymbolComponent,
                        _templateOriginMm, ShortTolFt, _opt.CutVoids, _rep).Run();
                }
                Measure();
                MeasureSize();
                if (_ownsDoc && templateMetadata != null)
                {
                    _rep.Placement = templateMetadata.Placement;
                    _rep.BuiltInCategory = _opt.CategoryPolicy == TemplateCategoryPolicy.Target
                        ? target.ToString() : templateMetadata.BuiltInCategory;
                }
                if (_opt.ExportImage) _rep.ImagePng = TryExportImage();
                Save();
                _rep.Ok = _rep.Errors.Count == 0;
                return _rep;
            }
            finally
            {
                // Never leave a windowless family document open: Revit's Edit Family would then do nothing.
                try { if (_ownsDoc && _doc != null && _doc.IsValidObject && !_doc.Close(false)) _rep.Warnings.Add("The build document could not be closed."); }
                catch (Exception e) { _rep.Warnings.Add("The build document could not be closed: " + e.Message); }
            }
        }

        private void MarkAutomaticDimensionRetry(IEnumerable<string> errors)
        {
            _retryWithoutAutomaticDimensions = !_skipAutomaticDimensions && _beforeAutomaticDimensions != null &&
                errors.Any(error => _automaticDimensions.Concat(_shapeDimensionParameters)
                    .Any(name => error.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        // ------------------------------------------------------------------ nested families

        private sealed class Component
        {
            public NestedSpec Nested;
            public string RfaPath;
            public FamilySpec Spec;
            /// <summary>Placed only when the component with the same id could not be.</summary>
            public bool IsFallback;
            public bool HasFallback;
            public List<HorizontalCopy> HorizontalCopies;
        }

        private sealed class HorizontalCopy
        {
            public PlacementSpec Placement;
            public JToken CountExpression;
            public int Count;
            public string Axis;
            public double Angle;
        }

        /// <summary>
        /// Build each nested component as its own family (before the host transaction, in a separate document).
        /// Parameters the host drives become instance parameters, so each placement can follow the host.
        /// </summary>
        private List<Component> BuildComponents()
        {
            var list = new List<Component>();
            var fallbacks = new List<Component>();
            foreach (var n0 in _spec.Nested ?? new List<NestedSpec>())
            {
                var horizontal = n0.Placements.Where(p => p.Along == null && p.Repeat?.IsCircular == true &&
                    !string.Equals(p.Repeat.Axis, "z", StringComparison.OrdinalIgnoreCase)).ToList();
                if (horizontal.Count > 0)
                {
                    list.AddRange(BuildHorizontalComponents(n0));
                    if (horizontal.Count < n0.Placements.Count)
                    {
                        var remaining = JObject.FromObject(n0).ToObject<NestedSpec>();
                        remaining.Placements = n0.Placements.Except(horizontal).ToList();
                        var other = BuildComponent(remaining, false);
                        if (other != null) list.Add(other);
                    }
                }
                else
                {
                    var c = BuildComponent(n0, false);
                    if (c != null) { c.HasFallback = n0.Fallback != null; list.Add(c); }
                }
                if (n0.Fallback != null)
                {
                    var f = BuildComponent(n0.Fallback, true);
                    if (f != null) fallbacks.Add(f);
                }
            }
            list.AddRange(fallbacks);   // after every first choice, so each is tried only when its first choice wasn't placed
            return list;
        }

        private void PlanHorizontalCopies()
        {
            _horizontalCopyPlans.Clear();
            var resolver = new SpecResolver(_spec, _spec.Types[0]);
            foreach (var n in _spec.Nested ?? new List<NestedSpec>())
            {
                var copies = new List<HorizontalCopy>();
                foreach (var placement in n.Placements.Where(p => p.Along == null && p.Repeat?.IsCircular == true &&
                    !string.Equals(p.Repeat.Axis, "z", StringComparison.OrdinalIgnoreCase)))
                {
                    if (placement.Rotation != null && Math.Abs(resolver.Eval(placement.Rotation, false)) > 1e-9)
                        throw new FormatException($"Nested '{n.Id}': use the local geometry orientation for a horizontal circular pattern instead of an additional Z rotation.");
                    bool dynamic = _spec.Mode == SpecModes.Parametric && !IsPlainNumber(placement.Repeat.Count);
                    var counts = dynamic ? RadialPatterns.Counts(_spec, placement.Repeat)
                        : new[] { (int)Math.Round(resolver.Eval(placement.Repeat.Count, false)) };
                    foreach (int count in counts)
                    {
                        var variant = JObject.FromObject(placement).ToObject<PlacementSpec>();
                        variant.Repeat.Count = count;
                        foreach (var spot in Nested.Spots(new NestedSpec { Id = n.Id, Placements = new List<PlacementSpec> { variant } }, resolver))
                            copies.Add(new HorizontalCopy { Placement = RadialPatterns.OrientedPlacement(_spec, placement, spot.radialDeg),
                                Axis = placement.Repeat.Axis, Angle = Math.Round(spot.radialDeg, 8), Count = count,
                                CountExpression = dynamic ? placement.Repeat.Count : null });
                    }
                }
                if (copies.Count > 0) _horizontalCopyPlans[n.Id] = copies;
            }
        }

        /// <summary>Horizontal rotation is prohibited for some level-based nested families even with Always Vertical
        /// cleared. Bake each distinct angular orientation into a linked nested family, then select fixed layouts
        /// by count. This keeps every nut genuinely nested and avoids rotating a hosted Revit instance.</summary>
        private List<Component> BuildHorizontalComponents(NestedSpec n)
        {
            var components = new List<Component>();
            foreach (var group in _horizontalCopyPlans[n.Id].GroupBy(c => (c.Axis, c.Angle)))
            {
                var oriented = JObject.FromObject(n).ToObject<NestedSpec>();
                oriented.Spec = RadialPatterns.OrientedComponent(n.Spec, group.Key.Axis, group.Key.Angle);
                oriented.Spec.Name += $" Radial {group.Key.Axis} {group.Key.Angle:0.########}";
                oriented.Spec.Shared = false;
                oriented.Spec = RadialPatterns.CenterProfileComponents(oriented.Spec, group.Key.Axis);
                oriented.Placements = group.Select(c => c.Placement).ToList();
                var built = BuildComponent(oriented, false, preserveNested: true);
                if (built == null) continue;
                built.HorizontalCopies = group.ToList();
                components.Add(built);
            }
            return components;
        }

        private Component BuildComponent(NestedSpec n, bool isFallback, bool preserveNested = false)
        {
            {
                var sub = n.Spec.Clone();
                if (!preserveNested && !LineArrays.IsArrayFamily(sub)) sub.Nested = null;   // generated assemblies keep their linked items
                if (sub.Mode == SpecModes.Parametric && n.Placements.Any(p => p.Along == null && p.Repeat == null &&
                    p.At?.Count == 3 && p.At[2]?.Type == JTokenType.String && _res.IsPlane(p.At[2].Value<string>())))
                {
                    if (!sub.Planes.Any(p => p.Name == NestedOriginZ))
                        sub.Planes.Add(new PlaneSpec { Name = NestedOriginZ, Axis = "z", Offset = 0 });
                }
                sub.Types = new List<TypeSpec> { Nested.SubType(n, _res) };
                foreach (var key in (n.Values ?? new Dictionary<string, JToken>()).Keys)
                {
                    var p = sub.Parameters.FirstOrDefault(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase));
                    if (p == null) continue;
                    p.Instance = true;
                    if (p.Kind == ParamKinds.Integer)
                    {
                        var values = RadialPatterns.Counts(_spec, new RepeatSpec { Count = n.Values[key] });
                        if (values.Count > 0) { p.Min = values.Min(); p.Max = values.Max(); }
                    }
                }
                // Inactive radial layouts are construction alternatives within the parent, never separately scheduled hardware.
                if (n.Placements.Any(p => p.Repeat?.IsCircular == true && !IsPlainNumber(p.Repeat.Count)))
                    sub.Shared = false;
                // A nut or other component arrayed around a horizontal flange axis must be allowed to tilt.
                // The Generic Model family template has Always Vertical enabled by default in Revit 2019.
                if (n.Placements.Any(p => p.Along == null && p.Repeat?.IsCircular == true &&
                    !string.Equals(p.Repeat.Axis, "z", StringComparison.OrdinalIgnoreCase)))
                {
                    sub.AlwaysVertical = false;
                    if (string.IsNullOrEmpty(sub.TemplateKind)) sub.WorkPlaneBased = false;
                }
                Nested.PropagateInstance(sub);   // a formula that uses an instance parameter must be one too (array Count = round(Length / Spacing))
                var opt = new BuildOptions
                {
                    Imperial = _opt.Imperial, ExportImage = false, SimplifiedPlan = false, CutVoids = _opt.CutVoids,
                    NestedComponent = true,
                    SaveFolder = Path.Combine(Path.GetTempPath(), "FamilyForge", "nested", Guid.NewGuid().ToString("N")),
                    FileName = string.IsNullOrWhiteSpace(sub.Name) ? n.Id : sub.Name,
                };
                var rep = new FamilyBuilder(_app, sub, opt).Build();
                foreach (var w in rep.Warnings) _rep.Warnings.Add($"Nested '{n.Id}': {w}");
                if (!rep.Ok || rep.RfaPath == null)
                {
                    _rep.Warnings.Add($"Nested '{n.Id}'{(isFallback ? " (fallback)" : "")} was not built: {string.Join("; ", rep.Errors)}");
                    return null;
                }
                return new Component { Nested = n, RfaPath = rep.RfaPath, Spec = sub, IsFallback = isFallback };
            }
        }

        /// <summary>
        /// A line-based component on a face of a host solid (placement "onFace"/"faceSide"): Revit's API refuses to host
        /// one on a reference plane or level. The line runs along the placement's axis for its length. When the component
        /// faces the wrong way (placement "facing"), the line is drawn the other way round. Its ends are then locked to the
        /// host planes "from" and "to", so its length (and an array inside it) follows the host.
        /// </summary>
        private FamilyInstance PlaceLineBased(string id, PlacementSpec pl, double[] atMm, FamilySymbol symbol)
        {
            int k = SpecResolver.AxisIndex(pl.Along);
            double len = _res.Eval(pl.Length, false);
            var start = U.P(atMm[0], atMm[1], atMm[2]);
            var end = start + U.Axis(k) * U.Mm(len);
            var face = HostFace(pl, start, end)
                ?? throw new InvalidOperationException(string.IsNullOrEmpty(pl.OnFace)
                    ? "Revit can only host a line based family on a face here, and none was given"
                    : $"the {pl.FaceSide} face of '{pl.OnFace}' doesn't hold the whole line");
            var inst = _doc.FamilyCreate.NewFamilyInstance(face, Line.CreateBound(start, end), symbol);
            bool reversed = false;
            if (!string.IsNullOrEmpty(pl.Facing))
            {
                _doc.Regenerate();
                var want = FacingVector(pl.Facing);
                if (inst.FacingOrientation.DotProduct(want) < -0.5)
                {
                    _doc.Delete(inst.Id);
                    inst = _doc.FamilyCreate.NewFamilyInstance(face, Line.CreateBound(end, start), symbol);
                    reversed = true;
                    _doc.Regenerate();
                }
                if (inst.FacingOrientation.DotProduct(want) < 0.5)
                    throw new InvalidOperationException($"it faces ({inst.FacingOrientation.X:0.#}, {inst.FacingOrientation.Y:0.#}, {inst.FacingOrientation.Z:0.#}), not {pl.Facing}");
            }
            LockLineEnds(id, pl, inst, reversed, k == 2 ? _front : _plan);
            return inst;
        }

        /// <summary>The planar face of solid "onFace" on side "faceSide" that holds both line ends.</summary>
        private Face HostFace(PlacementSpec pl, XYZ start, XYZ end)
        {
            if (string.IsNullOrEmpty(pl.OnFace) || string.IsNullOrEmpty(pl.FaceSide)) return null;
            var normal = FacingVector(pl.FaceSide);
            var opt = new Options { ComputeReferences = true };
            foreach (var (spec, form) in _forms.Where(f => f.spec.Id == pl.OnFace))
                foreach (var solid in (form.get_Geometry(opt) ?? Enumerable.Empty<GeometryObject>()).OfType<Solid>())
                    foreach (Face f in solid.Faces)
                    {
                        if (!(f is PlanarFace pf) || pf.FaceNormal.DotProduct(normal) < 0.999) continue;
                        var a = pf.Project(start); var b = pf.Project(end);
                        if (a != null && b != null && a.Distance < 1e-6 && b.Distance < 1e-6) return pf;
                    }
            return null;
        }

        /// <summary>A point-placed array family: lock its start plane (Left/Front/Bottom) to the host plane "from".</summary>
        private void LockStart(string id, string from, FamilyInstance inst)
        {
            var axis = SpecValidator.PlaneAxisOf(_spec, from);
            var type = axis == "x" ? FamilyInstanceReferenceType.Left : axis == "y" ? FamilyInstanceReferenceType.Front : FamilyInstanceReferenceType.Bottom;
            try
            {
                _doc.Regenerate();
                var r = inst.GetReferences(type).FirstOrDefault() ?? throw new InvalidOperationException($"it has no {type} reference");
                var a = _doc.FamilyCreate.NewAlignment(axis == "z" ? _front : _plan, PlaneRef(from), r);
                a.IsLocked = true;
                _rep.Passed.Add($"Nested '{id}': start locked to '{from}', so it follows the host.");
            }
            catch (Exception e) { _rep.Warnings.Add($"Nested '{id}': its start could not be locked to '{from}' ({e.Message}), so it stays where it was placed."); }
        }

        private const string NestedOriginZ = "FF Nested Origin Z";

        /// <summary>Align the nested component's insertion references to the host's formula-driven planes.</summary>
        private void LockNestedOrigin(string id, PlacementSpec placement, FamilyInstance inst, double rotation)
        {
            if (_spec.Mode != SpecModes.Parametric || placement.Along != null || placement.Repeat != null) return;
            for (int axis = 0; axis < 3; axis++)
            {
                if (placement.At?[axis]?.Type != JTokenType.String) continue;
                string plane = placement.At[axis].Value<string>();
                if (!_planeRefs.ContainsKey(plane) || SpecValidator.PlaneAxisOf(_spec, plane) != "xyz"[axis].ToString()) continue;
                if (placement.From != null && SpecValidator.PlaneAxisOf(_spec, placement.From) == "xyz"[axis].ToString()) continue;
                try
                {
                    _doc.Regenerate();
                    Reference reference;
                    if (axis == 2) reference = inst.GetReferenceByName(NestedOriginZ);
                    else
                    {
                        double quarter = rotation / 90;
                        if (Math.Abs(quarter - Math.Round(quarter)) > 1e-6)
                            throw new InvalidOperationException("the rotated component origin does not have a parallel reference");
                        bool swap = Math.Abs((int)Math.Round(quarter) % 2) == 1;
                        var type = (axis == 0) != swap ? FamilyInstanceReferenceType.CenterLeftRight : FamilyInstanceReferenceType.CenterFrontBack;
                        reference = inst.GetReferences(type).FirstOrDefault();
                    }
                    if (reference == null) throw new InvalidOperationException("the insertion reference is unavailable");
                    _doc.FamilyCreate.NewAlignment(axis == 2 ? _front : _plan, PlaneRef(plane), reference).IsLocked = true;
                    _rep.Passed.Add($"Nested '{id}': insertion locked to '{plane}'.");
                }
                catch (Exception e) { _rep.Warnings.Add($"Nested '{id}': insertion could not be locked to '{plane}' ({e.Message})."); }
            }
        }

        private void RemoveFamily(Family fam)
        {
            if (fam == null) return;
            using (var t = new Transaction(_doc, "FamilyForge: unused component"))
            {
                try { t.Start(); _doc.Delete(fam.Id); t.Commit(); }
                catch { if (t.HasStarted() && !t.HasEnded()) t.RollBack(); }
            }
        }

        private static XYZ FacingVector(string facing)
        {
            string f = facing.Trim().ToLowerInvariant();
            double sign = f.StartsWith("-") ? -1 : 1;
            return U.Axis(SpecResolver.AxisIndex(f.TrimStart('+', '-'))) * sign;
        }

        /// <summary>Lock the line-based component's Left (line start) and Right (line end) planes to the host planes.</summary>
        private void LockLineEnds(string id, PlacementSpec pl, FamilyInstance inst, bool reversed, View view)
        {
            if (string.IsNullOrEmpty(pl.From) || string.IsNullOrEmpty(pl.To)) return;
            var left = inst.GetReferences(FamilyInstanceReferenceType.Left).FirstOrDefault();
            var right = inst.GetReferences(FamilyInstanceReferenceType.Right).FirstOrDefault();
            if (left == null || right == null)
            {
                _rep.Warnings.Add($"Nested '{id}': the line based family has no Left/Right references, so its length stays fixed.");
                return;
            }
            var ends = reversed ? new[] { (plane: pl.From, end: right), (plane: pl.To, end: left) }
                                : new[] { (plane: pl.From, end: left), (plane: pl.To, end: right) };
            int locked = 0;
            foreach (var (plane, end) in ends)
            {
                try
                {
                    var a = _doc.FamilyCreate.NewAlignment(view, PlaneRef(plane), end);
                    a.IsLocked = true;
                    locked++;
                }
                catch (Exception e) { _rep.Warnings.Add($"Nested '{id}': its line end could not be locked to '{plane}' ({e.Message}), so its length stays fixed."); }
            }
            if (locked == 2) _rep.Passed.Add($"Nested '{id}': line ends locked to '{pl.From}' and '{pl.To}', so it follows the host.");
        }

        /// <summary>When a nested line-based array could not be made, build the original repeated solids as geometry instead.</summary>
        private void FallbackSolids(IEnumerable<string> ids)
        {
            var list = ids.Where(_lineArrayOriginals.ContainsKey).Select(id => _lineArrayOriginals[id]).ToList();
            if (list.Count == 0) return;
            var keep = _spec.Solids;
            using (var t = new Transaction(_doc, "FamilyForge: repeated parts"))
            {
                t.Start();
                try
                {
                    _spec.Solids = list;
                    CreateSolids();
                    _doc.Regenerate();
                    ArrayRepeats();
                    t.Commit();
                    _rep.Warnings.Add($"Built {string.Join(", ", list.Select(x => x.Id))} as a geometry array instead of nested families.");
                }
                catch (Exception e)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    _rep.Warnings.Add($"Repeated parts {string.Join(", ", list.Select(x => x.Id))} could not be built: {e.Message}");
                }
                finally { _spec.Solids = keep; }
            }
        }

        /// <summary>Load each component (outside any transaction), place it, and link its parameters to the host's.</summary>
        private void PlaceComponents(List<Component> components)
        {
            foreach (var c in components)
            {
                var n = c.Nested;
                if (c.IsFallback && _placedNested.Contains(n.Id)) continue;   // its first choice was placed
                Family fam = null;
                string loadError = null;
                // Preferred: open the component and load it into this family (the way nested families are loaded by hand).
                Document sub = null;
                try
                {
                    sub = _app.OpenDocumentFile(c.RfaPath);
                    fam = sub.LoadFamily(_doc, new OverwriteLoadOptions());
                }
                catch (Exception e) { loadError = e.Message; }
                finally { try { sub?.Close(false); } catch { } }
                // Fallback: load the file by path.
                if (fam == null)
                {
                    try
                    {
                        if (!_doc.LoadFamily(c.RfaPath, new OverwriteLoadOptions(), out fam) || fam == null)
                            fam = new FilteredElementCollector(_doc).OfClass(typeof(Family)).Cast<Family>()
                                .FirstOrDefault(f => string.Equals(f.Name, Path.GetFileNameWithoutExtension(c.RfaPath), StringComparison.OrdinalIgnoreCase));
                    }
                    catch (Exception e) { loadError = (loadError == null ? "" : loadError + "; ") + e.Message; }
                }
                if (fam == null)
                {
                    _rep.Warnings.Add($"Nested '{n.Id}' could not be loaded from {Path.GetFileName(c.RfaPath)}" + (loadError == null ? "." : $": {loadError}"));
                    continue;
                }


                using (var t = new Transaction(_doc, "Nested " + n.Id))
                {
                    var q = QuietFailures.Attach(t);
                    t.Start();
                    int placed = 0, linked = 0;
                    int previousLinkFailures = _rep.FlexFailures.Count;
                    var flexElements = new List<ElementId>();
                    try
                    {
                        var symbol = fam.GetFamilySymbolIds().Select(id => _doc.GetElement(id)).OfType<FamilySymbol>().First();
                        if (!symbol.IsActive) { symbol.Activate(); _doc.Regenerate(); }
                        var hostParams = new Dictionary<string, FamilyParameter>(StringComparer.OrdinalIgnoreCase);
                        if (c.HorizontalCopies != null)
                        {
                            var result = PlaceHorizontalCopies(c, symbol, hostParams, flexElements);
                            placed += result.placed; linked += result.linked;
                            _placedNested.Add(n.Id);
                        }
                        else foreach (var pl in n.Placements)
                        {
                            if (pl.Repeat?.IsCircular == true && _spec.Mode == SpecModes.Parametric && !IsPlainNumber(pl.Repeat.Count))
                            {
                                var result = PlaceRadialPatterns(n, c.Spec, pl, symbol, hostParams, flexElements);
                                placed += result.placed;
                                linked += result.linked;
                                _placedNested.Add(n.Id);
                                continue;
                            }
                            var spots = Nested.Spots(new NestedSpec { Id = n.Id, Placements = new List<PlacementSpec> { pl } }, _res);
                            // A count from a parameter: place one, then a labelled Revit array follows the type.
                            bool asArray = pl.Repeat != null && _spec.Mode == SpecModes.Parametric && !IsPlainNumber(pl.Repeat.Count) && spots.Count >= 2;
                            FamilyInstance firstInst = null;
                            foreach (var spot in asArray ? spots.Take(1) : spots)
                            {
                                FamilyInstance inst = PlaceNestedSpot(n.Id, pl, spot, symbol);
                                placed++;
                                flexElements.Add(inst.Id);
                                _placedNested.Add(n.Id);
                                linked += LinkParameters(n, c.Spec, inst, hostParams);
                                firstInst = firstInst ?? inst;
                            }
                            if (asArray && firstInst != null)
                            {
                                _doc.Regenerate();
                                var fp = CountParameterFor(pl.Repeat.Count, n.Id);
                                if (fp != null)
                                {
                                    var d = new[] { spots[1].at[0] - spots[0].at[0], spots[1].at[1] - spots[0].at[1], spots[1].at[2] - spots[0].at[2] };
                                    var view = new FilteredElementCollector(_doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(v => !v.IsTemplate) as View ?? _front;
                                    var array = LinearArray.Create(_doc, view, new List<ElementId> { firstInst.Id }, spots.Count, U.P(d[0], d[1], d[2]), ArrayAnchorMember.Second);
                                    array.Label = fp;
                                    flexElements.Add(array.Id);
                                    _rep.Passed.Add($"Nested '{n.Id}': Revit array of {spots.Count}, count from '{fp.Definition.Name}'.");
                                }
                                placed += spots.Count - 1;
                            }
                        }
                        _doc.Regenerate();
                    }
                    catch (Exception e) { q.Errors.Add(e.Message); }
                    if (q.Errors.Count > 0)
                    {
                        t.RollBack();
                        _rep.FlexFailures.RemoveRange(previousLinkFailures, _rep.FlexFailures.Count - previousLinkFailures);
                        _rep.Warnings.Add($"Nested '{n.Id}' could not be placed: {string.Join("; ", q.Errors.Distinct())}" +
                                          (c.HasFallback ? " Using the array with a Length parameter instead." : ""));
                        if (c.HasFallback) RemoveFamily(fam);
                        continue;
                    }
                    if (t.Commit() != TransactionStatus.Committed)
                    {
                        _rep.FlexFailures.RemoveRange(previousLinkFailures, _rep.FlexFailures.Count - previousLinkFailures);
                        string reason = q.Errors.Count == 0 ? "" : " " + string.Join("; ", q.Errors.Distinct());
                        _rep.Warnings.Add($"Nested '{n.Id}' was rolled back by Revit.{reason}");
                        continue;
                    }
                    if (!_flexNestedElements.TryGetValue(n.Id, out var group)) _flexNestedElements[n.Id] = flexElements;
                    else group.AddRange(flexElements);
                    _rep.Passed.Add($"Nested '{n.Id}': {placed} placed" + (linked > 0 ? $", {linked} parameter link(s) to this family." : "."));
                    _rep.Warnings.AddRange(q.Warnings.Distinct().Select(w => $"Nested '{n.Id}': {w}"));
                }
            }
        }

        private (int placed, int linked) PlaceHorizontalCopies(Component component, FamilySymbol symbol,
            Dictionary<string, FamilyParameter> hostParams, List<ElementId> flexElements)
        {
            var n = component.Nested;
            int placed = 0, linked = 0;
            foreach (var copy in component.HorizontalCopies)
            {
                string visibility = null;
                var variantSymbol = symbol;
                if (copy.CountExpression != null)
                {
                    var count = CountParameterFor(copy.CountExpression, n.Id);
                    string key = n.Id + "|" + copy.CountExpression + "|" + copy.Count;
                    if (!_horizontalVisibility.TryGetValue(key, out visibility) || _fm.get_Parameter(visibility) == null)
                    {
                        visibility = UniqueParamName($"FF {n.Id} Count {copy.Count}");
                        var fp = U.AddParam(_fm, visibility, ParamKinds.YesNo, count.IsInstance, constraintsGroup: true);
                        _fm.SetFormula(fp, $"{count.Definition.Name} = {copy.Count}");
                        _horizontalVisibility[key] = visibility;
                    }
                    string symbolName = $"FF Radial Count {copy.Count}";
                    variantSymbol = symbol.Family.GetFamilySymbolIds().Select(id => _doc.GetElement(id)).OfType<FamilySymbol>()
                        .FirstOrDefault(s => string.Equals(s.Name, symbolName, StringComparison.OrdinalIgnoreCase));
                    if (variantSymbol == null) variantSymbol = (FamilySymbol)symbol.Duplicate(symbolName);
                    if (!variantSymbol.IsActive) { variantSymbol.Activate(); _doc.Regenerate(); }
                    _radialPatternGroups.Add(n.Id);
                }
                var spot = new Nested.Spot { at = copy.Placement.At.Select(_res.Bound).ToArray() };
                var instance = PlaceNestedSpot(n.Id, copy.Placement, spot, variantSymbol);
                linked += LinkParameters(n, component.Spec, instance, hostParams);
                if (visibility != null && !LinkVisible(instance, visibility, $"horizontal radial layout '{n.Id}'"))
                    throw new InvalidOperationException("The horizontal radial member cannot be switched by its count.");
                flexElements.Add(instance.Id);
                if (copy.CountExpression == null || (int)Math.Round(_res.Eval(copy.CountExpression, false)) == copy.Count) placed++;
            }
            return (placed, linked);
        }

        private FamilyInstance PlaceNestedSpot(string id, PlacementSpec placement, Nested.Spot spot, FamilySymbol symbol)
        {
            var atMm = spot.at;
            var shiftedMm = atMm.Zip(_templateOriginMm, (value, offset) => value + offset).ToArray();
            XYZ at = AtTemplatePoint(atMm);
            FamilyInstance inst;
            if (placement.Along != null) inst = PlaceLineBased(id, placement, shiftedMm, symbol);
            else try { inst = _doc.FamilyCreate.NewFamilyInstance(at, symbol, Autodesk.Revit.DB.Structure.StructuralType.NonStructural); }
            catch (Exception)
            {
                var level = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => Math.Abs(l.Elevation)).FirstOrDefault();
                if (level == null) throw;
                inst = _doc.FamilyCreate.NewFamilyInstance(at, symbol, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
            }
            if (Math.Abs(spot.rot) > 1e-9)
                ElementTransformUtils.RotateElement(_doc, inst.Id, Line.CreateBound(at, at + XYZ.BasisZ), spot.rot * Math.PI / 180);
            if (spot.radialAxis >= 0 && Math.Abs(spot.radialDeg) > 1e-9)
                ElementTransformUtils.RotateElement(_doc, inst.Id, Line.CreateBound(at, at + U.Axis(spot.radialAxis)), spot.radialDeg * Math.PI / 180);
            if (placement.Along == null && !string.IsNullOrEmpty(placement.From)) LockStart(id, placement.From, inst);
            LockNestedOrigin(id, placement, inst, spot.rot);
            return inst;
        }

        /// <summary>Build fixed-spaced circular patterns and select the one for the current count. The array API on older
        /// Revit rejects a complete last-anchored circle, and a labelled second-anchored circle retains its original pitch.</summary>
        private (int placed, int linked) PlaceRadialPatterns(NestedSpec n, FamilySpec sub, PlacementSpec placement,
            FamilySymbol symbol, Dictionary<string, FamilyParameter> hostParams, List<ElementId> flexElements)
        {
            var repeat = placement.Repeat;
            var counts = RadialPatterns.Counts(_spec, repeat);
            if (counts.Count == 0) throw new InvalidOperationException("No supported counts were resolved for the radial pattern.");
            var countParam = CountParameterFor(repeat.Count, n.Id);
            int current = (int)Math.Round(_res.Eval(repeat.Count, false));
            int links = 0;
            foreach (var count in counts)
            {
                var variant = JObject.FromObject(placement).ToObject<PlacementSpec>();
                variant.Repeat.Count = count;
                string symbolName = $"FF Radial Count {count}";
                var variantSymbol = symbol.Family.GetFamilySymbolIds().Select(id => _doc.GetElement(id)).OfType<FamilySymbol>()
                    .FirstOrDefault(s => string.Equals(s.Name, symbolName, StringComparison.OrdinalIgnoreCase));
                if (variantSymbol == null) variantSymbol = (FamilySymbol)symbol.Duplicate(symbolName);
                if (!variantSymbol.IsActive) { variantSymbol.Activate(); _doc.Regenerate(); }
                string name = UniqueParamName($"FF {n.Id} Count {count}");
                var visible = U.AddParam(_fm, name, ParamKinds.YesNo, countParam.IsInstance, constraintsGroup: true);
                _fm.SetFormula(visible, $"{countParam.Definition.Name} = {count}");
                var spots = Nested.Spots(new NestedSpec { Id = n.Id, Placements = new List<PlacementSpec> { variant } }, _res);
                var seed = PlaceNestedSpot(n.Id, variant, spots[0], variantSymbol);
                links += LinkParameters(n, sub, seed, hostParams);
                if (!LinkVisible(seed, name, $"radial pattern '{n.Id}' ({count})"))
                    throw new InvalidOperationException("The radial pattern could not be associated with its count visibility.");
                flexElements.Add(seed.Id);

                // Native radial arrays need at least three members on the older supported API. Each variant keeps
                // its own fixed pitch, with a manual first/second member for one or two copies.
                bool made = false;
                if (count >= RadialPatterns.NativeMinimum)
                {
                    using (var st = new SubTransaction(_doc))
                    {
                        st.Start();
                        try
                        {
                            _doc.Regenerate();
                            var array = CreateCircularArray(new List<ElementId> { seed.Id }, variant.Repeat, count, $"Nested '{n.Id}'");
                            _doc.Regenerate();
                            if (st.Commit() == TransactionStatus.Committed)
                            {
                                flexElements.Add(array.Id);
                                made = true;
                            }
                        }
                        catch { if (st.HasStarted() && !st.HasEnded()) st.RollBack(); }
                    }
                }
                if (!made)
                    foreach (var spot in spots.Skip(1))
                    {
                        var copy = PlaceNestedSpot(n.Id, variant, spot, variantSymbol);
                        links += LinkParameters(n, sub, copy, hostParams);
                        if (!LinkVisible(copy, name, $"radial pattern '{n.Id}' ({count})"))
                            throw new InvalidOperationException("The radial copy could not be associated with its count visibility.");
                        flexElements.Add(copy.Id);
                    }
            }
            _radialPatternGroups.Add(n.Id);
            _rep.Passed.Add($"Nested '{n.Id}': {counts.Count} circular layouts with the correct pitch for counts {string.Join(", ", counts)}; '{countParam.Definition.Name}' selects the active layout.");
            return (current, links);
        }

        /// <summary>
        /// The plan symbol as a nested 2D family: "as": "detail" makes a detail item drawn with the symbols (real size, at the
        /// first type's size); "as": "annotation" makes a generic annotation (printed size). Either is loaded and placed on
        /// the Ref. Level, where Revit shows it in plan views (both are work-plane based inside a model family).
        /// </summary>
        private void PlaceSymbolComponent()
        {
            if (_spec.Symbols == null || _spec.Symbols.Count == 0) return;
            bool annotation = PlanSymbols.AsAnnotation(_spec);
            string what = annotation ? "generic annotation" : "detail item";
            try
            {
                // The symbols may use the host's parameters: the component gets them as plain values for the first type.
                var sub = new FamilySpec
                {
                    Name = $"{(string.IsNullOrWhiteSpace(_spec.Name) ? "Family" : _spec.Name)} - {(annotation ? "Plan Tag" : "Plan Symbol")}",
                    Category = annotation ? "Generic Annotations" : "Detail Items", FamilyKind = annotation ? TwoD.Annotation : TwoD.Detail, Mode = SpecModes.Complex,
                    Parameters = _spec.Parameters.Where(p => SpecResolver.IsNumericKind(p.Kind) && _res.Lookup(p.Name) != null)
                        .Select(p => new ParamSpec { Name = p.Name, Kind = p.Kind, Value = new JValue(_res.Lookup(p.Name).Value) }).ToList(),
                    Symbols = JArray.FromObject(_spec.Symbols).ToObject<List<SymbolSpec>>(),
                    Types = new List<TypeSpec> { new TypeSpec { Name = "Plan Symbol", Values = new Dictionary<string, JToken>() } },
                };
                foreach (var y in sub.Symbols) y.Visible = null;
                var symbolBuilder = new FamilyBuilder(_app, sub, new BuildOptions
                {
                    Imperial = _opt.Imperial, ExportImage = false,
                    SaveFolder = Path.Combine(Path.GetTempPath(), "FamilyForge", "nested", Guid.NewGuid().ToString("N")), FileName = sub.Name,
                });
                var rep = symbolBuilder.Build();
                foreach (var w in rep.Warnings) _rep.Warnings.Add($"Plan symbol: {w}");
                if (!rep.Ok || rep.RfaPath == null) throw new InvalidOperationException(string.Join("; ", rep.Errors));

                Family fam = null;
                Document doc = null;
                try
                {
                    doc = _app.OpenDocumentFile(rep.RfaPath);
                    if (_opt.TestParametrics)
                        foreach (var pair in symbolBuilder._flexSymbolElements)
                            try { _flexSymbolSnapshots[pair.Key] = NativeSymbolMeasurement.Read(doc, pair.Value); }
                            catch { /* The checker reports any symbol whose native geometry could not be read. */ }
                    fam = doc.LoadFamily(_doc, new OverwriteLoadOptions());
                }
                finally { try { doc?.Close(false); } catch { } }
                if (fam == null) throw new InvalidOperationException($"the {what} could not be loaded");

                using (var t = new Transaction(_doc, "Plan symbol"))
                {
                    var q = QuietFailures.Attach(t);
                    t.Start();
                    var symbol = (FamilySymbol)_doc.GetElement(fam.GetFamilySymbolIds().First());
                    if (!symbol.IsActive) { symbol.Activate(); _doc.Regenerate(); }
                    // Inside a model family a detail item or annotation is placed on the Ref. Level; Revit shows it in plan views.
                    var level = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => Math.Abs(l.Elevation)).FirstOrDefault()
                        ?? throw new InvalidOperationException("the template has no level to place it on");
                    _doc.FamilyCreate.NewFamilyInstance(XYZ.Zero, symbol, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                    if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException(q.Errors.FirstOrDefault() ?? "Revit rolled it back");
                    _flexSymbolComponent = true;
                }
                _rep.Passed.Add($"Plan symbol: nested {what} '{sub.Name}' with {sub.Symbols.Count} item(s)" +
                                (PlanSymbols.SymbolOnly(_spec) ? "; the 3D is hidden in plan." : "."));
                if (!annotation && _spec.Types.Count > 1 && _spec.Mode == SpecModes.Parametric)
                    _rep.Warnings.Add($"Plan symbol: the detail item keeps the size of type '{_spec.Types[0].Name}'; choose Symbolic lines for a symbol that follows every type.");
            }
            catch (Exception e)
            {
                if (annotation)
                {
                    // Printed-size drawing: as real-size lines it would be a few millimetres across, so nothing is drawn.
                    _rep.Warnings.Add($"Plan symbol: the {what} was not made ({e.Message.TrimEnd('.')}); choose Symbolic lines or Detail item instead.");
                    return;
                }
                _rep.Warnings.Add($"Plan symbol: the {what} was not made ({e.Message.TrimEnd('.')}), so it is drawn as symbolic lines.");
                using (var t = new Transaction(_doc, "Plan symbol lines"))
                {
                    t.Start();
                    try { DrawSymbols(); t.Commit(); } catch { t.RollBack(); }
                }
            }
        }

        /// <summary>
        /// Material values name a host material parameter: always linked, so the host can swap the component's material.
        /// In Parametric mode, values that use host parameters are linked too (through a host formula parameter when needed),
        /// so the component follows the host's types. Plain numbers stay as built.
        /// </summary>
        private int LinkParameters(NestedSpec n, FamilySpec sub, FamilyInstance inst, Dictionary<string, FamilyParameter> hostParams)
        {
            int linked = 0;
            void LinkFailure(string parameter, string reason)
            {
                string message = $"Nested '{n.Id}': '{parameter}' could not be associated with the parent ({reason}).";
                if (!_rep.Warnings.Contains(message)) _rep.Warnings.Add(message);
                var child = sub.Parameters.FirstOrDefault(p => string.Equals(p.Name, parameter, StringComparison.OrdinalIgnoreCase));
                if (child != null && SpecResolver.IsNumericKind(child.Kind) && _opt.TestParametrics &&
                    _spec.Mode == SpecModes.Parametric && !_rep.FlexFailures.Contains(message)) _rep.FlexFailures.Add(message);
            }
            foreach (var kv in n.Values ?? new Dictionary<string, JToken>())
            {
                var sp = sub.Parameters.FirstOrDefault(x => string.Equals(x.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                var ip = sp == null ? null : inst.LookupParameter(sp.Name);
                if (ip == null)
                {
                    if (sp != null && (sp.Kind == ParamKinds.YesNo || sp.Kind == ParamKinds.Material ||
                        _spec.Mode == SpecModes.Parametric && NestedParameterLinks.HasAssociation(_spec, sp, kv.Value)))
                        LinkFailure(sp.Name, "the child exposes no instance parameter");
                    continue;
                }
                string text = kv.Value?.Type == JTokenType.String ? kv.Value.Value<string>().Trim() : null;
                FamilyParameter host = null;
                if (sp.Kind == ParamKinds.Material) host = text == null ? null : _fm.get_Parameter(text);
                else if (sp.Kind == ParamKinds.YesNo)
                {
                    if (text != null) _params.TryGetValue(text, out host);
                }
                else if (_spec.Mode == SpecModes.Parametric && text != null && !double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                {
                    string directName = text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal) ? text.Substring(1, text.Length - 2) : text;
                    host = _fm.get_Parameter(directName);
                    if (host == null && !hostParams.TryGetValue(kv.Key, out host))
                    {
                        // An expression: a host parameter with that formula drives the component.
                        string name = LineArrays.IsArrayFamily(sub) && _fm.get_Parameter(sp.Name) == null
                            ? sp.Name : UniqueParamName($"{n.Id} {sp.Name}");
                        string k = sp.Kind == ParamKinds.Angle || sp.Kind == ParamKinds.Number || sp.Kind == ParamKinds.Integer ? sp.Kind : ParamKinds.Length;
                        host = U.AddParam(_fm, name, k, UsesInstance(text));
                        string formula = RevitFormula(new ParamSpec { Kind = k, Formula = text });
                        try { _fm.SetFormula(host, formula); }
                        catch (Exception e)
                        {
                            LinkFailure(sp.Name, $"formula '{text}' was not accepted: {e.Message}");
                            _fm.RemoveParameter(host);
                            continue;
                        }
                        hostParams[kv.Key] = host;
                    }
                }
                if (host == null)
                {
                    if (sp.Kind == ParamKinds.YesNo || sp.Kind == ParamKinds.Material ||
                        _spec.Mode == SpecModes.Parametric && NestedParameterLinks.HasAssociation(_spec, sp, kv.Value))
                        LinkFailure(sp.Name, "the parent parameter is unavailable");
                    continue;
                }
                try { _fm.AssociateElementParameterToFamilyParameter(ip, host); linked++; }
                catch (Exception e) { LinkFailure(sp.Name, $"'{host.Definition.Name}': {e.Message}"); }
            }
            return linked;
        }

        /// <summary>The formula with Revit units on its numbers (count and integer formulas must come out unitless).</summary>
        private string RevitFormula(ParamSpec p)
        {
            if (!SpecResolver.IsFormulaKind(p.Kind)) return p.Formula;
            return FormulaUnits.ToRevit(p.Formula, FormulaDimension, FormulaKind(p.Kind), FormulaName);
        }

        private static int FormulaKind(string kind) => kind == ParamKinds.Length ? 1 : kind == ParamKinds.Angle ? FormulaUnits.Angle : kind == ParamKinds.YesNo ? FormulaUnits.Boolean : 0;
        private ParamSpec FormulaParameter(string name) => _spec.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        private int FormulaDimension(string name) => FormulaKind(FormulaParameter(name)?.Kind);
        private string FormulaName(string name) => FormulaParameter(name)?.Name ?? name;

        private string UniqueParamName(string name)
        {
            string n = name; int i = 2;
            while (_fm.get_Parameter(n) != null) n = $"{name} {i++}";
            return n;
        }

        // ------------------------------------------------------------------ setup

        private void ComputeExtents()
        {
            var solids = _spec.Solids.Where(s => !s.IsVoid).SelectMany(s => { try { return _res.ResolveAll(s); } catch { return new List<ResolvedSolid>(); } }).ToList();
            try { solids.AddRange(Nested.ResolveAll(_spec, _res).Where(r => !r.IsVoid)); } catch { }
            if (solids.Count == 0) return;
            for (int i = 0; i < 3; i++) { _extMin[i] = solids.Min(s => s.Min[i]); _extMax[i] = solids.Max(s => s.Max[i]); }
        }

        private void FindViews(TemplateMetadata templateMetadata)
        {
            var views = new FilteredElementCollector(_doc).OfClass(typeof(View)).Cast<View>().Where(x => !x.IsTemplate).ToList();
            _plan = views.OfType<ViewPlan>().FirstOrDefault(x => x.ViewType == ViewType.FloorPlan) ?? views.OfType<ViewPlan>().FirstOrDefault();
            var elevations = views.Where(x => x.ViewType == ViewType.Elevation).ToList();
            // Front elevation looks toward +Y, so its view direction (toward the viewer) is -Y.
            _front = elevations.FirstOrDefault(x => x.ViewDirection.IsAlmostEqualTo(-XYZ.BasisY))
                     ?? elevations.FirstOrDefault(x => x.Name.IndexOf("Front", StringComparison.OrdinalIgnoreCase) >= 0)
                     ?? elevations.FirstOrDefault();
            if (TwoD.Is2D(_spec))
            {
                // 2D templates have a single drawing view.
                _plan = _plan ?? views.FirstOrDefault(x => x.ViewType == ViewType.DraftingView || x.ViewType == ViewType.Legend || x.ViewType == ViewType.Detail || x.CanBePrinted);
                _front = _front ?? _plan;
                if (_plan == null) throw new InvalidOperationException("The 2D template has no drawing view.");
            }
            else if (_plan == null || _front == null) throw new InvalidOperationException("The template has no floor plan or front elevation view.");

            foreach (var gf in new FilteredElementCollector(_doc).OfClass(typeof(GenericForm)).Cast<GenericForm>())
                _templateFormIds.Add(U.IdValue(gf.Id));

            var namesByPlaneId = new Dictionary<long, List<string>>();
            void RegisterPlaneAlias(string alias, ReferencePlane plane)
            {
                if (string.IsNullOrWhiteSpace(alias) || plane == null) return;
                if (!_planeRefs.ContainsKey(alias)) _planeRefs[alias] = plane.GetReference();
                if (!_templatePlanes.ContainsKey(alias)) _templatePlanes[alias] = plane;
                if (!_planeElems.ContainsKey(alias)) _planeElems[alias] = plane;
                long pid = U.IdValue(plane.Id);
                if (!namesByPlaneId.TryGetValue(pid, out var list)) namesByPlaneId[pid] = list = new List<string>();
                if (!list.Contains(alias, StringComparer.OrdinalIgnoreCase)) list.Add(alias);
            }

            var allPlanes = new FilteredElementCollector(_doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>().ToList();
            foreach (var rp in allPlanes)
                if (!string.IsNullOrWhiteSpace(rp.Name)) RegisterPlaneAlias(rp.Name.Trim(), rp);
            foreach (var rp in allPlanes)
            {
                try
                {
                    var refP = rp.get_Parameter(BuiltInParameter.ELEM_REFERENCE_NAME);
                    if (refP == null) continue;
                    switch ((FamilyInstanceReferenceType)refP.AsInteger())
                    {
                        case FamilyInstanceReferenceType.Top: RegisterPlaneAlias("Top", rp); break;
                        case FamilyInstanceReferenceType.Bottom: RegisterPlaneAlias("Bottom", rp); break;
                        case FamilyInstanceReferenceType.Left: RegisterPlaneAlias("Left", rp); break;
                        case FamilyInstanceReferenceType.Right: RegisterPlaneAlias("Right", rp); break;
                    }
                }
                catch { }
            }
            if (_templatePlanes.TryGetValue("Head", out var headRp)) RegisterPlaneAlias("Top", headRp);
            if (_templatePlanes.TryGetValue("Sill", out var sillRp)) RegisterPlaneAlias("Bottom", sillRp);

            // Parameters and equalities the template already drives: never duplicate them.
            foreach (var d in new FilteredElementCollector(_doc).OfClass(typeof(Dimension)).Cast<Dimension>())
            {
                try { if (d.FamilyLabel != null) _labelledParams.Add(d.FamilyLabel.Definition.Name); } catch { }
                try
                {
                    if (d.AreSegmentsEqual && d.References != null && d.References.Size >= 3)
                    {
                        var groups = new List<List<string>>();
                        foreach (Reference r in d.References)
                        {
                            long eid = U.IdValue(r.ElementId);
                            if (namesByPlaneId.TryGetValue(eid, out var al) && al.Count > 0)
                                groups.Add(al);
                            else
                            {
                                var nm = _doc.GetElement(r.ElementId)?.Name;
                                if (!string.IsNullOrWhiteSpace(nm)) groups.Add(new List<string> { nm.Trim() });
                            }
                        }
                        if (groups.Count == 3)
                            foreach (var a in groups[0])
                                foreach (var b in groups[1])
                                    foreach (var c in groups[2])
                                        _templateEqKeys.Add(string.Join("|", new[] { a, b, c }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)));
                    }
                }
                catch { }
            }
            _isOpeningTemplate = FamilyTemplates.IsOpeningFamily(_spec)
                || new FilteredElementCollector(_doc).OfClass(typeof(Opening)).Any()
                || (_templatePlanes.ContainsKey("Interior") && _templatePlanes.ContainsKey("Exterior"));
            var placementSidePlane = _isOpeningTemplate ? null : TemplateResolver.PlacementSidePlane(_doc, _spec, _templatePlanes.Values);
            var origin = _opt.ReviewedOriginMm != null
                ? TemplateResolver.BuildOrigin(_doc, _spec, templateMetadata)
                : new XYZ(0, placementSidePlane?.BubbleEnd.Y ?? 0, 0);
            _templateOriginMm = new[] { U.ToMm(origin.X), U.ToMm(origin.Y), U.ToMm(origin.Z) };
            if (_opt.ReviewedOriginMm != null && _templateOriginMm.Where((value, axis) =>
                    Math.Abs(value - _opt.ReviewedOriginMm[axis]) > 1e-6).Any())
                throw new InvalidOperationException("The template origin changed since Review. Inspect the template again before building.");
            for (int axis = 0; axis < 3; axis++)
            {
                _extMin[axis] += _templateOriginMm[axis];
                _extMax[axis] += _templateOriginMm[axis];
            }
            var level = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(l => Math.Abs(l.ProjectElevation - origin.Z)).FirstOrDefault();
            if (level != null && (origin.Z == 0 || Math.Abs(level.ProjectElevation - origin.Z) < 1e-6))
                _planeRefs[BuiltInPlanes.RefLevel] = level.GetPlaneReference();

            if (placementSidePlane != null && Math.Abs(placementSidePlane.BubbleEnd.Y - origin.Y) < 1e-6)
            {
                var psRef = placementSidePlane.GetReference();
                _planeRefs[BuiltInPlanes.PlacementSide] = psRef;
                _planeElems[BuiltInPlanes.PlacementSide] = placementSidePlane;
                _planeRefs[BuiltInPlanes.CenterFB] = psRef;
                _planeElems[BuiltInPlanes.CenterFB] = placementSidePlane;
                _rep.Passed.Add($"Wall-based family anchored to '{placementSidePlane.Name}' (Y = {_templateOriginMm[1]:0.#} mm).");
            }
            if (_opt.ReviewedOriginMm != null && !origin.IsAlmostEqualTo(XYZ.Zero))
                _rep.Passed.Add($"Used the reviewed template origin (X {_templateOriginMm[0]:0.#}, Y {_templateOriginMm[1]:0.#}, Z {_templateOriginMm[2]:0.#} mm).");
        }

        private void SetCategory(BuiltInCategory target)
        {
            bool changed = U.IdValue(_doc.OwnerFamily.FamilyCategory?.Id) != (long)target;
            TemplateResolver.ApplyCategory(_doc, target);
            if (changed) _rep.Passed.Add($"Set the family category to '{_doc.OwnerFamily.FamilyCategory.Name}'.");
        }

        private void VerifyTemplateResult(BuiltInCategory target, TemplateMetadata source)
        {
            var actual = TemplateResolver.Read(_doc, _app.VersionNumber);
            string expectedCategory = _opt.CategoryPolicy == TemplateCategoryPolicy.Target ? target.ToString() : source.BuiltInCategory;
            if (actual.BuiltInCategory != expectedCategory)
                throw new InvalidOperationException($"The resulting category '{actual.Category}' differs from '{expectedCategory}'.");
            string expectedPlacement = source.Placement;
            if (_spec.TemplateKind == null && source.Placement == "non hosted" && _spec.WorkPlaneBased == true)
                expectedPlacement = "work plane based";
            var error = FamilyTemplates.PlacementError(expectedPlacement, actual.Placement);
            if (error != null) throw new InvalidOperationException(error);
        }

        /// <summary>Part Type for fittings and accessories (Elbow, Tee, ValveNormal…), so Revit treats the family as one.</summary>
        private void SetPartType()
        {
            if (string.IsNullOrWhiteSpace(_spec.PartType)) return;
            try
            {
                if (!Enum.TryParse(_spec.PartType, true, out PartType pt)) { _rep.Warnings.Add($"Part Type '{_spec.PartType}' is not known to Revit."); return; }
                var p = _doc.OwnerFamily.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
                if (p == null || p.IsReadOnly) { _rep.Warnings.Add($"Part Type can't be set for the {_spec.Category} category."); return; }
                p.Set((int)pt);
                _rep.Passed.Add($"Part Type: {pt}.");
            }
            catch (Exception e) { _rep.Warnings.Add($"Part Type '{_spec.PartType}' was not set: {e.Message}"); }
        }

        private void SetFamilyBehavior(TemplateMetadata source)
        {
            void SetFlag(bool? flag, BuiltInParameter bip, string label)
            {
                if (!flag.HasValue || _doc.OwnerFamily == null) return;
                try
                {
                    var p = _doc.OwnerFamily.get_Parameter(bip);
                    if (p == null || p.IsReadOnly) { _rep.Warnings.Add($"{label} cannot be changed on this family."); return; }
                    p.Set(flag.Value ? 1 : 0);
                    _rep.Passed.Add($"{label}: {(flag.Value ? "enabled" : "disabled")}.");
                }
                catch (Exception e) { _rep.Warnings.Add($"Could not set {label}: {e.Message}"); }
            }
            if (!_ownsDoc || (_spec.TemplateKind == null && source?.Placement == "non hosted"))
                SetFlag(_spec.WorkPlaneBased, BuiltInParameter.FAMILY_WORK_PLANE_BASED, "Work-plane based");
            else if (_spec.WorkPlaneBased.HasValue && _spec.WorkPlaneBased.Value != (source?.Placement == "work plane based" || source?.Placement == "face based"))
                throw new InvalidOperationException("The workPlaneBased flag conflicts with the template's placement.");
            SetFlag(_spec.AlwaysVertical, BuiltInParameter.FAMILY_ALWAYS_VERTICAL, "Always vertical");
            SetFlag(_spec.Shared, BuiltInParameter.FAMILY_SHARED, "Shared family");
        }

        private void DeleteExistingElements()
        {
            if (_spec.DeleteElements == null || _spec.DeleteElements.Count == 0) return;
            int deleted = 0;
            foreach (long rawId in _spec.DeleteElements)
            {
                try
                {
                    var eid = U.MakeId(rawId);
                    var el = _doc.GetElement(eid);
                    if (el == null) { _rep.Warnings.Add($"Element #{rawId} was already removed or not found."); continue; }
                    if (el is View || el is Level || el is Family)
                    {
                        _rep.Warnings.Add($"Skipped deleting protected system element #{rawId} ({el.GetType().Name}).");
                        continue;
                    }
                    if (el is ReferencePlane rp && (rp.Name == BuiltInPlanes.CenterLR || rp.Name == BuiltInPlanes.CenterFB || rp.Name == BuiltInPlanes.RefLevel))
                    {
                        _rep.Warnings.Add($"Skipped deleting built-in origin plane '{rp.Name}' (#{rawId}).");
                        continue;
                    }
                    _doc.Delete(eid);
                    deleted++;
                }
                catch (Exception e) { _rep.Warnings.Add($"Could not delete element #{rawId}: {e.Message}"); }
            }
            if (deleted > 0)
            {
                _doc.Regenerate();
                _rep.Passed.Add($"Deleted {deleted} existing element(s) from the family.");
            }
        }

        private void DeleteExistingTypes()
        {
            if (_spec.DeleteTypes == null || _spec.DeleteTypes.Count == 0) return;
            if (_spec.Types.Count > 0)
            {
                string keepName = _spec.Types[0].Name;
                var keep = _fm.Types.Cast<FamilyType>().FirstOrDefault(x => string.Equals(x.Name, keepName, StringComparison.OrdinalIgnoreCase));
                if (keep == null) _fm.NewType(keepName);
            }
            int removed = 0;
            foreach (string name in _spec.DeleteTypes)
            {
                var target = _fm.Types.Cast<FamilyType>().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (target == null) continue;
                if (_fm.Types.Size <= 1) { _rep.Warnings.Add($"Could not delete type '{name}': at least one type must remain."); continue; }
                try { _fm.CurrentType = target; _fm.DeleteCurrentType(); removed++; }
                catch (Exception e) { _rep.Warnings.Add($"Could not delete type '{name}': {e.Message}"); }
            }
            if (removed > 0) _rep.Passed.Add($"Deleted {removed} existing type(s).");
        }

        private void DeleteExistingParameters()
        {
            if (_spec.DeleteParameters == null || _spec.DeleteParameters.Count == 0) return;
            int removed = 0;
            foreach (string name in _spec.DeleteParameters)
            {
                var fp = _fm.get_Parameter(name);
                if (fp == null) continue;
                try { _fm.RemoveParameter(fp); removed++; }
                catch (Exception e) { _rep.Warnings.Add($"Could not delete parameter '{name}': {e.Message}"); }
            }
            if (removed > 0) _rep.Passed.Add($"Deleted {removed} existing parameter(s).");
        }

        private void CreateMaterials()
        {
            var existing = new FilteredElementCollector(_doc).OfClass(typeof(Material)).Cast<Material>().ToDictionary(m => m.Name, m => m, StringComparer.OrdinalIgnoreCase);
            foreach (var ms in _spec.Materials)
            {
                if (!existing.TryGetValue(ms.Name, out var mat))
                {
                    mat = _doc.GetElement(Material.Create(_doc, ms.Name)) as Material;
                    existing[ms.Name] = mat;
                }
                mat.Color = U.ParseColor(ms.Color);
                mat.Transparency = Math.Max(0, Math.Min(100, ms.Transparency));
                _materials[ms.Name] = mat.Id;
            }
        }

        private void CreateParameters()
        {
            foreach (var p in _spec.Parameters)
            {
                var fp = _fm.get_Parameter(p.Name);
                if (fp == null)
                    fp = U.AddParam(_fm, p.Name, p.Kind, p.Instance);
                else if (p.UpdateExisting && fp.IsInstance != p.Instance)
                {
                    try { if (p.Instance) _fm.MakeInstance(fp); else _fm.MakeType(fp); }
                    catch (Exception e) { _rep.Warnings.Add($"Parameter '{p.Name}' could not switch between type and instance: {e.Message}"); }
                }
                _params[p.Name] = fp;
            }
            // Revit sets formulas on the current type, so the family needs one first.
            if (_fm.CurrentType == null && _spec.Types.Count > 0)
            {
                var same = _fm.Types.Cast<FamilyType>().FirstOrDefault(x => x.Name == _spec.Types[0].Name);
                if (same != null) _fm.CurrentType = same; else _fm.NewType(_spec.Types[0].Name);
            }
            foreach (var p in _spec.Parameters.Where(x => x.ClearFormula && string.IsNullOrWhiteSpace(x.Formula)))
            {
                var fp = _params[p.Name];
                if (!string.IsNullOrWhiteSpace(fp.Formula))
                {
                    try { _fm.SetFormula(fp, null); }
                    catch (Exception e) { _rep.Warnings.Add($"Could not clear formula on '{p.Name}': {e.Message}"); }
                }
            }
        }

        private void ApplyTemplateFrameMaterials()
        {
            if (!FamilyTemplates.IsDoor(_spec) || _spec.EditExisting || _templateFormIds.Count == 0 || _spec.Materials == null || _spec.Materials.Count == 0)
                return;
            var ms = _spec.Materials.FirstOrDefault(m =>
                         (!string.IsNullOrWhiteSpace(m.Name) && (m.Name.IndexOf("frame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                 m.Name.IndexOf("jamb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                 m.Name.IndexOf("trim", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                         (!string.IsNullOrWhiteSpace(m.Param) && (m.Param.IndexOf("frame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                  m.Param.IndexOf("jamb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                  m.Param.IndexOf("trim", StringComparison.OrdinalIgnoreCase) >= 0)))
                     ?? _spec.Materials.FirstOrDefault(m => m.Transparency == 0)
                     ?? _spec.Materials[0];
            if (ms == null) return;
            FamilyParameter fp = !string.IsNullOrWhiteSpace(ms.Param) && _params.TryGetValue(ms.Param, out var p) ? p : null;
            int updated = 0;
            foreach (long id in _templateFormIds)
            {
                var gf = _doc.GetElement(U.MakeId(id)) as GenericForm;
                if (gf == null || !gf.IsSolid) continue;
                var elemParam = gf.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM);
                if (elemParam == null) continue;
                if (fp != null)
                {
                    try { _fm.AssociateElementParameterToFamilyParameter(elemParam, fp); updated++; continue; }
                    catch { }
                }
                if (_materials.TryGetValue(ms.Name, out var mid) && !elemParam.IsReadOnly)
                {
                    try { elemParam.Set(mid); updated++; } catch { }
                }
            }
            if (updated > 0)
                _rep.Passed.Add($"Kept {updated} existing Door template trim form(s) and assigned '{ms.Name}'.");
        }

        private void ApplyParameterFormulas()
        {
            foreach (var p in _spec.Parameters.Where(x => !string.IsNullOrWhiteSpace(x.Formula) && !_automaticDimensions.Contains(x.Name)))
            {
                try { _fm.SetFormula(_params[p.Name], RevitFormula(p)); }
                catch (Exception e) { _rep.Warnings.Add($"Formula for '{p.Name}' was not accepted by Revit: {e.Message}"); }
            }
        }

        private void SetTypeValues(TypeSpec type, bool first)
        {
            if (first)
            {
                // A template (or the user's open family) may already contain types; reuse one with the same name.
                var same = _fm.Types.Cast<FamilyType>().FirstOrDefault(x => x.Name == type.Name);
                if (same != null) _fm.CurrentType = same;
                else if (_fm.CurrentType == null) _fm.NewType(type.Name);
                else _fm.RenameCurrentType(type.Name);
            }
            foreach (var p in _spec.Parameters.Where(x => string.IsNullOrWhiteSpace(x.Formula)))
            {
                JToken val = type.Values != null && type.Values.TryGetValue(p.Name, out var tv) ? tv : p.Value;
                if (val == null || val.Type == JTokenType.Null) continue;
                var fp = _params[p.Name];
                if (fp.IsReadOnly || fp.IsDeterminedByFormula) continue;
                try
                {
                    switch (p.Kind)
                    {
                        case ParamKinds.Length: _fm.Set(fp, U.Mm(val.Value<double>())); break;
                        case ParamKinds.Angle: _fm.Set(fp, U.Deg(val.Value<double>())); break;
                        case ParamKinds.Number: _fm.Set(fp, val.Value<double>()); break;
                        case ParamKinds.Integer: _fm.Set(fp, (int)Math.Round(val.Value<double>())); break;
                        case ParamKinds.YesNo: _fm.Set(fp, SpecResolver.TryNumber(val, out double b) && b != 0 ? 1 : 0); break;
                        case ParamKinds.Text: _fm.Set(fp, val.ToString()); break;
                        case ParamKinds.Material:
                            if (_materials.TryGetValue(val.ToString(), out var mid)) _fm.Set(fp, mid);
                            break;
                    }
                }
                catch (Exception e)
                {
                    // A line based family's Length follows its line; nothing to report.
                    if (!(_spec.Category == LineArrays.Category && p.Name == LineArrays.Length))
                        _rep.Warnings.Add($"Type '{type.Name}': could not set '{p.Name}': {e.Message}");
                }
            }
        }

        // ------------------------------------------------------------------ planes and dimensions

        private void CreatePlanes(bool reviewedWall)
        {
            double len = Math.Max(_extMax[0] - _extMin[0], Math.Max(_extMax[1] - _extMin[1], _extMax[2] - _extMin[2])) / 2 + 600;
            EnsureCenterPlane(BuiltInPlanes.CenterLR, 0, len);
            EnsureCenterPlane(BuiltInPlanes.CenterFB, 1, len);
            if (reviewedWall && _planeRefs.TryGetValue(BuiltInPlanes.CenterFB, out var wallReference))
            {
                _planeRefs[BuiltInPlanes.PlacementSide] = wallReference;
                if (_planeElems.TryGetValue(BuiltInPlanes.CenterFB, out var wallPlane))
                    _planeElems[BuiltInPlanes.PlacementSide] = wallPlane;
            }
            if (Math.Abs(_templateOriginMm[2]) > 1e-6 && !_planeRefs.ContainsKey(BuiltInPlanes.RefLevel))
                EnsureCenterPlane(BuiltInPlanes.RefLevel, 2, len);
            foreach (var p in _spec.Planes)
            {
                int axis = SpecResolver.AxisIndex(p.Axis);
                double o = ShiftedOffset(p.Name, axis);
                // The template already has a plane with this name: reuse it when it matches (or always in an opening template where parameters move the plane).
                string revitName = p.Name;
                if (_templatePlanes.TryGetValue(p.Name, out var existing))
                {
                    bool sameAxis = Math.Abs(Math.Abs(existing.Normal[axis]) - 1) < 1e-6;
                    if (sameAxis && (_isOpeningTemplate || Math.Abs(U.ToMm(existing.BubbleEnd[axis]) - o) < 0.5))
                    {
                        _planeElems[p.Name] = existing;
                        _planeRefs[p.Name] = existing.GetReference();
                        _rep.Passed.Add($"Reused the template's reference plane '{p.Name}'.");
                        continue; // _planeRefs already points at it
                    }
                    revitName = UniquePlaneName(p.Name + " FF");
                    _rep.Warnings.Add($"The template's plane '{p.Name}' is elsewhere; created '{revitName}' for FamilyForge.");
                }
                ReferencePlane rp;
                switch (p.Axis)
                {
                    case "x": rp = _doc.FamilyCreate.NewReferencePlane(U.P(o, len, 0), U.P(o, -len, 0), XYZ.BasisZ, _plan); break;
                    case "y": rp = _doc.FamilyCreate.NewReferencePlane(U.P(-len, o, 0), U.P(len, o, 0), XYZ.BasisZ, _plan); break;
                    default: rp = _doc.FamilyCreate.NewReferencePlane(U.P(-len, 0, o), U.P(len, 0, o), XYZ.BasisY, _front); break;
                }
                rp.Name = revitName;
                if (p.Name == NestedOriginZ) rp.Pinned = true;
                _planeRefs[p.Name] = rp.GetReference();
                _templatePlanes[revitName] = rp;
                _planeElems[p.Name] = rp;
                SetIsReference(rp, p.Name);
            }
        }

        /// <summary>Bind design datums to the reviewed origin without moving the template's own datums.</summary>
        private void EnsureCenterPlane(string name, int axis, double len)
        {
            double offset = _templateOriginMm[axis];
            if (_planeRefs.ContainsKey(name) && (Math.Abs(offset) < 1e-6 ||
                _planeElems.TryGetValue(name, out var current) && OnDatum(current))) return;
            bool OnDatum(ReferencePlane plane) =>
                Math.Abs(Math.Abs(plane.Normal[axis]) - 1) < 1e-6 && Math.Abs(U.ToMm(plane.BubbleEnd[axis]) - offset) < 0.5;
            var match = _templatePlanes.Values.FirstOrDefault(OnDatum);
            if (match != null)
            {
                _planeRefs[name] = match.GetReference();
                _planeElems[name] = match;
                _rep.Passed.Add($"Used the template's plane '{match.Name}' as '{name}'.");
                return;
            }
            ReferencePlane created;
            switch (axis)
            {
                case 0: created = _doc.FamilyCreate.NewReferencePlane(U.P(offset, len, 0), U.P(offset, -len, 0), XYZ.BasisZ, _plan); break;
                case 1: created = _doc.FamilyCreate.NewReferencePlane(U.P(-len, offset, 0), U.P(len, offset, 0), XYZ.BasisZ, _plan); break;
                default: created = _doc.FamilyCreate.NewReferencePlane(U.P(-len, 0, offset), U.P(len, 0, offset), XYZ.BasisY, _front); break;
            }
            created.Name = _templatePlanes.ContainsKey(name) ? UniquePlaneName("FF " + name) : name;
            _planeRefs[name] = created.GetReference();
            _templatePlanes[created.Name] = created;
            _planeElems[name] = created;
            SetIsReference(created, name);
            _rep.Passed.Add($"Added '{created.Name}' for the design datum '{name}'.");
        }

        private string UniquePlaneName(string baseName)
        {
            string name = baseName;
            for (int i = 2; _templatePlanes.ContainsKey(name); i++) name = $"{baseName} {i}";
            return name;
        }

        private void CreateDimensions()
        {
            int k = 0;
            var automaticLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in _spec.Dimensions)
            {
                if (_labelledParams.Contains(d.Param))
                {
                    _rep.Passed.Add($"'{d.Param}' is already dimensioned in the template; kept the template's dimension.");
                    continue;
                }
                string axis = SpecValidator.PlaneAxisOf(_spec, d.From);
                try
                {
                    int axIdx = SpecResolver.AxisIndex(axis);
                    double from = ShiftedOffset(d.From, axIdx), to = ShiftedOffset(d.To, axIdx);
                    var line = DimLine(axis, from, to, 350 + 250 * (k++ % 4));
                    if (_automaticDimensions.Contains(d.Param))
                        _fm.Set(_params[d.Param], U.Mm(Math.Abs(to - from)));
                    var dim = NewPlaneDimension(axis, line, new[] { d.From, d.To });
                    dim.FamilyLabel = _params[d.Param];
                    if (_automaticDimensions.Contains(d.Param)) automaticLabels.Add(d.Param);
                }
                catch (Exception e)
                {
                    if (_automaticDimensions.Contains(d.Param))
                        throw new InvalidOperationException($"Automatic dimension '{d.Param}' could not be created: {e.Message}", e);
                    _rep.Warnings.Add($"Dimension '{d.Param}' ({d.From} → {d.To}) failed: {e.Message}");
                }
            }
            foreach (var eq in _spec.Equalities)
            {
                string eqKey = string.Join("|", eq.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                if (_templateEqKeys.Contains(eqKey))
                {
                    _rep.Passed.Add($"Equality [{string.Join(", ", eq)}] is already constrained in the template.");
                    continue;
                }
                string axis = SpecValidator.PlaneAxisOf(_spec, eq[0]);
                int axIdx = SpecResolver.AxisIndex(axis);
                double a = ShiftedOffset(eq[0], axIdx), b = ShiftedOffset(eq[2], axIdx);
                try
                {
                    var dim = NewPlaneDimension(axis, DimLine(axis, a, b, 150), eq.ToArray());
                    dim.AreSegmentsEqual = true;
                }
                catch (Exception e) { _rep.Warnings.Add($"Equality [{string.Join(", ", eq)}] failed: {e.Message}"); }
            }
            foreach (var p in _spec.Parameters.Where(p => automaticLabels.Contains(p.Name)))
            {
                try { _fm.SetFormula(_params[p.Name], RevitFormula(p)); }
                catch (Exception e)
                {
                    throw new InvalidOperationException($"Formula for automatic dimension '{p.Name}' could not be applied: {e.Message}", e);
                }
            }
        }

        /// <summary>
        /// A dimension between named planes. Tries the plane references as stored, then fresh element references
        /// (new Reference(plane)); if Revit still refuses, the error says which plane and how it is set up.
        /// </summary>
        private Dimension NewPlaneDimension(string axis, Line line, IList<string> names)
        {
            var view = ViewFor(axis);
            Exception first = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var refs = new ReferenceArray();
                foreach (var n in names)
                {
                    if (attempt == 1 && _planeElems.TryGetValue(n, out var rpe)) refs.Append(new Reference(rpe));
                    else refs.Append(PlaneRef(n));
                }
                try { return _doc.FamilyCreate.NewDimension(view, line, refs); }
                catch (Exception e) { first = first ?? e; }
            }
            var info = names.Select(n =>
            {
                if (!_planeElems.TryGetValue(n, out var rp)) return $"{n}: {( _planeRefs.ContainsKey(n) ? "level/template reference" : "missing")}";
                string isRef = rp.get_Parameter(BuiltInParameter.ELEM_REFERENCE_NAME)?.AsValueString() ?? "?";
                return $"{n}: normal {rp.Normal.X:0.##},{rp.Normal.Y:0.##},{rp.Normal.Z:0.##}, Is Reference = {isRef}";
            });
            throw new InvalidOperationException($"{first?.Message} [view '{view?.Name}' ({view?.ViewType}); {string.Join("; ", info)}]");
        }

        /// <summary>Planes named like the standard ones become those references (Left, Right, Front…), so users can dimension and snap to them in projects.</summary>
        private void SetIsReference(ReferencePlane rp, string name)
        {
            try
            {
                var p = rp.get_Parameter(BuiltInParameter.ELEM_REFERENCE_NAME);
                if (p == null || p.IsReadOnly) return;
                int v;
                switch (name)
                {
                    case "Left": v = (int)FamilyInstanceReferenceType.Left; break;
                    case "Right": v = (int)FamilyInstanceReferenceType.Right; break;
                    case "Front": v = (int)FamilyInstanceReferenceType.Front; break;
                    case "Back": v = (int)FamilyInstanceReferenceType.Back; break;
                    case "Top": v = (int)FamilyInstanceReferenceType.Top; break;
                    case "Bottom": v = (int)FamilyInstanceReferenceType.Bottom; break;
                    case BuiltInPlanes.CenterLR: v = (int)FamilyInstanceReferenceType.CenterLeftRight; break;
                    case BuiltInPlanes.CenterFB: v = (int)FamilyInstanceReferenceType.CenterFrontBack; break;
                    // Strong/Weak/Not a Reference don't map 1:1 to this enum, so other planes keep Revit's default.
                    default: return;
                }
                p.Set(v);
            }
            catch { /* the template decides */ }
        }

        private Reference PlaneRef(string name)
        {
            if (_planeRefs.TryGetValue(name, out var r)) return r;
            throw new InvalidOperationException($"Reference plane '{name}' was not found in the family.");
        }

        private View ViewFor(string axis) => axis == "z" ? _front : _plan;

        /// <summary>A dimension line outside the object so dimensions stay readable.</summary>
        private Line DimLine(string axis, double a, double b, double gap)
        {
            if (Math.Abs(a - b) < 0.01) b = a + 1;
            switch (axis)
            {
                case "x": { double y = _extMin[1] - gap; return Line.CreateBound(U.P(a, y, 0), U.P(b, y, 0)); }
                case "y": { double x = _extMin[0] - gap; return Line.CreateBound(U.P(x, a, 0), U.P(x, b, 0)); }
                default: { double x = _extMin[0] - gap; return Line.CreateBound(U.P(x, 0, a), U.P(x, 0, b)); }
            }
        }

        // ------------------------------------------------------------------ solids

        /// <summary>
        /// Every part is built with Revit's own form for its shape (Extrusion, Revolve, Blend, Sweep, Swept Blend), so it can be
        /// edited in the Family Editor. Only when Revit refuses the native form is the part built as free form, with a note saying why.
        /// </summary>
        private void CreateSolids()
        {
            var voids = new List<(string id, Solid solid)>();
            var freeSolids = new List<(SolidSpec spec, string id, Solid solid)>();
            int native = 0;
            foreach (var s in _spec.Solids)
            {
                List<ResolvedSolid> copies;
                try { copies = _res.ResolveAll(s); }
                catch (Exception e) { _rep.Warnings.Add($"Solid '{s.Id}' was skipped: {e.Message}"); continue; }
                if (_templateOriginMm.Any(value => Math.Abs(value) > 1e-6))
                    foreach (var copy in copies) copy.Translate(_templateOriginMm[0], _templateOriginMm[1], _templateOriginMm[2]);
                if (copies.Count > 1 && !s.IsVoid && s.Rotate == null && (s.Kind == SolidKinds.Box || s.Kind == SolidKinds.Cylinder))
                {
                    var batch = TryNativeCopies(copies);
                    if (batch != null)
                    {
                        for (int i = 0; i < copies.Count; i++)
                        {
                            foreach (var form in batch[i]) Register(s, form);
                            _copyForms[copies[i].Id] = batch[i];
                        }
                        native += copies.Count;
                        continue;
                    }
                }
                foreach (var r in copies)
                {
                    string why;
                    bool turned = r.RotAxis >= 0 && Math.Abs(r.RotDeg) > 1e-9;
                    bool angleFlexes = s.Rotate != null && _spec.Mode == SpecModes.Parametric && !IsPlainNumber(s.Rotate.Angle);
                    if (angleFlexes && s.Kind == SolidKinds.Box && s.Repeat == null)
                    {
                        try
                        {
                            var f = TurnedBox(s, r);
                            Register(s, f);
                            _copyForms[r.Id] = new List<GenericForm> { f };
                            native++;
                            continue;
                        }
                        catch (Exception e) { _rep.Warnings.Add($"Solid '{r.Id}': the angle could not be made parametric, so it is fixed at {r.RotDeg:0.#}° ({e.Message.TrimEnd('.')})."); }
                    }
                    else if (angleFlexes && !(s.Repeat?.IsCircular ?? false))
                        _rep.Warnings.Add($"Solid '{r.Id}': the angle is fixed at {r.RotDeg:0.#}° (only a single box flexes its angle; for repeated blades use a nested blade family with its own angle).");
                    try
                    {
                        var forms = TryNative(r, !s.IsVoid);
                        bool profileConstrained = s.Repeat == null && !turned && FlexInternalProfiles(s, r, forms);
                        if (s.Kind == SolidKinds.Revolve && s.Repeat == null)
                        { LinkRevolveAngles(s, forms); if (!profileConstrained) FlexTube(s, r, forms); }
                        if (s.Kind == SolidKinds.Cylinder && s.Repeat == null && !turned && !profileConstrained) FlexCylinder(s, r, forms);
                        if (s.Kind == SolidKinds.Polygon && s.Repeat == null && !turned) FlexPolygon(s, r, forms);
                        if (turned)
                            ElementTransformUtils.RotateElements(_doc, forms.Select(f => f.Id).ToList(), TurnAxis(r), r.RotDeg * Math.PI / 180);
                        foreach (var f in forms) Register(s, f);
                        _copyForms[r.Id] = forms.ToList();
                        native++;
                        continue;
                    }
                    catch (Exception e) { why = e.Message.TrimEnd('.'); }
                    try
                    {
                        var solid = GeometrySolid(r, ShortTolFt);
                        if (turned)
                        {
                            var ax = TurnAxis(r);
                            solid = SolidUtils.CreateTransformed(solid, Transform.CreateRotationAtPoint(ax.Direction, r.RotDeg * Math.PI / 180, ax.GetEndPoint(0)));
                        }
                        if (s.IsVoid) voids.Add((r.Id, solid)); else freeSolids.Add((s, r.Id, solid));
                        _rep.Warnings.Add($"{Cap(KindLabel(r.Kind))} '{r.Id}' was built as free form (not editable in the Family Editor): {why}");
                    }
                    catch (Exception e) { _rep.Warnings.Add($"Solid '{r.Id}' was skipped: {why}; free form also failed: {e.Message}"); }
                }
            }
            foreach (var (s, id, solid0) in freeSolids)
            {
                Solid solid = solid0;
                foreach (var (_, v) in voids)
                {
                    try
                    {
                        var cut = BooleanOperationsUtils.ExecuteBooleanOperation(solid, v, BooleanOperationsType.Difference);
                        if (cut != null && cut.Volume > 1e-9) solid = cut;
                    }
                    catch { /* non-overlapping or degenerate: keep the solid */ }
                }
                try { Register(s, FreeFormElement.Create(_doc, solid)); }
                catch (Exception e) { _rep.Warnings.Add($"Solid '{id}' could not be created: {e.Message}"); }
            }
            foreach (var (id, _) in voids)
                _rep.Warnings.Add($"Void '{id}' is free form, so it only cuts other free-form parts.");
            if (native > 0) _rep.Passed.Add($"{native} part(s) built as native Revit forms.");
        }

        /// <summary>Regenerate once for a repeated set of simple extrusions, then verify every copy.</summary>
        private List<List<GenericForm>> TryNativeCopies(List<ResolvedSolid> copies)
        {
            using (var st = new SubTransaction(_doc))
            {
                st.Start();
                try
                {
                    var forms = copies.Select(copy => NativeForms(copy, true)).ToList();
                    _doc.Regenerate();
                    if (forms.Any(HasEmptyForm))
                    {
                        st.RollBack();
                        return null;
                    }
                    return st.Commit() == TransactionStatus.Committed ? forms : null;
                }
                catch (Autodesk.Revit.Exceptions.RegenerationFailedException)
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    throw;
                }
                catch (Exception)
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    return null; // Retry individually to preserve working copies and existing fallback behavior.
                }
            }
        }

        private static bool HasEmptyForm(List<GenericForm> forms) =>
            forms.Any(f => !f.IsValidObject || Volume(f) <= 1e-9);

        /// <summary>
        /// Native forms in their own sub-transaction: Revit can accept a form and still fail to make its shape, so each solid
        /// is regenerated and checked for volume; anything empty is rolled back and the part falls back to free form.
        /// </summary>
        private List<GenericForm> TryNative(ResolvedSolid r, bool solid)
        {
            using (var st = new SubTransaction(_doc))
            {
                st.Start();
                try
                {
                    var forms = NativeForms(r, solid);
                    _doc.Regenerate();
                    if (solid && HasEmptyForm(forms))
                        throw new InvalidOperationException("Revit could not make the shape from this profile");
                    st.Commit();
                    return forms;
                }
                catch
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    throw;
                }
            }
        }

        private static string KindLabel(string kind)
        {
            switch (kind)
            {
                case SolidKinds.Revolve: return "revolve";
                case SolidKinds.Loft: return "blend";
                case SolidKinds.Sweep: return "sweep";
                case SolidKinds.SweptBlend: return "swept blend";
                default: return "extrusion";
            }
        }

        private static string Cap(string t) => string.IsNullOrEmpty(t) ? t : char.ToUpperInvariant(t[0]) + t.Substring(1);

        private void Register(SolidSpec s, GenericForm form)
        {
            _forms.Add((s, form));
            if (s.IsVoid || string.IsNullOrWhiteSpace(s.Material)) return;
            var ms = _spec.Materials.First(m => string.Equals(m.Name, s.Material, StringComparison.OrdinalIgnoreCase));
            var elemParam = form.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM);
            if (elemParam == null) return;
            if (!string.IsNullOrWhiteSpace(ms.Param) && _params.TryGetValue(ms.Param, out var fp))
            {
                try { _fm.AssociateElementParameterToFamilyParameter(elemParam, fp); return; }
                catch (Exception e) { _rep.Warnings.Add($"Could not link '{s.Id}' to '{ms.Param}': {e.Message}"); }
            }
            if (_materials.TryGetValue(ms.Name, out var id) && !elemParam.IsReadOnly) elemParam.Set(id);
        }

        // ---------------------------------------------------------------- native forms

        /// <summary>The native Revit form(s) for a part. Throws with a plain reason when Revit can't make it natively.</summary>
        private List<GenericForm> NativeForms(ResolvedSolid r, bool solid)
        {
            switch (r.Kind)
            {
                case SolidKinds.Box:
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                case SolidKinds.Extrude:
                    return One(NativeExtrusion(r, solid) ?? throw new InvalidOperationException("the profile could not be drawn"));
                case SolidKinds.Revolve: return One(NativeRevolve(r, solid));
                case SolidKinds.Loft: return NativeBlends(r, solid);
                case SolidKinds.Sweep: return NativeSweeps(r, solid);
                case SolidKinds.SweptBlend: return One(NativeSweptBlend(r, solid));
                default: throw new InvalidOperationException($"unknown kind '{r.Kind}'");
            }
        }

        private static List<GenericForm> One(GenericForm f) => new List<GenericForm> { f };

        private static CurveArray Arr(IEnumerable<Curve> curves)
        {
            var a = new CurveArray();
            foreach (var c in curves) a.Append(c);
            return a;
        }

        private static CurveArrArray ArrArr(IEnumerable<IEnumerable<Curve>> loops)
        {
            var aa = new CurveArrArray();
            foreach (var l in loops) aa.Append(Arr(l));
            return aa;
        }

        /// <summary>Revolve: the [r, h] profile in the plane through the axis, turned from AngleStart to AngleEnd.</summary>
        private GenericForm NativeRevolve(ResolvedSolid r, bool solid)
        {
            int ax = SpecResolver.AxisIndex(r.Axis ?? "z");
            int[] o = SpecResolver.OtherAxes(ax);
            var c = new double[3]; c[o[0]] = r.Center[0]; c[o[1]] = r.Center[1];
            XYZ origin = U.P(c[0], c[1], c[2]), a = U.Axis(ax), e = U.Axis(o[0]);
            var plane = Plane.CreateByOriginAndBasis(origin, e, a);
            var sp = SketchPlane.Create(_doc, plane);
            var axis = Line.CreateBound(origin, origin + a);
            double a0 = r.AngleStart * Math.PI / 180, a1 = r.AngleEnd * Math.PI / 180;
            if (r.TubeRadius > 0)
            {
                // Round section: true circles (outer, and inner for a pipe) so the bend is smooth and the angle can flex.
                return _doc.FamilyCreate.NewRevolution(solid, ArrArr(RevolveTubeLoops(r, origin, a, e)), sp, axis, a0, a1);
            }
            var pts = CleanClosedPoints(r.Points.Select(p => origin + a.Multiply(U.Mm(p[1])) + e.Multiply(U.Mm(p[0]))), ShortTolFt);
            var curves = new List<Curve>();
            for (int i = 0; i < pts.Count; i++)
            {
                XYZ p0 = pts[i], p1 = pts[(i + 1) % pts.Count];
                if (p0.DistanceTo(p1) >= ShortTolFt) curves.Add(Line.CreateBound(p0, p1));
            }
            if (curves.Count < 3) throw new InvalidOperationException("revolve profile has fewer than 3 valid edges above Revit's ShortCurveTolerance");
            return _doc.FamilyCreate.NewRevolution(solid, ArrArr(new[] { curves }), sp, axis, a0, a1);
        }

        /// <summary>
        /// A revolve whose start or end angle is an angle parameter follows it: Revit's Start/End Angle properties are
        /// associated with the family parameter (elbows that bend with Angle).
        /// </summary>
        private void LinkRevolveAngles(SolidSpec s, IEnumerable<GenericForm> forms)
        {
            if (_spec.Mode != SpecModes.Parametric || s.Angle == null) return;
            var rev = forms.OfType<Revolution>().FirstOrDefault();
            if (rev == null) return;
            for (int i = 0; i < Math.Min(2, s.Angle.Count); i++)
            {
                var t = s.Angle[i];
                if (t == null || t.Type != JTokenType.String || IsPlainNumber(t)) continue;
                string name = ((string)t).Trim();
                var ps = _spec.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) && x.Kind == ParamKinds.Angle);
                if (ps == null || !_params.TryGetValue(ps.Name, out var fp))
                {
                    _rep.Warnings.Add($"Solid '{s.Id}': the revolve angle '{name}' is not an angle parameter, so it is fixed as built.");
                    continue;
                }
                try
                {
                    var ep = rev.get_Parameter(i == 0 ? BuiltInParameter.REVOLUTION_START_ANGLE : BuiltInParameter.REVOLUTION_END_ANGLE);
                    _fm.AssociateElementParameterToFamilyParameter(ep, fp);
                    _rep.Passed.Add($"Solid '{s.Id}': the {(i == 0 ? "start" : "end")} angle follows '{ps.Name}'.");
                }
                catch (Exception e) { _rep.Warnings.Add($"Solid '{s.Id}': the revolve angle could not follow '{ps.Name}' ({e.Message.TrimEnd('.')})."); }
            }
        }

        /// <summary>
        /// A tube revolve (an elbow body) whose radius or bend is a parameter expression flexes in Revit: its profile circle
        /// gets a labelled diameter dimension and a labelled dimension from the revolve axis to the circle (the axis to the
        /// far side of the circle = bend + radius), so pipe size and bend radius from a lookup table reshape it.
        /// </summary>
        private void FlexTube(SolidSpec s, ResolvedSolid r, IEnumerable<GenericForm> forms)
        {
            if (_skipAutomaticDimensions || _spec.Mode != SpecModes.Parametric || r.TubeRadius <= 0) return;
            bool fixedSize = IsPlainNumber(s.Radius) && IsPlainNumber(s.Bend) && (s.InnerRadius == null || IsPlainNumber(s.InnerRadius));
            if (fixedSize) return;
            var rev = forms.OfType<Revolution>().FirstOrDefault();
            if (rev == null) return;
            try
            {
                int ax = SpecResolver.AxisIndex(r.Axis ?? "z");
                int[] o = SpecResolver.OtherAxes(ax);
                var view = ViewAlong(3 - ax - o[0]);
                var axisRef = rev.Axis?.GeometryCurve?.Reference ?? throw new InvalidOperationException("the revolve axis has no reference");
                var arcs = rev.Sketch.Profile.Cast<CurveArray>().SelectMany(ca => ca.Cast<Curve>()).OfType<Arc>().ToList();
                XYZ e = U.Axis(o[0]), a = U.Axis(ax);
                string bend = s.Bend.ToString().Trim();
                int made = 0;
                foreach (var (rad, expr, tag) in new[] { (r.TubeRadius, s.Radius, "Outer"), (r.TubeInner, s.InnerRadius, "Inner") })
                {
                    if (rad <= 0 || expr == null) continue;
                    var arc = arcs.FirstOrDefault(x => Math.Abs(x.Radius - U.Mm(rad)) < 1e-6);
                    if (arc == null) continue;
                    string radius = expr.ToString().Trim();
                    var dd = _doc.FamilyCreate.NewDiameterDimension(view, arc.Reference, arc.Center + (e + a).Normalize() * U.Mm(rad * 1.6));
                    LabelShapeDimension(dd, $"FF {s.Id} {tag} Diameter", $"2 * ({radius})");
                    // From the axis to the circle: Revit measures to the far side of the circle.
                    var refs = new ReferenceArray(); refs.Append(axisRef); refs.Append(arc.Reference);
                    var axisPt = arc.Center - e * arc.Center.Subtract(rev.Axis.GeometryCurve.GetEndPoint(0)).DotProduct(e) + a * U.Mm(rad * 1.4 + 10);
                    var ld = _doc.FamilyCreate.NewDimension(view, Line.CreateBound(axisPt, axisPt + e * U.Mm(r.TubeBend + rad)), refs);
                    double got = ld.Value ?? 0, far = U.Mm(r.TubeBend + rad), mid = U.Mm(r.TubeBend), near = U.Mm(r.TubeBend - rad);
                    string reach = Math.Abs(got - far) < 1e-6 ? $"({bend}) + ({radius})" : Math.Abs(got - mid) < 1e-6 ? bend
                        : Math.Abs(got - near) < 1e-6 ? $"({bend}) - ({radius})" : null;
                    if (reach == null) { _doc.Delete(ld.Id); throw new InvalidOperationException($"the axis dimension measured {got * 304.8:0.#} mm"); }
                    LabelShapeDimension(ld, $"FF {s.Id} {tag} Reach", reach);
                    made++;
                }
                if (made > 0) _rep.Passed.Add($"Solid '{s.Id}': the bend's diameter and radius follow the parameters.");
            }
            catch (Exception ex) { _rep.Warnings.Add($"Solid '{s.Id}': the bend keeps its built size ({ex.Message.TrimEnd('.')})."); }
        }

        /// <summary>
        /// A cylinder, ring or pipe whose radius is a parameter expression (a clamp sized from the pipe, a rod from a table)
        /// flexes in Revit: each circle of its sketch gets a labelled diameter dimension. Its ends follow planes through
        /// LockFaces. A centre given as an expression is constrained when Revit accepts the position dimension.
        /// </summary>
        private void FlexCylinder(SolidSpec s, ResolvedSolid r, IEnumerable<GenericForm> forms)
        {
            if (_skipAutomaticDimensions || _spec.Mode != SpecModes.Parametric) return;
            bool radiusFlexes = !IsPlainNumber(s.Radius) || (s.InnerRadius != null && !IsPlainNumber(s.InnerRadius));
            bool centreFlexes = s.Center != null && s.Center.Any(c => c != null && !IsPlainNumber(c));
            if (!radiusFlexes && !centreFlexes) return;
            var ext = forms.OfType<Extrusion>().FirstOrDefault();
            if (ext == null) return;
            try
            {
                int ax = SpecResolver.AxisIndex(string.IsNullOrEmpty(s.Axis) ? "z" : s.Axis);
                var view = ViewAlong(ax);
                var circles = ext.Sketch.Profile.Cast<CurveArray>().Select(loop => loop.Cast<Curve>().OfType<Arc>().ToList()).ToList();
                var arcs = circles.SelectMany(loop => loop).ToList();
                int[] o = SpecResolver.OtherAxes(ax);
                XYZ e = U.Axis(o[0]), f = U.Axis(o[1]);
                int made = 0;
                foreach (var (rad, expr, tag) in new[] { (Eval(s.Radius), s.Radius, "Outer"), (s.InnerRadius == null ? 0 : Eval(s.InnerRadius), s.InnerRadius, "Inner") })
                {
                    if (rad <= 0 || expr == null || IsPlainNumber(expr)) continue;
                    var arc = arcs.FirstOrDefault(x => Math.Abs(x.Radius - U.Mm(rad)) < 1e-6);
                    if (arc == null) continue;
                    var dd = _doc.FamilyCreate.NewDiameterDimension(view, arc.Reference, arc.Center + (e + f).Normalize() * U.Mm(rad * 1.6));
                    LabelShapeDimension(dd, $"FF {s.Id} {tag} Diameter", $"2 * ({expr.ToString().Trim()})");
                    made++;
                }
                if (made > 0) _rep.Passed.Add($"Solid '{s.Id}': its diameter follows the parameters.");

                // Revit accepts an alignment between a centre mark and a reference plane.
                // The plane's labelled dimension drives the position independently of the radius.
                if (!centreFlexes) return;
                var centres = new List<Reference>();
                foreach (var loop in circles)
                {
                    var arcRef = loop.FirstOrDefault()?.Reference;
                    if (arcRef == null || !(_doc.GetElement(arcRef.ElementId) is CurveElement curve)) continue;
                    var centerMark = curve.get_Parameter(BuiltInParameter.ARC_CURVE_CNTR_MRK_VISIBLE);
                    if (centerMark != null && !centerMark.IsReadOnly && centerMark.AsInteger() == 0) centerMark.Set(1);
                    if (curve.CenterPointReference != null) centres.Add(curve.CenterPointReference);
                }
                for (int k = 0; k < 2 && k < s.Center.Count; k++)
                {
                    var tok = s.Center[k];
                    if (tok == null || IsPlainNumber(tok)) continue;
                    string name = ((string)tok).Trim();
                    try
                    {
                        if (centres.Count == 0) throw new InvalidOperationException("the circle has no sketch centre reference");
                        if (!_res.IsPlane(name)) throw new InvalidOperationException("the centre expression has no usable driving plane");
                        var plane = PlaneRef(name);
                        foreach (var centre in centres) _doc.FamilyCreate.NewAlignment(view, plane, centre).IsLocked = true;
                        _rep.Passed.Add($"Solid '{s.Id}': its centre follows '{name}'.");
                    }
                    catch (Exception ex) { _rep.Warnings.Add($"Solid '{s.Id}': its {"XYZ"[o[k]]} position stays as built ({ex.Message.TrimEnd('.')})."); }
                }
            }
            catch (Exception ex) { _rep.Warnings.Add($"Solid '{s.Id}': the diameter keeps its built size ({ex.Message.TrimEnd('.')})."); }
        }

        private double Eval(JToken t) { try { return _res.Eval(t); } catch { return 0; } }

        /// <summary>Drive each flat of a regular native nut profile with a labelled offset plane, and its bore with a diameter.</summary>
        private void FlexPolygon(SolidSpec s, ResolvedSolid r, IEnumerable<GenericForm> forms)
        {
            if (_skipAutomaticDimensions || _spec.Mode != SpecModes.Parametric) return;
            JToken size = s.AcrossFlats ?? s.Radius;
            if (size == null || IsPlainNumber(size) && (s.InnerRadius == null || IsPlainNumber(s.InnerRadius)) &&
                (s.Center == null || s.Center.All(IsPlainNumber))) return;
            var ext = forms.OfType<Extrusion>().FirstOrDefault();
            if (ext == null) return;
            int axis = SpecResolver.AxisIndex(r.Axis);
            int[] uv = SpecResolver.OtherAxes(axis);
            var axisDir = U.Axis(axis);
            var view = ViewAlong(axis);
            var added = new List<string>();
            using (var tx = new SubTransaction(_doc))
            {
                tx.Start();
                try
                {
                    // A fixed plane away from the nut keeps every labelled distance positive even when a center moves.
                    double baseline = Math.Max(1000, Math.Abs(r.Center[0]) + Math.Abs(r.Center[1]) + r.Radius + 500);
                    double length = U.Mm(baseline + 300);
                    string Text(JToken token)
                    {
                        if (token?.Type != JTokenType.String) return token?.ToString() ?? "0";
                        string name = token.Value<string>().Trim();
                        if (BuiltInPlanes.TryGet(name, out _)) return "0";
                        var plane = _spec.Planes.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                        return plane != null ? plane.Offset.ToString() : name;
                    }
                    string Number(double x) => x.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);
                    if (!IsPlainNumber(size) || (s.Center != null && s.Center.Any(t => !IsPlainNumber(t))))
                    {
                        string apothem = s.AcrossFlats != null ? $"({Text(size)}) / 2" : $"({Text(size)}) * {Number(Math.Cos(Math.PI / r.Sides))}";
                        for (int i = 0; i < r.Sides; i++)
                        {
                            var a = r.Points[i]; var b = r.Points[(i + 1) % r.Sides];
                            double nu = a[0] + b[0], nv = a[1] + b[1], norm = Math.Sqrt(nu * nu + nv * nv);
                            nu /= norm; nv /= norm;
                            XYZ normal = U.Axis(uv[0]) * nu + U.Axis(uv[1]) * nv;
                            XYZ tangent = axisDir.CrossProduct(normal);
                            double offset = nu * r.Center[0] + nv * r.Center[1] + r.Radius * Math.Cos(Math.PI / r.Sides);
                            XYZ start = normal * U.Mm(-baseline), end = normal * U.Mm(offset);
                            var datum = _doc.FamilyCreate.NewReferencePlane(start - tangent * length, start + tangent * length, axisDir, view);
                            datum.Name = FreePlaneName($"FF {s.Id} Flat {i + 1} Datum");
                            datum.Pinned = true;
                            var target = _doc.FamilyCreate.NewReferencePlane(end - tangent * length, end + tangent * length, axisDir, view);
                            target.Name = FreePlaneName($"FF {s.Id} Flat {i + 1}");
                            _doc.Regenerate();
                            var refs = new ReferenceArray(); refs.Append(datum.GetReference()); refs.Append(target.GetReference());
                            XYZ along = tangent * U.Mm(80 + 20 * i);
                            var dim = _doc.FamilyCreate.NewDimension(view, Line.CreateBound(start + along, end + along), refs);
                            string formula = $"{Number(baseline)} + (({Text(s.Center[0])}) + {Number(_templateOriginMm[uv[0]])}) * {Number(nu)} + (({Text(s.Center[1])}) + {Number(_templateOriginMm[uv[1]])}) * {Number(nv)} + {apothem}";
                            string paramName = UniqueParamName($"FF {s.Id} Flat {i + 1}");
                            var fp = U.AddParam(_fm, paramName, ParamKinds.Length, UsesInstance(formula), constraintsGroup: true);
                            _fm.Set(fp, dim.Value ?? U.Mm(baseline + offset));
                            dim.FamilyLabel = fp;
                            _fm.SetFormula(fp, FormulaUnits.ToRevit(formula, FormulaDimension, 1, FormulaName));
                            _params[paramName] = fp; added.Add(paramName);
                            // Constrain the sketch edge itself. A planar face alignment can leave the adjacent
                            // sketch edges free to change slope when the across-flats dimension changes.
                            _doc.Regenerate();
                            var edge = ext.Sketch.Profile.Cast<CurveArray>().SelectMany(loop => loop.Cast<Curve>()).OfType<Line>()
                                .FirstOrDefault(l => Math.Abs(l.GetEndPoint(0).DotProduct(normal) - U.Mm(offset)) < U.Mm(0.05) &&
                                                     Math.Abs(l.GetEndPoint(1).DotProduct(normal) - U.Mm(offset)) < U.Mm(0.05));
                            if (edge?.Reference == null) throw new InvalidOperationException("the polygon sketch flat reference is unavailable");
                            _doc.FamilyCreate.NewAlignment(view, target.GetReference(), edge.Reference).IsLocked = true;
                        }
                    }
                    if (s.InnerRadius != null && r.InnerRadius > 0)
                    {
                        _doc.Regenerate();
                        var arc = ext.Sketch.Profile.Cast<CurveArray>().SelectMany(loop => loop.Cast<Curve>())
                            .OfType<Arc>().FirstOrDefault(x => Math.Abs(x.Radius - U.Mm(r.InnerRadius)) < 1e-6);
                        if (arc == null) throw new InvalidOperationException("the nut bore has no sketch circle");
                        if (!IsPlainNumber(s.InnerRadius))
                        {
                            var dd = _doc.FamilyCreate.NewDiameterDimension(view, arc.Reference,
                                arc.Center + (U.Axis(uv[0]) + U.Axis(uv[1])).Normalize() * U.Mm(r.InnerRadius * 1.6));
                            string formula = $"2 * ({Text(s.InnerRadius)})";
                            string name = UniqueParamName($"FF {s.Id} Bore Diameter");
                            var fp = U.AddParam(_fm, name, ParamKinds.Length, UsesInstance(formula), constraintsGroup: true);
                            _fm.Set(fp, dd.Value ?? U.Mm(r.InnerRadius * 2));
                            dd.FamilyLabel = fp; _fm.SetFormula(fp, FormulaUnits.ToRevit(formula, FormulaDimension, 1, FormulaName));
                            _params[name] = fp; added.Add(name);
                        }
                        _doc.Regenerate();
                        var arcRef = ext.Sketch.Profile.Cast<CurveArray>().SelectMany(loop => loop.Cast<Curve>())
                            .OfType<Arc>().FirstOrDefault()?.Reference;
                        if (arcRef != null && _doc.GetElement(arcRef.ElementId) is CurveElement curve)
                        {
                            var mark = curve.get_Parameter(BuiltInParameter.ARC_CURVE_CNTR_MRK_VISIBLE);
                            if (mark != null && !mark.IsReadOnly && mark.AsInteger() == 0) mark.Set(1);
                            _doc.Regenerate();
                            foreach (var center in s.Center.Where(t => t.Type == JTokenType.String && _res.IsPlane(t.Value<string>())))
                                if (curve.CenterPointReference != null)
                                    _doc.FamilyCreate.NewAlignment(view, PlaneRef(center.Value<string>()), curve.CenterPointReference).IsLocked = true;
                        }
                    }
                    _doc.Regenerate();
                    if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rejected the nut constraints");
                    _shapeDimensionParameters.UnionWith(added);
                    if (added.Count > 0) _rep.Passed.Add($"Solid '{s.Id}': regular polygon flats and bore follow the host dimensions.");
                }
                catch (Exception e)
                {
                    if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack();
                    foreach (var name in added) _params.Remove(name);
                    _rep.Warnings.Add($"Solid '{s.Id}': regular polygon profile constraints could not be made ({e.Message}).");
                }
            }
        }

        /// <summary>Constrain the original sketch coordinates, including internal and sloped profile edges.
        /// Locking only the overall faces of a revolve leaves its inner radii and wall thickness free to deform.</summary>
        private bool FlexInternalProfiles(SolidSpec solid, ResolvedSolid resolved, List<GenericForm> forms)
        {
            if (_skipAutomaticDimensions || _spec.Mode != SpecModes.Parametric || solid.Rotate != null) return false;
            try
            {
                if (solid.Kind == SolidKinds.Loft)
                {
                    var sections = solid.Sections?.Count > 0 ? solid.Sections : new List<LoftSection> { solid.Bottom, solid.Top };
                    var blends = forms.OfType<Blend>().ToList();
                    for (int i = 0; i < blends.Count && i + 1 < sections.Count; i++)
                    {
                        FlexBlendSection(solid.Id, $"Section {i + 1} Bottom", sections[i], blends[i].BottomSketch);
                        FlexBlendSection(solid.Id, $"Section {i + 2} Top", sections[i + 1], blends[i].TopSketch);
                    }
                    return false; // The axial face constraints of a loft are still required.
                }
                if (solid.Kind == SolidKinds.Sweep || solid.Kind == SolidKinds.SweptBlend)
                {
                    FlexSweepSections(solid, resolved, forms);
                    return false; // Path/end constraints are separate from cross-section dimensions.
                }
                var plan = ProfileSketchPlan.ForSolid(_spec, solid)?.Translate(_templateOriginMm);
                if (plan == null || !plan.IsDriven(_spec)) return false;
                var revolution = forms.OfType<Revolution>().FirstOrDefault();
                var extrusion = forms.OfType<Extrusion>().FirstOrDefault();
                var sketch = revolution?.Sketch ?? extrusion?.Sketch;
                if (sketch == null || !ConstrainProfileSketch(solid.Id, plan, sketch, revolution?.Axis)) return false;
                _constrainedProfileSolids.Add(solid.Id);
                return true;
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex)
            {
                _rep.Warnings.Add($"Solid '{solid.Id}': internal profile dimensions could not all be constrained ({ex.Message.TrimEnd('.')}).");
                return false;
            }
        }

        private void FlexBlendSection(string id, string tag, LoftSection section, Sketch sketch)
        {
            var plan = ProfileSketchPlan.ForLoftSection(_spec, section)?.Translate(_templateOriginMm);
            if (plan != null && plan.IsDriven(_spec) && sketch != null) ConstrainProfileSketch(id + " " + tag, plan, sketch, null);
        }

        private void FlexSweepSections(SolidSpec solid, ResolvedSolid resolved, List<GenericForm> forms)
        {
            if (resolved.Path?.Count < 2 || forms.Count != 1) return;
            var start = resolved.Path[0]; var end = resolved.Path[resolved.Path.Count - 1];
            var tangent = U.P(end[0] - start[0], end[1] - start[1], end[2] - start[2]).Normalize();
            // A principal-axis straight sweep has a profile plane that can be dimensioned in a family view.
            if (resolved.Path.Count != 2 || Enumerable.Range(0, 3).All(a => Math.Abs(tangent[a]) < 1 - 1e-8)) return;
            var (u, v) = ProfileFrame(tangent);
            int AxisOf(XYZ direction) => Enumerable.Range(0, 3).OrderByDescending(a => Math.Abs(direction[a])).First();
            var axes = new[] { AxisOf(u), AxisOf(v) };
            var signs = new[] { u[axes[0]] > 0 ? 1 : -1, v[axes[1]] > 0 ? 1 : -1 };
            void Section(string tag, LoftSection section, JToken inner, List<JToken> pathPoint, Sketch sketch)
            {
                var plan = ProfileSketchPlan.ForSweepSection(_spec, section, inner, pathPoint, axes, signs)?.Translate(_templateOriginMm);
                if (plan != null && plan.IsDriven(_spec) && sketch != null)
                    ConstrainProfileSketch(solid.Id + tag, plan, sketch, null, circleCenterOnPath: true);
            }
            if (forms[0] is Sweep sweep)
                Section("", new LoftSection { Profile = solid.Profile, Radius = solid.Radius, Size = solid.Size }, solid.InnerRadius, solid.Path[0], sweep.ProfileSketch);
            if (forms[0] is SweptBlend blend)
            {
                Section(" Start", solid.Start, null, solid.Path[0], blend.BottomSketch);
                Section(" End", solid.End, null, solid.Path[solid.Path.Count - 1], blend.TopSketch);
            }
        }

        private bool ConstrainProfileSketch(string id, ProfileSketchPlan plan, Sketch sketch, ModelCurve revolutionAxis, bool circleCenterOnPath = false)
        {
            var previous = new HashSet<string>(_shapeDimensionParameters, StringComparer.OrdinalIgnoreCase);
            using (var tx = new SubTransaction(_doc))
            {
                tx.Start();
                try
                {
                    int normalAxis = 3 - plan.Axes[0] - plan.Axes[1];
                    var view = ViewAlong(normalAxis);
                    var normal = U.Axis(normalAxis);
                    var targets = new Dictionary<(int coordinate, string formula), ReferencePlane>();
                    var datums = new ReferencePlane[2];
                    var datumOffsets = new[] { plan.Datum(_spec, 0), plan.Datum(_spec, 1) };
                    double extent = U.Mm(Math.Max(1000, _extMax.Zip(_extMin, (a, b) => Math.Max(Math.Abs(a), Math.Abs(b))).Max() + 500));
                    int added = 0;

                    ReferencePlane MakePlane(int coordinate, double offset, string name, bool pinned)
                    {
                        XYZ origin = U.Axis(plan.Axes[coordinate]) * U.Mm(offset);
                        XYZ tangent = U.Axis(plan.Axes[1 - coordinate]);
                        var plane = _doc.FamilyCreate.NewReferencePlane(origin - tangent * extent, origin + tangent * extent, normal, view);
                        plane.Name = FreePlaneName(name);
                        plane.Pinned = pinned;
                        return plane;
                    }

                    ReferencePlane DatumPlane(int coordinate)
                    {
                        if (datums[coordinate] == null)
                            datums[coordinate] = MakePlane(coordinate, datumOffsets[coordinate], $"FF {id} Profile {"UV"[coordinate]} Datum", true);
                        return datums[coordinate];
                    }

                    void DimensionCoordinate(int coordinate, string formula, Reference reference, string name, double otherOffset)
                    {
                        var datum = DatumPlane(coordinate);
                        _doc.Regenerate();
                        double datumOffset = datumOffsets[coordinate], value = _res.Eval(new JValue(formula));
                        XYZ axis = U.Axis(plan.Axes[coordinate]);
                        XYZ offset = U.Axis(plan.Axes[1 - coordinate]) * U.Mm(otherOffset);
                        var refs = new ReferenceArray(); refs.Append(datum.GetReference()); refs.Append(reference);
                        var dim = _doc.FamilyCreate.NewDimension(view,
                            Line.CreateBound(axis * U.Mm(datumOffset) + offset, axis * U.Mm(value) + offset), refs);
                        string distance = $"({formula}) - ({ProfileSketchPlan.Number(datumOffset)})";
                        double expected = U.Mm(value - datumOffset);
                        if (!dim.Value.HasValue || Math.Abs(dim.Value.Value - expected) > U.Mm(0.05))
                            throw new InvalidOperationException("the dimension measured a different sketch coordinate");
                        LabelShapeDimension(dim, name, distance);
                    }

                    ReferencePlane Target(int coordinate, string formula)
                    {
                        var key = (coordinate, formula.ToUpperInvariant());
                        if (targets.TryGetValue(key, out var existing)) return existing;
                        double value = _res.Eval(new JValue(formula));
                        bool driven = ProfileSketchPlan.IsDriven(_spec, formula);
                        string name = $"FF {id} Profile {"UV"[coordinate]} {targets.Count + 1}";
                        var plane = MakePlane(coordinate, value, name, !driven);
                        if (driven)
                        {
                            _doc.Regenerate();
                            DimensionCoordinate(coordinate, formula, plane.GetReference(), name, 30 + 12 * targets.Count);
                        }
                        targets[key] = plane;
                        return plane;
                    }

                    void LockCoordinate(int coordinate, string formula, ReferencePlane target, Reference reference, double otherOffset)
                    {
                        bool aligned = false;
                        using (var alignment = new SubTransaction(_doc))
                        {
                            alignment.Start();
                            try
                            {
                                _doc.FamilyCreate.NewAlignment(view, target.GetReference(), reference).IsLocked = true;
                                aligned = alignment.Commit() == TransactionStatus.Committed;
                            }
                            catch (Autodesk.Revit.Exceptions.RegenerationFailedException)
                            {
                                if (alignment.HasStarted() && !alignment.HasEnded()) alignment.RollBack();
                                throw;
                            }
                            catch
                            {
                                if (alignment.HasStarted() && !alignment.HasEnded()) alignment.RollBack();
                            }
                        }
                        // A native sketch may reject a plane alignment on an otherwise valid reference.
                        // A labelled distance to the fixed datum drives that same coordinate directly.
                        if (!aligned) DimensionCoordinate(coordinate, formula, reference, $"FF {id} Profile Coordinate {added + 1}", otherOffset);
                    }

                    if (revolutionAxis != null && plan.RevolutionAxis != null && ProfileSketchPlan.IsDriven(_spec, plan.RevolutionAxis))
                    {
                        var target = Target(0, plan.RevolutionAxis);
                        _doc.Regenerate();
                        var axisRef = revolutionAxis.GeometryCurve.Reference ?? throw new InvalidOperationException("the revolution axis has no sketch reference");
                        LockCoordinate(0, plan.RevolutionAxis, target, axisRef, 0);
                    }

                    foreach (var loop in plan.Loops)
                    {
                        var points = loop.Points.Select(p => p.Select(f => _res.Eval(new JValue(f))).ToArray()).ToList();
                        foreach (var coordinate in loop.Constraints)
                        {
                            var target = Target(coordinate.Coordinate, coordinate.Expression);
                            _doc.Regenerate();
                            int i = coordinate.Vertex;
                            var from = points[i]; var to = points[(i + 1) % points.Count];
                            var edge = FindSketchEdge(sketch, plan.Axes, from, to, loop.Arcs.ContainsKey(i));
                            Reference reference = null;
                            if (edge != null)
                                reference = SketchCoordinateReference(sketch, edge, plan.Axes, from, coordinate.AlongEdge);
                            if (reference == null && !coordinate.AlongEdge)
                            {
                                int previousIndex = (i + points.Count - 1) % points.Count;
                                var previousEdge = FindSketchEdge(sketch, plan.Axes, points[previousIndex], from, loop.Arcs.ContainsKey(previousIndex));
                                if (previousEdge != null) reference = SketchCoordinateReference(sketch, previousEdge, plan.Axes, from, false);
                            }
                            if (reference == null) throw new InvalidOperationException($"profile vertex {i + 1} has no usable sketch reference");
                            LockCoordinate(coordinate.Coordinate, coordinate.Expression, target, reference, from[1 - coordinate.Coordinate]);
                            added++;
                        }
                        foreach (var corner in loop.Arcs)
                        {
                            int i = corner.Key;
                            var arc = FindSketchEdge(sketch, plan.Axes, points[i], points[(i + 1) % points.Count], true) as Arc;
                            if (arc == null) throw new InvalidOperationException("a rounded profile corner has no matching sketch arc");
                            var arcElement = SketchArcElement(sketch, arc);
                            var reference = arcElement?.GeometryCurve?.Reference ?? arc.Reference;
                            if (reference == null) throw new InvalidOperationException("a rounded profile corner has no radius reference");
                            var dimension = _doc.FamilyCreate.NewDiameterDimension(view, reference,
                                arc.Center + (arc.Evaluate(0.5, true) - arc.Center).Normalize() * arc.Radius * 1.6);
                            LabelShapeDimension(dimension, $"FF {id} Corner {added + 1}", $"2 * ({corner.Value})");
                            added++;
                        }
                    }

                    // All arcs of a circle share its center and connected endpoints. A single labelled diameter
                    // fixes the radius of the complete circle while the center alignments keep its placement.
                    foreach (var circle in plan.Circles)
                    {
                        var center = circle.Center.Select(f => _res.Eval(new JValue(f))).ToArray();
                        double radius = _res.Eval(new JValue(circle.Radius));
                        if (radius <= 0) continue;
                        var arcs = FindSketchArcs(sketch, plan.Axes, center, radius);
                        if (arcs.Count == 0) throw new InvalidOperationException("a circular section has no matching sketch arc");
                        var arc = arcs[0];
                        var model = SketchArcElement(sketch, arc);
                        var arcReference = model?.GeometryCurve?.Reference ?? arc.Reference;
                        if (arcReference == null) throw new InvalidOperationException("a circular section has no diameter reference");
                        var diameter = _doc.FamilyCreate.NewDiameterDimension(view, arcReference,
                            arc.Center + (U.Axis(plan.Axes[0]) + U.Axis(plan.Axes[1])).Normalize() * U.Mm(radius * 1.6));
                        LabelShapeDimension(diameter, $"FF {id} Profile Diameter {added + 1}", $"2 * ({circle.Radius})");
                        added++;
                        if (circleCenterOnPath) continue; // Revit hosts a sweep profile on its path.
                        var linkedCenters = new HashSet<string>();
                        foreach (var sketchArc in arcs)
                        {
                            var element = SketchArcElement(sketch, sketchArc);
                            if (element == null) throw new InvalidOperationException("a circular section has no native sketch curve");
                            var mark = element.get_Parameter(BuiltInParameter.ARC_CURVE_CNTR_MRK_VISIBLE);
                            if (mark != null && !mark.IsReadOnly && mark.AsInteger() == 0) mark.Set(1);
                            _doc.Regenerate();
                            var reference = element.CenterPointReference ?? throw new InvalidOperationException("a circular section has no center reference");
                            if (!linkedCenters.Add(reference.ConvertToStableRepresentation(_doc))) continue;
                            for (int coordinate = 0; coordinate < 2; coordinate++)
                            {
                                var target = Target(coordinate, circle.Center[coordinate]);
                                _doc.Regenerate();
                                LockCoordinate(coordinate, circle.Center[coordinate], target, reference, center[1 - coordinate]);
                                added++;
                            }
                        }
                    }
                    _doc.Regenerate();
                    // Do not keep automatic constraints that alter the original geometry at its design size.
                    foreach (var loop in plan.Loops)
                    {
                        var points = loop.Points.Select(p => p.Select(f => _res.Eval(new JValue(f))).ToArray()).ToList();
                        for (int i = 0; i < points.Count; i++)
                        {
                            bool rounded = loop.Arcs.TryGetValue(i, out string radius);
                            var edge = FindSketchEdge(sketch, plan.Axes, points[i], points[(i + 1) % points.Count], rounded);
                            if (edge == null || rounded && Math.Abs(((Arc)edge).Radius - U.Mm(_res.Eval(new JValue(radius)))) > U.Mm(0.05))
                                throw new InvalidOperationException("the profile changed while its dimensions were being constrained");
                        }
                    }
                    foreach (var circle in plan.Circles)
                    {
                        var center = circle.Center.Select(f => _res.Eval(new JValue(f))).ToArray();
                        double radius = _res.Eval(new JValue(circle.Radius));
                        if (radius > 0 && FindSketchArcs(sketch, plan.Axes, center, radius).Count == 0)
                            throw new InvalidOperationException("the circular profile changed while its dimensions were being constrained");
                    }
                    if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rejected the profile constraints");
                    _rep.Passed.Add($"Solid '{id}': {added} profile coordinates follow the original dimensions and formulas.");
                    return true;
                }
                catch (Autodesk.Revit.Exceptions.RegenerationFailedException)
                {
                    if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack();
                    throw;
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack();
                    foreach (string name in _shapeDimensionParameters.Except(previous).ToList())
                    {
                        _shapeDimensionParameters.Remove(name);
                        _params.Remove(name);
                    }
                    _rep.Warnings.Add($"Solid '{id}': internal profile dimensions could not all be constrained ({ex.Message.TrimEnd('.')}).");
                    return false;
                }
            }
        }

        private static bool SketchPointMatches(XYZ point, int[] axes, double[] expected) =>
            Math.Abs(point[axes[0]] - U.Mm(expected[0])) <= U.Mm(0.05) &&
            Math.Abs(point[axes[1]] - U.Mm(expected[1])) <= U.Mm(0.05);

        private static Curve FindSketchEdge(Sketch sketch, int[] axes, double[] a, double[] b, bool rounded) =>
            sketch.Profile.Cast<CurveArray>().SelectMany(loop => loop.Cast<Curve>())
                .Where(curve => curve.IsBound && (rounded ? curve is Arc : curve is Line)).FirstOrDefault(curve =>
                    SketchPointMatches(curve.GetEndPoint(0), axes, a) && SketchPointMatches(curve.GetEndPoint(1), axes, b) ||
                    SketchPointMatches(curve.GetEndPoint(0), axes, b) && SketchPointMatches(curve.GetEndPoint(1), axes, a));

        private static List<Arc> FindSketchArcs(Sketch sketch, int[] axes, double[] center, double radius) =>
            sketch.Profile.Cast<CurveArray>().SelectMany(loop => loop.Cast<Curve>()).OfType<Arc>()
                .Where(arc => SketchPointMatches(arc.Center, axes, center) && Math.Abs(arc.Radius - U.Mm(radius)) <= U.Mm(0.05)).ToList();

        private CurveElement SketchArcElement(Sketch sketch, Arc arc)
        {
            if (arc.Reference != null && _doc.GetElement(arc.Reference.ElementId) is CurveElement element) return element;
            foreach (var candidate in sketch.GetDependentElements(new ElementClassFilter(typeof(CurveElement)))
                .Select(x => _doc.GetElement(x)).OfType<CurveElement>())
            {
                if (!(candidate.GeometryCurve is Arc native) || !arc.Center.IsAlmostEqualTo(native.Center) ||
                    Math.Abs(arc.Radius - native.Radius) > U.Mm(0.05) || arc.IsBound != native.IsBound) continue;
                if (!arc.IsBound || arc.GetEndPoint(0).IsAlmostEqualTo(native.GetEndPoint(0)) && arc.GetEndPoint(1).IsAlmostEqualTo(native.GetEndPoint(1)) ||
                    arc.GetEndPoint(0).IsAlmostEqualTo(native.GetEndPoint(1)) && arc.GetEndPoint(1).IsAlmostEqualTo(native.GetEndPoint(0))) return candidate;
            }
            return null;
        }

        private Reference SketchCoordinateReference(Sketch sketch, Curve curve, int[] axes, double[] point, bool alongEdge)
        {
            Reference Read(Curve geometry)
            {
                try { return alongEdge ? geometry.Reference : SketchEndpoint(geometry, axes, point); }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return null; }
            }
            var reference = curve.Reference;
            if (reference != null && _doc.GetElement(reference.ElementId) is CurveElement element)
            {
                var model = Read(element.GeometryCurve);
                if (model != null) return model;
            }
            var direct = Read(curve);
            if (direct != null) return direct;
            // Some Revit releases return unreferenced geometry in Sketch.Profile. Its dependent model lines
            // carry native references. Match the actual segment to avoid locking an unrelated sketch curve.
            XYZ a = curve.GetEndPoint(0), b = curve.GetEndPoint(1);
            foreach (var candidate in sketch.GetDependentElements(new ElementClassFilter(typeof(CurveElement)))
                .Select(x => _doc.GetElement(x)).OfType<CurveElement>())
            {
                var native = candidate.GeometryCurve;
                if (native == null || !native.IsBound || (curve is Arc ? !(native is Arc) : !(native is Line))) continue;
                XYZ p = native.GetEndPoint(0), q = native.GetEndPoint(1);
                if (!(a.IsAlmostEqualTo(p) && b.IsAlmostEqualTo(q) || a.IsAlmostEqualTo(q) && b.IsAlmostEqualTo(p))) continue;
                var model = Read(native);
                if (model != null) return model;
            }
            return null;
        }

        private static Reference SketchEndpoint(Curve curve, int[] axes, double[] point)
        {
            for (int end = 0; end < 2; end++)
                if (SketchPointMatches(curve.GetEndPoint(end), axes, point)) return curve.GetEndPointReference(end);
            return null;
        }

        /// <summary>Label the measured dimension before making its parameter read-only with a formula.</summary>
        private void LabelShapeDimension(Dimension dimension, string name, string expr)
        {
            using (var tx = new SubTransaction(_doc))
            {
                tx.Start();
                try
                {
                    double measured = dimension.Value ?? 0;
                    if (measured <= U.Mm(1e-3))
                        throw new InvalidOperationException("the dimension has no measurable distance");
                    string formula = FormulaUnits.ToRevit(expr, FormulaDimension, 1, FormulaName);
                    var fp = U.AddParam(_fm, UniqueParamName(name), ParamKinds.Length, UsesInstance(expr), constraintsGroup: true);
                    _shapeDimensionParameters.Add(fp.Definition.Name);
                    _fm.Set(fp, measured);
                    dimension.FamilyLabel = fp;
                    _fm.SetFormula(fp, formula);
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit rejected the formula-driven dimension");
                    _params[fp.Definition.Name] = fp;
                }
                catch
                {
                    if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack();
                    if (dimension.IsValidObject) _doc.Delete(dimension.Id);
                    throw;
                }
            }
        }

        /// <summary>True when the expression uses an instance parameter of this family.</summary>
        private bool UsesInstance(string expr) =>
            Expr.Identifiers(expr).Any(n => _params.TryGetValue(n, out var fp) && fp.IsInstance)
            || Expr.Identifiers(expr).Any(n => _spec.Parameters.Any(p => p.Instance && string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)));

        /// <summary>Blend between each pair of sections (a 3-section loft becomes 2 stacked blends).</summary>
        private List<GenericForm> NativeBlends(ResolvedSolid r, bool solid)
        {
            var forms = new List<GenericForm>();
            for (int i = 0; i < r.Sections.Count - 1; i++)
            {
                var bottom = SectionLoop(r.Sections[i], ShortTolFt).ToList();
                var top = SectionLoop(r.Sections[i + 1], ShortTolFt).ToList();
                var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, U.P(0, 0, r.Sections[i].S[4])));
                forms.Add(_doc.FamilyCreate.NewBlend(solid, Arr(top), Arr(bottom), sp));
            }
            return forms;
        }

        /// <summary>
        /// Sweep: Revit needs the path in one plane. A path that bends in 3D is split into planar runs at its line/arc joints,
        /// one native sweep per run; the runs meet with matching tangents, so the result looks continuous.
        /// </summary>
        private List<GenericForm> NativeSweeps(ResolvedSolid r, bool solid)
        {
            var segs = SweepPathCurves(r.Path, r.Bend, ShortTolFt);
            var runs = PlanarRuns(segs);
            var forms = new List<GenericForm>();
            foreach (var (curves, normal) in runs)
            {
                XYZ start = curves[0].GetEndPoint(0);
                // Revit wants the sweep profile drawn flat around the origin (in XY); it moves it onto the path itself.
                var profile = _doc.Application.Create.NewCurveLoopsProfile(ArrArr(FlatSection(r.Radius, r.InnerRadius, r.ProfileSize, r.Points, ShortTolFt)));
                var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(normal, start));
                forms.Add(_doc.FamilyCreate.NewSweep(solid, Arr(curves), sp, profile, 0, ProfilePlaneLocation.Start));
            }
            if (runs.Count > 1) _rep.Passed.Add($"Sweep '{r.Id}' bends in 3D, so it was built as {runs.Count} joined native sweeps.");
            return forms;
        }

        /// <summary>Group consecutive path segments that share a plane. Straight runs get a plane through them.</summary>
        private static List<(List<Curve> curves, XYZ normal)> PlanarRuns(List<Curve> segs)
        {
            var runs = new List<(List<Curve>, XYZ)>();
            var cur = new List<Curve>();
            XYZ n = null;
            foreach (var c in segs)
            {
                var pts = cur.SelectMany(k => new[] { k.GetEndPoint(0), k.GetEndPoint(1) }).ToList();
                pts.AddRange(new[] { c.GetEndPoint(0), c.GetEndPoint(1), c.Evaluate(0.5, true) });
                XYZ cn = n ?? PlaneNormal(pts);
                bool fits = cur.Count == 0 || cn == null || pts.All(p => Math.Abs((p - pts[0]).DotProduct(cn)) < 1e-6);
                if (fits)
                {
                    cur.Add(c);
                    n = n ?? (c is Arc arc ? arc.Normal : null) ?? (cur.Count > 1 ? PlaneNormal(pts) : null);
                }
                else
                {
                    runs.Add((cur, n ?? AnyNormal(cur[0])));
                    cur = new List<Curve> { c };
                    n = c is Arc arc2 ? arc2.Normal : null;
                }
            }
            if (cur.Count > 0) runs.Add((cur, n ?? AnyNormal(cur[0])));
            return runs;
        }

        private static XYZ PlaneNormal(List<XYZ> pts)
        {
            for (int i = 1; i < pts.Count; i++)
                for (int j = i + 1; j < pts.Count; j++)
                {
                    var nn = (pts[i] - pts[0]).CrossProduct(pts[j] - pts[0]);
                    if (nn.GetLength() > 1e-6) return nn.Normalize();
                }
            return null;
        }

        /// <summary>A plane normal for a straight run: perpendicular to it, preferring a vertical plane.</summary>
        private static XYZ AnyNormal(Curve c)
        {
            XYZ d = (c.GetEndPoint(1) - c.GetEndPoint(0)).Normalize();
            XYZ up = Math.Abs(d.Z) < 0.95 ? XYZ.BasisZ : XYZ.BasisX;
            return d.CrossProduct(up).Normalize();
        }

        /// <summary>Swept blend: start and end sections on a straight or arc path.</summary>
        private GenericForm NativeSweptBlend(ResolvedSolid r, bool solid)
        {
            XYZ p0 = U.P(r.Path[0][0], r.Path[0][1], r.Path[0][2]);
            XYZ pLast = U.P(r.Path[r.Path.Count - 1][0], r.Path[r.Path.Count - 1][1], r.Path[r.Path.Count - 1][2]);
            Curve path; XYZ normal;
            if (r.Path.Count == 3)
            {
                XYZ mid = U.P(r.Path[1][0], r.Path[1][1], r.Path[1][2]);
                if (mid.DistanceTo(p0) >= ShortTolFt && mid.DistanceTo(pLast) >= ShortTolFt && p0.DistanceTo(pLast) >= ShortTolFt)
                {
                    var arc = Arc.Create(p0, pLast, mid);
                    path = arc; normal = arc.Normal;
                }
                else { path = Line.CreateBound(p0, pLast); normal = AnyNormal(path); }
            }
            else { path = Line.CreateBound(p0, pLast); normal = AnyNormal(path); }
            var profiles = new List<SweepProfile>();
            for (int k = 0; k < 2; k++)
            {
                // Flat around the origin, as for a sweep: Revit places each profile at its end of the path.
                var sec = r.Sections[k];
                var loops = sec.Poly != null ? FlatSection(0, 0, null, sec.Poly, ShortTolFt)
                    : sec.S[5] > 0 ? FlatSection(sec.S[5], 0, null, null, ShortTolFt)
                    : FlatSection(0, 0, new[] { sec.S[2], sec.S[3] }, null, ShortTolFt);
                profiles.Add(_doc.Application.Create.NewCurveLoopsProfile(ArrArr(loops)));
            }
            var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(normal, p0));
            return _doc.FamilyCreate.NewSweptBlend(solid, path, sp, profiles[0], profiles[1]);
        }

        /// <summary>Native Revit extrusion (editable in the Family Editor; faces can lock to planes). Inner loops become holes.</summary>
        private GenericForm NativeExtrusion(ResolvedSolid r, bool solid)
        {
            var e = ExtrusionLoops(r, ShortTolFt);
            if (e == null) return null;
            var profile = new CurveArrArray();
            foreach (var loop in e.Loops)
            {
                var arr = new CurveArray();
                foreach (var c in loop) arr.Append(c);
                profile.Append(arr);
            }
            var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(e.Normal, e.Origin));
            return _doc.FamilyCreate.NewExtrusion(solid, profile, sp, U.Mm(e.DepthMm));
        }

        private sealed class ExtrusionSpec
        {
            public List<List<Curve>> Loops = new List<List<Curve>>(); // first = outer, rest = holes
            public XYZ Normal, Origin;
            public double DepthMm;
        }

        /// <summary>Box, cylinder (ring), polygon (with hole) and extrude (with holes) as planar loops plus a depth.</summary>
        private static ExtrusionSpec ExtrusionLoops(ResolvedSolid r, double shortTolFt)
        {
            var e = new ExtrusionSpec();
            switch (r.Kind)
            {
                case SolidKinds.Box:
                    e.Normal = XYZ.BasisZ; e.Origin = U.P(0, 0, r.BoxMin[2]); e.DepthMm = r.BoxMax[2] - r.BoxMin[2];
                    e.Loops.Add(BoxOutline(r, shortTolFt));
                    return e;
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                {
                    int ax = SpecResolver.AxisIndex(r.Axis);
                    int[] o = SpecResolver.OtherAxes(ax);
                    double start = Math.Min(r.RangeStart, r.RangeEnd);
                    var c = new double[3]; c[ax] = start; c[o[0]] = r.Center[0]; c[o[1]] = r.Center[1];
                    XYZ center = U.P(c[0], c[1], c[2]);
                    e.Normal = U.Axis(ax); e.Origin = center; e.DepthMm = Math.Abs(r.RangeEnd - r.RangeStart);
                    var frame = Plane.CreateByOriginAndBasis(center, U.Axis(o[0]), U.Axis(o[1]));
                    if (r.Kind == SolidKinds.Cylinder) e.Loops.Add(Circle(frame, r.Radius));
                    else e.Loops.Add(Outline(r.Points, (u, v) => center + U.Axis(o[0]).Multiply(U.Mm(u)) + U.Axis(o[1]).Multiply(U.Mm(v)), shortTolFt));
                    if (r.InnerRadius > 0) e.Loops.Add(Circle(frame, r.InnerRadius));
                    return e;
                }
                case SolidKinds.Extrude:
                {
                    int n = SpecResolver.NormalAxis(r.Plane);
                    double start = Math.Min(r.RangeStart, r.RangeEnd);
                    e.Normal = U.Axis(n); e.Origin = U.Axis(n).Multiply(U.Mm(start)); e.DepthMm = Math.Abs(r.RangeEnd - r.RangeStart);
                    e.Loops.Add(PlaneOutline(r.Plane, r.Points, start, shortTolFt));
                    foreach (var hole in r.Holes ?? new List<List<double[]>>()) e.Loops.Add(PlaneOutline(r.Plane, hole, start, shortTolFt));
                    return e;
                }
                default: return null;
            }
        }

        // ---------------------------------------------------------------- outlines (lines + arcs)

        private static List<XYZ> CleanClosedPoints(IEnumerable<XYZ> pts, double tolFt)
        {
            var list = pts.ToList();
            for (bool changed = true; changed && list.Count > 3;)
            {
                changed = false;
                for (int i = 0; i < list.Count; i++)
                {
                    int j = (i + 1) % list.Count;
                    if (list[i].DistanceTo(list[j]) < tolFt)
                    {
                        list.RemoveAt(j == 0 ? list.Count - 1 : j);
                        changed = true;
                        break;
                    }
                }
            }
            return list;
        }

        private static List<double[]> CleanPathPoints(IList<double[]> path, double tolFt)
        {
            var cur = new List<double[]>();
            foreach (var p in path)
            {
                if (cur.Count == 0 || U.P(cur[cur.Count - 1][0], cur[cur.Count - 1][1], cur[cur.Count - 1][2]).DistanceTo(U.P(p[0], p[1], p[2])) >= tolFt)
                    cur.Add(p);
            }
            return cur.Count >= 2 ? cur : path.ToList();
        }

        private static List<Curve> SweepPathCurves(IList<double[]> rawPath, double bend, double shortTolFt)
        {
            var pathPts = CleanPathPoints(rawPath, shortTolFt);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var raw = FamilyForge.Core.Spec.Curves.Bend3D(pathPts, attempt == 0 ? bend : 0);
                var segs = new List<Curve>();
                bool tooShort = false;
                foreach (var sg in raw)
                {
                    XYZ a = U.P(sg.A[0], sg.A[1], sg.A[2]), b = U.P(sg.B[0], sg.B[1], sg.B[2]);
                    if (a.DistanceTo(b) < 1e-9) continue;
                    if (a.DistanceTo(b) < shortTolFt) { tooShort = true; break; }
                    if (sg.IsArc)
                    {
                        XYZ m = U.P(sg.M[0], sg.M[1], sg.M[2]);
                        if (a.DistanceTo(m) < shortTolFt * 0.45 || b.DistanceTo(m) < shortTolFt * 0.45) { tooShort = true; break; }
                        segs.Add(Arc.Create(a, b, m));
                    }
                    else segs.Add(Line.CreateBound(a, b));
                }
                if (!tooShort && segs.Count > 0) return segs;
            }
            throw new InvalidOperationException("sweep path has a segment shorter than Revit's ShortCurveTolerance");
        }

        /// <summary>Profile with optional corner radii → Revit lines and arcs, mapped from (u, v) to model space.</summary>
        private static List<Curve> Outline(List<double[]> uvr, Func<double, double, XYZ> map, double shortTolFt)
        {
            var cur = uvr.Select(p => (double[])p.Clone()).ToList();
            for (bool changed = true; changed && cur.Count > 3;)
            {
                changed = false;
                for (int i = 0; i < cur.Count; i++)
                {
                    int j = (i + 1) % cur.Count;
                    if (map(cur[i][0], cur[i][1]).DistanceTo(map(cur[j][0], cur[j][1])) < shortTolFt)
                    {
                        cur.RemoveAt(j == 0 ? cur.Count - 1 : j);
                        changed = true;
                        break;
                    }
                }
            }

            List<FamilyForge.Core.Spec.Seg> segs = null;
            for (int pass = 0; pass <= cur.Count; pass++)
            {
                segs = FamilyForge.Core.Spec.Curves.Fillet2D(cur);
                XYZ problemPt = null;
                foreach (var seg in segs)
                {
                    XYZ a = map(seg.A[0], seg.A[1]), b = map(seg.B[0], seg.B[1]);
                    double d = a.DistanceTo(b);
                    if (d < 1e-9) continue;
                    if (seg.IsArc)
                    {
                        XYZ m = map(seg.M[0], seg.M[1]);
                        if (d < shortTolFt || a.DistanceTo(m) < shortTolFt * 0.45 || b.DistanceTo(m) < shortTolFt * 0.45)
                        { problemPt = m; break; }
                    }
                    else if (d < shortTolFt)
                    {
                        problemPt = (a + b) * 0.5;
                        break;
                    }
                }
                if (problemPt == null) break;
                int dropIdx = Enumerable.Range(0, cur.Count)
                    .Where(i => cur[i].Length > 2 && cur[i][2] > 0)
                    .OrderBy(i => map(cur[i][0], cur[i][1]).DistanceTo(problemPt))
                    .Select(i => (int?)i)
                    .FirstOrDefault() ?? -1;
                if (dropIdx >= 0) { cur[dropIdx][2] = 0; continue; }
                break;
            }

            bool hasArc = segs != null && segs.Any(s => s.IsArc);
            if (!hasArc)
            {
                var pts = CleanClosedPoints(cur.Select(p => map(p[0], p[1])), shortTolFt);
                var lines = new List<Curve>();
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                    if (a.DistanceTo(b) >= shortTolFt) lines.Add(Line.CreateBound(a, b));
                }
                return lines;
            }

            var curves = new List<Curve>();
            foreach (var seg in segs)
            {
                XYZ a = map(seg.A[0], seg.A[1]), b = map(seg.B[0], seg.B[1]);
                if (a.DistanceTo(b) < shortTolFt) continue;
                curves.Add(seg.IsArc ? (Curve)Arc.Create(a, b, map(seg.M[0], seg.M[1])) : Line.CreateBound(a, b));
            }
            return curves;
        }

        private static List<Curve> BoxOutline(ResolvedSolid r, double shortTolFt)
        {
            double f = r.Fillet;
            if (f > 0 && U.Mm(f * Math.Sqrt(2)) < shortTolFt) f = 0;
            double z = r.BoxMin[2];
            var pts = new List<double[]>
            {
                new[] { r.BoxMin[0], r.BoxMin[1], f }, new[] { r.BoxMax[0], r.BoxMin[1], f },
                new[] { r.BoxMax[0], r.BoxMax[1], f }, new[] { r.BoxMin[0], r.BoxMax[1], f },
            };
            return Outline(pts, (x, y) => U.P(x, y, z), shortTolFt);
        }

        private static List<Curve> PlaneOutline(string plane, List<double[]> pts, double normalOffset, double shortTolFt)
        {
            int n = SpecResolver.NormalAxis(plane);
            int[] uv = SpecResolver.PlaneAxes(plane);
            return Outline(pts, (u, v) =>
            {
                var c = new double[3]; c[n] = normalOffset; c[uv[0]] = u; c[uv[1]] = v;
                return U.P(c[0], c[1], c[2]);
            }, shortTolFt);
        }

        private static List<Curve> Circle(Plane frame, double radiusMm) => new List<Curve>
        {
            Arc.Create(frame, U.Mm(radiusMm), 0, Math.PI),
            Arc.Create(frame, U.Mm(radiusMm), Math.PI, 2 * Math.PI),
        };

        private static CurveLoop ToLoop(IEnumerable<Curve> curves)
        {
            var loop = new CurveLoop();
            foreach (var c in curves) loop.Append(c);
            return loop;
        }

        /// <summary>A filled circle (two half arcs) or pie (arc and the two radii), exact.</summary>
        private static CurveLoop RegionLoop(FamilyForge.Core.Spec.ResolvedSymbol y, double shortTolFt = 0.00295, double xShiftMm = 0, double yShiftMm = 0) =>
            y.Sector ? CurveLoop.Create(SectorCurves(y, xShiftMm, yShiftMm)) : Loop(y.Points.Select(p => U.P(p[0] + xShiftMm, p[1] + yShiftMm, 0)).ToList(), shortTolFt);

        private static List<Curve> SectorCurves(FamilyForge.Core.Spec.ResolvedSymbol y, double xShiftMm = 0, double yShiftMm = 0)
        {
            var c = U.P(y.Center[0] + xShiftMm, y.Center[1] + yShiftMm, 0);
            double r = U.Mm(y.Radius), a0 = y.A0 * Math.PI / 180, a1 = y.A1 * Math.PI / 180;
            var list = new List<Curve>();
            if (y.A1 - y.A0 >= 359.999)
            {
                list.Add(Arc.Create(c, r, 0, Math.PI, XYZ.BasisX, XYZ.BasisY));
                list.Add(Arc.Create(c, r, Math.PI, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY));
                return list;
            }
            var arc = Arc.Create(c, r, a0, a1, XYZ.BasisX, XYZ.BasisY);
            list.Add(arc);
            list.Add(Line.CreateBound(arc.GetEndPoint(1), c));
            list.Add(Line.CreateBound(c, arc.GetEndPoint(0)));
            return list;
        }

        internal static List<Curve> ExpectedSymbolCurves(ResolvedSymbol symbol, bool twoD, double xShiftMm, double yShiftMm, double shortTolerance)
        {
            if (symbol.Kind == "mask" || (twoD && symbol.Kind == "filled"))
                return RegionLoop(symbol, twoD ? 0.00295 : shortTolerance, xShiftMm, yShiftMm).ToList();
            if (symbol.Sector) return SectorCurves(symbol, xShiftMm, yShiftMm);
            if (symbol.Kind == "arc")
            {
                var centre = U.P(symbol.Center[0] + xShiftMm, symbol.Center[1] + yShiftMm, 0);
                double radius = U.Mm(symbol.Radius);
                if (symbol.A1 - symbol.A0 >= 359.999)
                    return new List<Curve> { Arc.Create(centre, radius, 0, Math.PI, XYZ.BasisX, XYZ.BasisY), Arc.Create(centre, radius, Math.PI, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY) };
                return new List<Curve> { Arc.Create(centre, radius, symbol.A0 * Math.PI / 180, symbol.A1 * Math.PI / 180, XYZ.BasisX, XYZ.BasisY) };
            }
            var curves = new List<Curve>();
            int count = symbol.Points.Count;
            for (int i = 1; i < count + (symbol.Closed ? 1 : 0); i++)
            {
                var a = symbol.Points[i - 1]; var b = symbol.Points[i % count];
                var start = U.P(a[0] + xShiftMm, a[1] + yShiftMm, 0); var end = U.P(b[0] + xShiftMm, b[1] + yShiftMm, 0);
                if (twoD || start.DistanceTo(end) >= shortTolerance) curves.Add(Line.CreateBound(start, end));
            }
            return curves;
        }

        private static CurveLoop Loop(IEnumerable<XYZ> pts, double shortTolFt = 0.00295)
        {
            var list = CleanClosedPoints(pts, shortTolFt);
            var loop = new CurveLoop();
            for (int i = 0; i < list.Count; i++)
            {
                var a = list[i]; var b = list[(i + 1) % list.Count];
                if (a.DistanceTo(b) >= shortTolFt) loop.Append(Line.CreateBound(a, b));
            }
            return loop;
        }

        /// <summary>GeometryCreationUtilities wants the outer loop anticlockwise about the direction and holes clockwise.</summary>
        private static List<CurveLoop> Oriented(List<List<Curve>> loops, XYZ normal)
        {
            var result = new List<CurveLoop>();
            for (int i = 0; i < loops.Count; i++)
            {
                var loop = ToLoop(loops[i]);
                bool ccw = loop.IsCounterclockwise(normal);
                if ((i == 0 && !ccw) || (i > 0 && ccw)) loop.Flip();
                result.Add(loop);
            }
            return result;
        }

        /// <summary>Each Revit form method as solid geometry (FreeFormElement in families; voids are subtracted).</summary>
        private static Solid GeometrySolid(ResolvedSolid r, double shortTolFt)
        {
            switch (r.Kind)
            {
                case SolidKinds.Box:
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                case SolidKinds.Extrude:
                {
                    var e = ExtrusionLoops(r, shortTolFt);
                    return GeometryCreationUtilities.CreateExtrusionGeometry(Oriented(e.Loops, e.Normal), e.Normal, U.Mm(e.DepthMm));
                }
                case SolidKinds.Revolve:
                    return Revolve(r, shortTolFt);
                case SolidKinds.Loft:
                {
                    var loops = r.Sections.Select(sec => SectionLoop(sec, shortTolFt)).ToList();
                    try { return GeometryCreationUtilities.CreateLoftGeometry(loops, new SolidOptions(ElementId.InvalidElementId, ElementId.InvalidElementId)); }
                    catch (Exception) when (loops.Count == 2)
                    {
                        // Different outlines (e.g. a polygon to a circle): a blend pairs the vertices itself.
                        return GeometryCreationUtilities.CreateBlendGeometry(loops[0], loops[1], null);
                    }
                }
                case SolidKinds.Sweep:
                    return Sweep(r, shortTolFt);
                case SolidKinds.SweptBlend:
                    return SweptBlend(r, shortTolFt);
                default: throw new InvalidOperationException($"Unsupported kind '{r.Kind}'");
            }
        }

        /// <summary>Profile [r, h] around the axis through center, from AngleStart to AngleEnd (degrees).</summary>
        private static Solid Revolve(ResolvedSolid r, double shortTolFt)
        {
            int ax = SpecResolver.AxisIndex(r.Axis ?? "z");
            int[] o = SpecResolver.OtherAxes(ax);
            var c = new double[3]; c[o[0]] = r.Center[0]; c[o[1]] = r.Center[1];
            XYZ origin = U.P(c[0], c[1], c[2]), a = U.Axis(ax), e = U.Axis(o[0]);
            var frame = new Frame(origin, e, a.CrossProduct(e), a);
            var loops = r.TubeRadius > 0
                ? Oriented(RevolveTubeLoops(r, origin, a, e), e.CrossProduct(a))
                : new List<CurveLoop> { Loop(r.Points.Select(p => origin + a.Multiply(U.Mm(p[1])) + e.Multiply(U.Mm(p[0]))), shortTolFt) };
            return GeometryCreationUtilities.CreateRevolvedGeometry(frame, loops, r.AngleStart * Math.PI / 180, r.AngleEnd * Math.PI / 180);
        }

        private static List<List<Curve>> RevolveTubeLoops(ResolvedSolid r, XYZ origin, XYZ axis, XYZ radial)
        {
            XYZ centre = origin + radial.Multiply(U.Mm(r.TubeBend)) + axis.Multiply(U.Mm(r.TubeH));
            List<Curve> Circle(double radius)
            {
                XYZ x = radial.Multiply(U.Mm(radius)), y = axis.Multiply(U.Mm(radius));
                return new List<Curve> { Arc.Create(centre + x, centre - x, centre + y), Arc.Create(centre - x, centre + x, centre - y) };
            }
            var loops = new List<List<Curve>> { Circle(r.TubeRadius) };
            if (r.TubeInner > 0) loops.Add(Circle(r.TubeInner));
            return loops;
        }

        /// <summary>Transient solids for an independently resolved test size, with the same segmentation as native forms.</summary>
        internal static List<Solid> ExpectedGeometry(ResolvedSolid r, double shortTolFt)
        {
            var solids = new List<Solid>();
            if (r.Kind == SolidKinds.Loft)
            {
                for (int i = 0; i < r.Sections.Count - 1; i++)
                {
                    var bottom = SectionLoop(r.Sections[i], shortTolFt);
                    var top = SectionLoop(r.Sections[i + 1], shortTolFt);
                    try { solids.Add(GeometryCreationUtilities.CreateBlendGeometry(bottom, top, null)); }
                    catch { solids.Add(GeometryCreationUtilities.CreateLoftGeometry(new List<CurveLoop> { bottom, top }, new SolidOptions(ElementId.InvalidElementId, ElementId.InvalidElementId))); }
                }
            }
            else if (r.Kind == SolidKinds.Sweep)
            {
                foreach (var run in PlanarRuns(SweepPathCurves(r.Path, r.Bend, shortTolFt)))
                    solids.Add(SweepAlong(r, ToLoop(run.curves), shortTolFt));
            }
            else solids.Add(GeometrySolid(r, shortTolFt));
            if (r.RotAxis >= 0 && Math.Abs(r.RotDeg) > 1e-9)
            {
                var axis = TurnAxis(r);
                var rotation = Transform.CreateRotationAtPoint(axis.Direction, r.RotDeg * Math.PI / 180, axis.GetEndPoint(0));
                return solids.Select(s => SolidUtils.CreateTransformed(s, rotation)).ToList();
            }
            return solids;
        }

        /// <summary>
        /// Loft section at its height. Rectangles start at the (-x, -y) corner and run anticlockwise; circles are four quarter
        /// arcs starting at the same angle (-135°), so a round-to-square loft maps edge to edge without twisting.
        /// </summary>
        private static CurveLoop SectionLoop(ResolvedSection sec, double shortTolFt)
        {
            var s = sec.S;
            if (sec.Poly != null) return ToLoop(Outline(sec.Poly, (x, y) => U.P(x, y, s[4]), shortTolFt));
            if (s[5] > 0)
            {
                var frame = Plane.CreateByOriginAndBasis(U.P(s[0], s[1], s[4]), XYZ.BasisX, XYZ.BasisY);
                var loop = new CurveLoop();
                for (int q = 0; q < 4; q++)
                {
                    double a0 = -0.75 * Math.PI + q * Math.PI / 2;
                    loop.Append(Arc.Create(frame, U.Mm(s[5]), a0, a0 + Math.PI / 2));
                }
                return loop;
            }
            return Loop(new[]
            {
                U.P(s[0] - s[2] / 2, s[1] - s[3] / 2, s[4]), U.P(s[0] + s[2] / 2, s[1] - s[3] / 2, s[4]),
                U.P(s[0] + s[2] / 2, s[1] + s[3] / 2, s[4]), U.P(s[0] - s[2] / 2, s[1] + s[3] / 2, s[4]),
            }, shortTolFt);
        }

        /// <summary>Local frame for a profile perpendicular to a path: u and v span the profile plane.</summary>
        private static (XYZ u, XYZ v) ProfileFrame(XYZ tangent, XYZ preferredV = null)
        {
            XYZ t = tangent.Normalize();
            if (preferredV != null && Math.Abs(preferredV.Normalize().DotProduct(t)) < 0.99)
            {
                XYZ v0 = (preferredV - t.Multiply(preferredV.DotProduct(t))).Normalize();
                return (v0.CrossProduct(t).Normalize(), v0);
            }
            XYZ up = Math.Abs(t.Z) < 0.95 ? XYZ.BasisZ : XYZ.BasisX;
            XYZ u = up.CrossProduct(t).Normalize();
            return (u, t.CrossProduct(u).Normalize());
        }

        /// <summary>A sweep / swept-blend profile in the XY plane around the origin (u → X, v → Y).</summary>
        private static List<List<Curve>> FlatSection(double radius, double inner, double[] size, List<double[]> poly, double shortTolFt) =>
            SectionAt(XYZ.Zero, XYZ.BasisX, XYZ.BasisY, radius, inner, size, poly, shortTolFt);

        /// <summary>Circle (optionally hollow), rectangle or custom polygon section at a point, in the plane (u, v).</summary>
        private static List<List<Curve>> SectionAt(XYZ at, XYZ u, XYZ v, double radius, double inner, double[] size, List<double[]> poly, double shortTolFt)
        {
            var loops = new List<List<Curve>>();
            if (poly != null) loops.Add(Outline(poly, (pu, pv) => at + u.Multiply(U.Mm(pu)) + v.Multiply(U.Mm(pv)), shortTolFt));
            else if (size != null)
            {
                XYZ hu = u.Multiply(U.Mm(size[0] / 2)), hv = v.Multiply(U.Mm(size[1] / 2));
                loops.Add(new List<Curve>
                {
                    Line.CreateBound(at - hu - hv, at + hu - hv), Line.CreateBound(at + hu - hv, at + hu + hv),
                    Line.CreateBound(at + hu + hv, at - hu + hv), Line.CreateBound(at - hu + hv, at - hu - hv),
                });
            }
            else
            {
                var frame = Plane.CreateByOriginAndBasis(at, u, v);
                loops.Add(Circle(frame, radius));
                if (inner > 0) loops.Add(Circle(frame, inner));
            }
            return loops;
        }

        /// <summary>A circle, rectangle or custom section swept along the path; corners become arcs of the bend radius.</summary>
        private static Solid Sweep(ResolvedSolid r, double shortTolFt)
        {
            var path = ToLoop(SweepPathCurves(r.Path, r.Bend, shortTolFt));
            return SweepAlong(r, path, shortTolFt);
        }

        private static Solid SweepAlong(ResolvedSolid r, CurveLoop path, double shortTolFt)
        {
            Curve first = path.First();
            XYZ start = first.GetEndPoint(0);
            XYZ t = (first.GetEndPoint(1) - start).Normalize();
            var (u, v) = ProfileFrame(t);
            var section = SectionAt(start, u, v, r.Radius, r.InnerRadius, r.ProfileSize, r.Points, shortTolFt);
            return GeometryCreationUtilities.CreateSweptGeometry(path, 0, first.GetEndParameter(0), Oriented(section, t));
        }

        /// <summary>Revit's swept blend: one section at each end of a straight or arc path.</summary>
        private static Solid SweptBlend(ResolvedSolid r, double shortTolFt)
        {
            XYZ p0 = U.P(r.Path[0][0], r.Path[0][1], r.Path[0][2]);
            XYZ pLast = U.P(r.Path[r.Path.Count - 1][0], r.Path[r.Path.Count - 1][1], r.Path[r.Path.Count - 1][2]);
            Curve path;
            XYZ planeNormal = null;
            if (r.Path.Count == 3)
            {
                XYZ mid = U.P(r.Path[1][0], r.Path[1][1], r.Path[1][2]);
                if (mid.DistanceTo(p0) >= shortTolFt && mid.DistanceTo(pLast) >= shortTolFt && p0.DistanceTo(pLast) >= shortTolFt)
                {
                    path = Arc.Create(p0, pLast, mid);
                    planeNormal = (mid - p0).CrossProduct(pLast - p0); // keeps both sections in step around the arc
                }
                else path = Line.CreateBound(p0, pLast);
            }
            else path = Line.CreateBound(p0, pLast);
            double t0 = path.GetEndParameter(0), t1 = path.GetEndParameter(1);
            var loops = new List<CurveLoop>();
            for (int k = 0; k < 2; k++)
            {
                var d = path.ComputeDerivatives(k == 0 ? t0 : t1, false);
                XYZ tan = d.BasisX.Normalize();
                var (u, v) = ProfileFrame(tan, planeNormal);
                var sec = r.Sections[k];
                var loopCurves = sec.Poly != null
                    ? SectionAt(d.Origin, u, v, 0, 0, null, sec.Poly, shortTolFt)
                    : sec.S[5] > 0 ? SectionAt(d.Origin, u, v, sec.S[5], 0, null, null, shortTolFt) : SectionAt(d.Origin, u, v, 0, 0, new[] { sec.S[2], sec.S[3] }, null, shortTolFt);
                loops.Add(Oriented(loopCurves, tan)[0]);
            }
            return GeometryCreationUtilities.CreateSweptBlendGeometry(path, new List<double> { t0, t1 }, loops, null);
        }

        // ------------------------------------------------------------------ constraints

        /// <summary>Align and lock each face whose bound names a reference plane.</summary>
        private void LockFaces()
        {
            var opt = new Options { ComputeReferences = true, IncludeNonVisibleObjects = false, DetailLevel = ViewDetailLevel.Fine };
            foreach (var (s, form) in _forms)
            {
                if (!(form is Extrusion) || s.Rotate != null) continue;
                var faces = PlanarFaces(form, opt);
                var targets = new List<(int axis, JToken bound)>();
                switch (s.Kind)
                {
                    case SolidKinds.Box:
                        for (int i = 0; i < 2; i++) { targets.Add((0, s.X[i])); targets.Add((1, s.Y[i])); targets.Add((2, s.Z[i])); }
                        break;
                    case SolidKinds.Cylinder:
                    case SolidKinds.Polygon:
                        foreach (var b in s.Range) targets.Add((SpecResolver.AxisIndex(string.IsNullOrEmpty(s.Axis) ? "z" : s.Axis), b));
                        break;
                    case SolidKinds.Extrude:
                        foreach (var b in s.Range) targets.Add((SpecResolver.NormalAxis(string.IsNullOrEmpty(s.Plane) ? "xy" : s.Plane), b));
                        break;
                }
                foreach (var (axis, bound) in targets)
                {
                    if (s.Kind == SolidKinds.Box && axis != 2 && _constrainedProfileSolids.Contains(s.Id)) continue;
                    if (bound == null || bound.Type != JTokenType.String) continue;
                    string name = bound.Value<string>().Trim();
                    if (!_res.IsPlane(name)) continue;
                    double at = U.Mm(ShiftedOffset(name, axis));
                    var face = faces.FirstOrDefault(f => Math.Abs(Math.Abs(f.FaceNormal[axis]) - 1) < 1e-6 && Math.Abs(f.Origin[axis] - at) < U.Mm(0.5));
                    if (face?.Reference == null) { _rep.Warnings.Add($"No face of '{s.Id}' lies on plane '{name}' to lock."); continue; }
                    try
                    {
                        var align = _doc.FamilyCreate.NewAlignment(axis == 2 ? _front : _plan, PlaneRef(name), face.Reference);
                        align.IsLocked = true;
                        _rep.LockedFaces++;
                    }
                    catch (Exception e) { _rep.Warnings.Add($"Could not lock '{s.Id}' to '{name}': {e.Message}"); }
                }
            }
        }

        private List<FlexLock> _flexLocks = new List<FlexLock>();

        /// <summary>Lock the flat faces of extrusion outlines, revolves, blends and sweeps to the planes Flex.Prepare gave them, so they follow the parameters.</summary>
        private void LockCurvedFaces()
        {
            if (_flexLocks.Count == 0) return;
            var opt = new Options { ComputeReferences = true, IncludeNonVisibleObjects = false, DetailLevel = ViewDetailLevel.Fine };
            int locked = 0;
            var parts = new HashSet<string>();
            foreach (var l in _flexLocks)
            {
                if (_constrainedProfileSolids.Contains(l.SolidId)) continue;
                double at = U.Mm(ShiftedOffset(l.Plane, l.Axis));
                bool done = false;
                foreach (var (s, form) in _forms.Where(f => f.spec.Id == l.SolidId && (!(f.form is Extrusion) || f.spec.Kind == SolidKinds.Extrude)))
                {
                    foreach (var face in PlanarFaces(form, opt).Where(f => Math.Abs(Math.Abs(f.FaceNormal[l.Axis]) - 1) < 1e-6 && Math.Abs(f.Origin[l.Axis] - at) < U.Mm(0.5)))
                    {
                        if (face.Reference == null) continue;
                        try
                        {
                            var align = _doc.FamilyCreate.NewAlignment(l.Axis == 2 ? _front : _plan, PlaneRef(l.Plane), face.Reference);
                            align.IsLocked = true;
                            locked++; done = true; parts.Add(l.SolidId);
                        }
                        catch (Exception e) { _rep.Warnings.Add($"Could not lock '{l.SolidId}' to '{l.Plane}': {e.Message}"); }
                    }
                }
                if (!done) _rep.Warnings.Add($"'{l.SolidId}' has no flat face on '{l.Plane}', so that part of it stays fixed.");
            }
            _rep.LockedFaces += locked;
            if (locked > 0) _rep.Passed.Add($"Outlines and curved parts follow the parameters: {locked} face(s) of {string.Join(", ", parts)} locked to driven planes.");
        }

        private static List<PlanarFace> PlanarFaces(Element e, Options opt)
        {
            var list = new List<PlanarFace>();
            var geo = e.get_Geometry(opt);
            if (geo == null) return list;
            foreach (var obj in geo)
            {
                if (obj is Solid so) foreach (Face f in so.Faces) if (f is PlanarFace pf) list.Add(pf);
                if (obj is GeometryInstance gi)
                    foreach (var o2 in gi.GetInstanceGeometry())
                        if (o2 is Solid s2) foreach (Face f in s2.Faces) if (f is PlanarFace pf2) list.Add(pf2);
            }
            return list;
        }

        /// <summary>
        /// Native void extrusions only cut once joined with "Cut Geometry". Each cut is verified by the solid's volume;
        /// if it didn't shrink, the void and solid are combined (GeomCombination) as a fallback, and anything still uncut is reported.
        /// </summary>
        private static string BaseId(string id) => System.Text.RegularExpressions.Regex.Replace(id ?? "", @"#\d+", "");

        private void CutVoids()
        {
            var voids = _forms.Where(f => f.spec.IsVoid).ToList();
            var solids = _forms.Where(f => !f.spec.IsVoid).ToList();
            if ((_spec.EditExisting || _opt.TargetDocument != null) && voids.Count > 0)
            {
                var knownIds = new HashSet<long>(_forms.Select(f => U.IdValue(f.form.Id)));
                foreach (var ef in new FilteredElementCollector(_doc).OfClass(typeof(GenericForm)).Cast<GenericForm>().Where(f => f.IsSolid))
                    if (!knownIds.Contains(U.IdValue(ef.Id)))
                        solids.Add((new SolidSpec { Id = $"existing#{U.IdValue(ef.Id)}" }, ef));
            }
            if (!_opt.CutVoids)
            {
                // Left for the user: Revit's own Cut Geometry, one void at a time, so a bad cut never rolls back or unjoins the build.
                foreach (var g in voids.GroupBy(v => BaseId(v.spec.Id)))
                {
                    var targets = new List<string>();
                    foreach (var (vs, vf) in g)
                    {
                        var vb = vf.get_BoundingBox(null);
                        foreach (var (ss, sf) in solids)
                        {
                            var sb = sf.get_BoundingBox(null);
                            if (vb != null && sb != null && Overlap(vb, sb)) targets.Add(BaseId(ss.Id));
                        }
                    }
                    string to = targets.Count == 0 ? "nothing (it overlaps no solid)" : string.Join(", ", targets.Distinct());
                    int n = g.Count();
                    _rep.ToCut.Add($"Void '{g.Key}'{(n > 1 ? $" ×{n}" : "")} → {to}");
                }
                return;
            }
            int verified = 0;
            var hostWalls = new FilteredElementCollector(_doc).OfClass(typeof(Wall)).Cast<Wall>().ToList();
            foreach (var (vs, vf) in voids)
            {
                var vb = vf.get_BoundingBox(null);
                bool cutSomething = false;
                foreach (var wall in hostWalls)
                {
                    var wb = wall.get_BoundingBox(null);
                    if (vb == null || wb == null || !Overlap(vb, wb)) continue;
                    try
                    {
                        if (SolidSolidCutUtils.CanElementCutElement(vf, wall, out _))
                        {
                            SolidSolidCutUtils.AddCutBetweenSolids(_doc, wall, vf);
                            _doc.Regenerate();
                            cutSomething = true; verified++;
                        }
                        else if (InstanceVoidCutUtils.CanBeCutWithVoid(wall) && InstanceVoidCutUtils.IsVoidInstanceCuttingElement(vf))
                        {
                            InstanceVoidCutUtils.AddInstanceVoidCut(_doc, wall, vf);
                            _doc.Regenerate();
                            cutSomething = true; verified++;
                        }
                    }
                    catch { /* wall cut optional */ }
                }
                foreach (var (ss, sf) in solids)
                {
                    var sb = sf.get_BoundingBox(null);
                    if (vb == null || sb == null || !Overlap(vb, sb)) continue;
                    double before = Volume(sf);
                    try
                    {
                        if (SolidSolidCutUtils.CanElementCutElement(vf, sf, out _))
                            SolidSolidCutUtils.AddCutBetweenSolids(_doc, sf, vf);
                        _doc.Regenerate();
                    }
                    catch (Exception e) { _rep.Warnings.Add($"Void '{vs.Id}' could not cut '{ss.Id}': {e.Message}"); }
                    if (Volume(sf) < before - 1e-9) { cutSomething = true; verified++; continue; }
                    try
                    {
                        var arr = new CombinableElementArray();
                        arr.Append(sf); arr.Append(vf);
                        _doc.CombineElements(arr);
                        _doc.Regenerate();
                        if (Volume(sf) < before - 1e-9 || VolumeOfCombination(sf) < before - 1e-9) { cutSomething = true; verified++; }
                    }
                    catch { /* reported below */ }
                }
                if (!cutSomething) _rep.Warnings.Add($"Void '{vs.Id}' doesn't cut any solid. Check that it overlaps the part it should cut.");
            }
            if (verified > 0) _rep.Passed.Add($"Voids verified: {verified} cut(s) reduced the solid's volume.");
        }

        private static double Volume(Element e)
        {
            double v = 0;
            var geo = e.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
            if (geo == null) return 0;
            foreach (var obj in geo)
            {
                if (obj is Solid so) v += so.Volume;
                else if (obj is GeometryInstance gi)
                    foreach (var o2 in gi.GetInstanceGeometry()) if (o2 is Solid s2) v += s2.Volume;
            }
            return v;
        }

        private double VolumeOfCombination(Element e)
        {
            var combo = new FilteredElementCollector(_doc).OfClass(typeof(GeomCombination)).Cast<GeomCombination>()
                .FirstOrDefault(c => c.AllMembers.Cast<Element>().Any(m => m.Id == e.Id));
            return combo == null ? double.MaxValue : Volume(combo);
        }

        private static bool Overlap(BoundingBoxXYZ a, BoundingBoxXYZ b) =>
            a.Min.X <= b.Max.X && b.Min.X <= a.Max.X && a.Min.Y <= b.Max.Y && b.Min.Y <= a.Max.Y && a.Min.Z <= b.Max.Z && b.Min.Z <= a.Max.Z;

        /// <summary>Hide 3D in plan and draw the footprint as symbolic lines (locked to planes when they match).</summary>
        private void SimplifyPlan()
        {
            // The 3D is hidden in plan by ApplyVisibility.
            var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
            double x0 = _extMin[0], x1 = _extMax[0], y0 = _extMin[1], y1 = _extMax[1];
            var edges = new[]
            {
                (Line.CreateBound(U.P(x0, y0, 0), U.P(x1, y0, 0)), 1, y0),
                (Line.CreateBound(U.P(x1, y0, 0), U.P(x1, y1, 0)), 0, x1),
                (Line.CreateBound(U.P(x1, y1, 0), U.P(x0, y1, 0)), 1, y1),
                (Line.CreateBound(U.P(x0, y1, 0), U.P(x0, y0, 0)), 0, x0),
            };
            foreach (var (line, axis, at) in edges)
            {
                var curve = _doc.FamilyCreate.NewSymbolicCurve(line, sp);
                if (_spec.Mode != SpecModes.Parametric) continue;
                var plane = _spec.Planes.FirstOrDefault(p => p.Axis == "xyz"[axis].ToString() && Math.Abs(ShiftedOffset(p.Name, axis) - at) < 0.5);
                if (plane == null) continue;
                try { _doc.FamilyCreate.NewAlignment(_plan, PlaneRef(plane.Name), curve.GeometryCurve.Reference).IsLocked = true; }
                catch { /* outline stays fixed; not fatal */ }
            }
            AddPlanMask(x0, x1, y0, y1);
            _rep.Passed.Add("Simplified plan: 3D hidden in plan, footprint drawn as symbolic lines.");
        }

        // ------------------------------------------------------------------ 2D families

        /// <summary>
        /// Detail items and annotation symbols: detail lines and arcs, filled and masking regions and text in the
        /// template's view. Lines lying on a reference plane are locked to it, so detail items flex.
        /// </summary>
        private void Draw2D()
        {
            var view = _plan;
            int lines = 0, regions = 0, texts = 0, locked = 0;
            // The annotation and detail templates come with a note about the insertion point: remove it, only the symbol stays.
            var templateText = new FilteredElementCollector(_doc).OfClass(typeof(TextNote)).ToElementIds();
            if (templateText.Count > 0) _doc.Delete(templateText);
            var fill = new FilteredElementCollector(_doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>()
                .OrderByDescending(t => t.Name.IndexOf("Solid", StringComparison.OrdinalIgnoreCase) >= 0).FirstOrDefault();
            var textType = new FilteredElementCollector(_doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().FirstOrDefault();
            int symbolIndex = 0;
            foreach (var y in FamilyForge.Core.Spec.Visibility.ResolveAll(_spec, _res))
            {
                var flexElements = new List<ElementId>();
                _flexSymbolElements[symbolIndex++] = flexElements;
                string label = y.Id != null ? $"'{y.Id}'" : "a drawing item";
                try
                {
                    if (y.Kind == "text")
                    {
                        if (textType == null) { _rep.Warnings.Add($"Text {label}: the template has no text type."); continue; }
                        var note = TextNote.Create(_doc, view.Id, U.P(y.Center[0], y.Center[1], 0), y.Text, textType.Id);
                        flexElements.Add(note.Id);
                        if (y.Visible != null) LinkVisible(note, y.Visible, $"Text {label}");
                        texts++;
                        continue;
                    }
                    if (y.Kind == "filled" || y.Kind == "mask")
                    {
                        var loop = new List<CurveLoop> { RegionLoop(y) };
#if REVIT_LEGACY_ID
                        // Revit 2018-2023 have no CreateMaskingRegion: use a normal filled region instead.
                        if (y.Kind == "mask") _rep.Warnings.Add($"Region {label}: masking regions need Revit 2024 or later, so a filled region was used.");
                        FilledRegion region = FilledRegion.Create(_doc, (fill ?? throw new InvalidOperationException("the template has no filled region type")).Id, view.Id, loop);
#else
                        FilledRegion region = y.Kind == "mask"
                            ? FilledRegion.CreateMaskingRegion(_doc, view.Id, loop)
                            : FilledRegion.Create(_doc, (fill ?? throw new InvalidOperationException("the template has no filled region type")).Id, view.Id, loop);
#endif
                        if (y.Visible != null) LinkVisible(region, y.Visible, $"Region {label}");
                        flexElements.Add(region.Id);
                        regions++;
                        continue;
                    }
                    var curves = new List<Curve>();
                    if (y.Kind == "arc")
                    {
                        var c = U.P(y.Center[0], y.Center[1], 0);
                        double r = U.Mm(y.Radius);
                        if (y.A1 - y.A0 >= 359.999) { curves.Add(Arc.Create(c, r, 0, Math.PI, XYZ.BasisX, XYZ.BasisY)); curves.Add(Arc.Create(c, r, Math.PI, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY)); }
                        else curves.Add(Arc.Create(c, r, y.A0 * Math.PI / 180, y.A1 * Math.PI / 180, XYZ.BasisX, XYZ.BasisY));
                    }
                    else
                    {
                        int n = y.Points.Count;
                        for (int k = 1; k < n + (y.Closed ? 1 : 0); k++)
                            curves.Add(Line.CreateBound(U.P(y.Points[k - 1][0], y.Points[k - 1][1], 0), U.P(y.Points[k % n][0], y.Points[k % n][1], 0)));
                    }
                    foreach (var curve in curves)
                    {
                        var dc = _doc.FamilyCreate.NewDetailCurve(view, curve);
                        flexElements.Add(dc.Id);
                        if (y.Visible != null) LinkVisible(dc, y.Visible, $"Line {label}");
                        lines++;
                        if (_spec.Mode == SpecModes.Parametric && curve is Line ln && LockToPlane(view, dc, ln)) locked++;
                    }
                }
                catch (Exception e) { _rep.Warnings.Add($"Drawing item {label} was not drawn: {e.Message}"); }
            }
            _rep.LockedFaces += locked;
            _rep.Passed.Add($"2D drawing: {lines} line(s), {regions} region(s), {texts} text(s)" + (locked > 0 ? $"; {locked} line(s) locked to reference planes." : "."));
        }

        /// <summary>Locks a straight line to the x or y reference plane it lies on (if one does).</summary>
        private bool LockToPlane(View view, CurveElement dc, Line ln)
        {
            var a = ln.GetEndPoint(0); var b = ln.GetEndPoint(1);
            int axis = Math.Abs(a.X - b.X) < 1e-6 ? 0 : Math.Abs(a.Y - b.Y) < 1e-6 ? 1 : -1;
            if (axis < 0) return false;
            double at = U.ToMm(axis == 0 ? a.X : a.Y);
            var plane = _spec.Planes.FirstOrDefault(p => p.Axis == "xyz"[axis].ToString() && Math.Abs(ShiftedOffset(p.Name, axis) - at) < 0.5);
            string name = plane?.Name ?? (Math.Abs(at - _templateOriginMm[axis]) < 0.5 ? (axis == 0 ? BuiltInPlanes.CenterLR : BuiltInPlanes.CenterFB) : null);
            if (name == null) return false;
            try { _doc.FamilyCreate.NewAlignment(view, PlaneRef(name), dc.GeometryCurve.Reference).IsLocked = true; return true; }
            catch { return false; }
        }

        // ------------------------------------------------------------------ lookup tables

        /// <summary>
        /// Each lookup table goes into the family as a size table (CSV), and its column parameters get size_lookup
        /// formulas keyed by the text parameter, so picking a Model sets the sizes.
        /// </summary>
        private void ImportLookups()
        {
            if (_spec.Lookups == null || _spec.Lookups.Count == 0) return;
            var famId = _doc.OwnerFamily.Id;
            FamilySizeTableManager.CreateFamilySizeTableManager(_doc, famId);
            var mgr = FamilySizeTableManager.GetFamilySizeTableManager(_doc, famId);
            if (mgr == null) { _rep.Warnings.Add("Lookup tables: Revit has no size table manager for this family."); return; }
            string dir = Path.Combine(Path.GetTempPath(), "FamilyForge", "lookups", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            foreach (var l in _spec.Lookups)
            {
                string label = $"Lookup table '{l.Name}'";
                try
                {
                    string csv = Path.Combine(dir, l.Name + ".csv");
                    File.WriteAllText(csv, Lookups.ToCsv(_spec, l), new System.Text.UTF8Encoding(false));
                    var err = new FamilySizeTableErrorInfo();
                    if (!mgr.ImportSizeTable(_doc, csv, err))
                    { _rep.Warnings.Add($"{label} was not imported: {err.FamilySizeTableErrorType} (row {err.InvalidRowIndex}, column {err.InvalidColumnIndex})."); continue; }
                    int set = 0;
                    for (int i = 0; i < l.Columns.Count; i++)
                    {
                        string formula = Lookups.Formula(_spec, l, i);
                        try { _fm.SetFormula(_params[l.Columns[i]], formula); set++; }
                        catch (Exception e) { _rep.Warnings.Add($"{label}: formula for '{l.Columns[i]}' was not accepted ({e.Message})."); }
                    }
                    _rep.Passed.Add($"{label}: {l.Rows.Count} rows, {set} parameter(s) set by '{l.Key}' (size_lookup).");
                }
                catch (Exception e) { _rep.Warnings.Add($"{label} was not imported: {e.Message}"); }
            }
        }

        // ------------------------------------------------------------------ MEP connectors

        /// <summary>
        /// MEP connectors on the face at each connector point (the part's own face when one is there, otherwise a short
        /// collar is added), with the size linked to its parameters.
        /// </summary>
        private void CreateConnectors()
        {
            var list = Connectors.ResolveAll(_spec, _res);
            if (list.Count == 0) return;
            var opt = new Options { ComputeReferences = true, IncludeNonVisibleObjects = false, DetailLevel = ViewDetailLevel.Fine };
            var made = new List<string>();
            foreach (var c in list)
            {
                string label = $"Connector '{c.Id ?? c.Domain}'";
                try
                {
                    var at = AtTemplatePoint(c.At);
                    var dir = new XYZ(c.Dir[0], c.Dir[1], c.Dir[2]);
                    var candidateElems = _forms.Where(f => !f.spec.IsVoid).Select(f => (Element)f.form).ToList();
                    if (_spec.EditExisting || _opt.TargetDocument != null)
                    {
                        var knownIds = new HashSet<long>(candidateElems.Select(e => U.IdValue(e.Id)));
                        foreach (var ef in new FilteredElementCollector(_doc).OfClass(typeof(GenericForm)).Cast<GenericForm>().Where(f => f.IsSolid))
                            if (!knownIds.Contains(U.IdValue(ef.Id))) candidateElems.Add(ef);
                    }
                    var face = ConnectorFace(at, dir, opt, candidateElems);
                    bool collar = false;
                    if (face == null)
                    {
                        var stub = Collar(c, at, dir);
                        face = ConnectorFace(at, dir, opt, new[] { (Element)stub });
                        collar = true;
                        if (face == null) throw new InvalidOperationException("no face to place it on");
                    }
                    ConnectorElement ce;
                    switch (c.Domain)
                    {
                        case "duct":
                            ce = ConnectorElement.CreateDuctConnector(_doc, ParseEnum(c.System, Autodesk.Revit.DB.Mechanical.DuctSystemType.SupplyAir),
                                c.Shape == "rect" ? ConnectorProfileType.Rectangular : ConnectorProfileType.Round, face.Reference);
                            break;
                        case "pipe":
                            ce = ConnectorElement.CreatePipeConnector(_doc, ParseEnum(c.System, Autodesk.Revit.DB.Plumbing.PipeSystemType.OtherPipe), face.Reference);
                            break;
                        case "electrical":
                            ce = ConnectorElement.CreateElectricalConnector(_doc, ParseEnum(c.System, Autodesk.Revit.DB.Electrical.ElectricalSystemType.PowerCircuit), face.Reference);
                            break;
                        case "cabletray": ce = ConnectorElement.CreateCableTrayConnector(_doc, face.Reference); break;
                        default: ce = ConnectorElement.CreateConduitConnector(_doc, face.Reference); break;
                    }
                    int links = 0;
                    if (c.Shape == "rect" && c.Domain != "electrical")
                    {
                        links += SizeParam(ce, BuiltInParameter.CONNECTOR_WIDTH, c.Width, c.WidthParam, label);
                        links += SizeParam(ce, BuiltInParameter.CONNECTOR_HEIGHT, c.Height, c.HeightParam, label);
                    }
                    else if (c.Domain != "electrical")
                        links += SizeParam(ce, BuiltInParameter.CONNECTOR_DIAMETER, c.Diameter, c.DiameterParam, label);
                    if (c.Angle.HasValue)
                    {
                        var ap = ce.get_Parameter(BuiltInParameter.CONNECTOR_ANGLE);
                        if (ap != null)
                        {
                            if (c.AngleParam != null && _params.TryGetValue(c.AngleParam, out var afp))
                            {
                                try { _fm.AssociateElementParameterToFamilyParameter(ap, afp); links++; }
                                catch (Exception e) { _rep.Warnings.Add($"{label}: angle not linked to '{c.AngleParam}' ({e.Message})."); }
                            }
                            else if (!ap.IsReadOnly) ap.Set(U.Deg(c.Angle.Value));
                        }
                    }
                    if (c.Flow != null)
                    {
                        var fp = ce.get_Parameter(c.Domain == "pipe" ? BuiltInParameter.RBS_PIPE_FLOW_DIRECTION_PARAM : BuiltInParameter.RBS_DUCT_FLOW_DIRECTION_PARAM);
                        var flow = c.Flow == "in" ? FlowDirectionType.In : c.Flow == "out" ? FlowDirectionType.Out : FlowDirectionType.Bidirectional;
                        if (fp != null && !fp.IsReadOnly) fp.Set((int)flow);
                    }
                    made.Add(c.Domain + (collar ? " (collar added)" : "") + (links > 0 ? $", size linked" : ""));
                }
                catch (Exception e) { _rep.Warnings.Add($"{label} was not created: {e.Message}"); }
            }
            if (made.Count > 0) _rep.Passed.Add($"Connectors: {made.Count} — {string.Join("; ", made)}.");
        }

        private static T ParseEnum<T>(string name, T fallback) where T : struct
            => !string.IsNullOrWhiteSpace(name) && Enum.TryParse(name.Replace(" ", ""), true, out T v) ? v : fallback;

        private int SizeParam(ConnectorElement ce, BuiltInParameter bip, double mm, string param, string label)
        {
            var p = ce.get_Parameter(bip);
            if (p == null) return 0;
            if (param != null && _params.TryGetValue(param, out var fp))
            {
                try { _fm.AssociateElementParameterToFamilyParameter(p, fp); return 1; }
                catch (Exception e) { _rep.Warnings.Add($"{label}: size not linked to '{param}' ({e.Message})."); }
            }
            if (!p.IsReadOnly) p.Set(U.Mm(mm));
            return 0;
        }

        /// <summary>The smallest planar face facing dir whose plane passes through the point and that contains it.</summary>
        private static PlanarFace ConnectorFace(XYZ at, XYZ dir, Options opt, IEnumerable<Element> elements)
        {
            PlanarFace best = null;
            foreach (var e in elements)
                foreach (var f in PlanarFaces(e, opt))
                {
                    if (f.Reference == null || f.FaceNormal.DotProduct(dir) < 0.999) continue;
                    if (Math.Abs((at - f.Origin).DotProduct(f.FaceNormal)) > U.Mm(0.5)) continue;
                    var hit = f.Project(at);
                    if (hit == null || hit.Distance > U.Mm(0.5)) continue;
                    if (best == null || f.Area < best.Area) best = f;
                }
            if (best != null) return best;
            // Pipe and duct ends are rings: the centre is in the hole, so take the face whose outline surrounds it.
            foreach (var e in elements)
                foreach (var f in PlanarFaces(e, opt))
                {
                    if (f.Reference == null || f.FaceNormal.DotProduct(dir) < 0.999) continue;
                    var d = at - f.Origin;
                    if (Math.Abs(d.DotProduct(f.FaceNormal)) > U.Mm(0.5)) continue;
                    var box = f.GetBoundingBox();
                    double u = d.DotProduct(f.XVector), v = d.DotProduct(f.YVector);
                    if (u < box.Min.U || u > box.Max.U || v < box.Min.V || v > box.Max.V) continue;
                    if (best == null || f.Area < best.Area) best = f;
                }
            return best;
        }

        /// <summary>A 10 mm collar of the connector's size, ending on the connector point.</summary>
        private Extrusion Collar(ResolvedConnector c, XYZ at, XYZ dir)
        {
            double depth = 10;
            var origin = at - dir * U.Mm(depth);
            var a = Math.Abs(dir.Z) > 0.5 ? XYZ.BasisX : XYZ.BasisZ;
            var b = dir.CrossProduct(a).Normalize();
            var loop = new CurveArray();
            if (c.Shape == "rect" && c.Width > 0)
            {
                double w = U.Mm(c.Width / 2), h = U.Mm(c.Height / 2);
                var p = new[] { origin - a * w - b * h, origin + a * w - b * h, origin + a * w + b * h, origin - a * w + b * h };
                for (int i = 0; i < 4; i++) loop.Append(Line.CreateBound(p[i], p[(i + 1) % 4]));
            }
            else
            {
                double r = U.Mm(Math.Max(c.Diameter, 20) / 2);
                loop.Append(Arc.Create(origin, r, 0, Math.PI, a, b));
                loop.Append(Arc.Create(origin, r, Math.PI, 2 * Math.PI, a, b));
            }
            var profile = new CurveArrArray(); profile.Append(loop);
            var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(dir, origin));
            var ext = _doc.FamilyCreate.NewExtrusion(true, profile, sp, U.Mm(depth));
            _doc.Regenerate();
            return ext;
        }

        // ------------------------------------------------------------------ turned parts

        private static Line TurnAxis(ResolvedSolid r)
        {
            var p = U.P(r.RotAbout[0], r.RotAbout[1], r.RotAbout[2]);
            return Line.CreateBound(p, p + U.Axis(r.RotAxis));
        }

        /// <summary>The view that looks along an axis: plan for z, front for y, a side elevation for x.</summary>
        private View ViewAlong(int axis)
        {
            if (axis == 2) return _plan;
            if (axis == 1) return _front;
            return new FilteredElementCollector(_doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.Elevation && Math.Abs(Math.Abs(v.ViewDirection.X) - 1) < 1e-6)
                ?? throw new InvalidOperationException("the template has no left or right elevation view");
        }

        /// <summary>
        /// A box that turns with an angle parameter: drawn on a reference plane through the pivot, with a labelled angular
        /// dimension to a fixed plane through the same pivot (the usual hand-made blade/flap family).
        /// </summary>
        private Extrusion TurnedBox(SolidSpec s, ResolvedSolid r)
        {
            int k = r.RotAxis, u = (k + 1) % 3, w = (k + 2) % 3;
            XYZ A = U.Axis(k), Ux = U.Axis(u), Wx = U.Axis(w);
            var P = U.P(r.RotAbout[0], r.RotAbout[1], r.RotAbout[2]);
            var view = ViewAlong(k);

            // Angles of every type decide which fixed plane the dimension can use (Revit can't dimension 0° or 180°).
            var angles = _spec.Types.Select(t => { try { return new SpecResolver(_spec, t).Resolve(s).RotDeg; } catch { return r.RotDeg; } }).ToList();
            bool fromU = angles.All(a => Math.Abs(Math.Sin(a * Math.PI / 180)) > Math.Sin(5 * Math.PI / 180));
            bool fromW = !fromU && angles.All(a => Math.Abs(Math.Cos(a * Math.PI / 180)) > Math.Sin(5 * Math.PI / 180));
            if (!fromU && !fromW) throw new InvalidOperationException("the types need angles that stay clear of either 0°/180° or 90°");

            double th = r.RotDeg * Math.PI / 180;
            XYZ Ut = Ux * Math.Cos(th) + Wx * Math.Sin(th), Wt = -Ux * Math.Sin(th) + Wx * Math.Cos(th);
            double len = U.Mm(Math.Max(200, Math.Max(Math.Abs(r.Max[u] - r.RotAbout[u]), Math.Abs(r.Min[u] - r.RotAbout[u])) * 1.5));

            var turn = _doc.FamilyCreate.NewReferencePlane(P, P + Ut * len, A, view);
            turn.Name = FreePlaneName($"FF {s.Id} Turn");
            var fixedDir = fromU ? Ux : Wx;
            var fixedPlane = new FilteredElementCollector(_doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>()
                .FirstOrDefault(rp => rp.Id != turn.Id && Math.Abs(Math.Abs(rp.Normal.DotProduct(fromU ? Wx : Ux)) - 1) < 1e-6
                                      && Math.Abs((P - rp.BubbleEnd).DotProduct(rp.Normal)) < U.Mm(0.5));
            if (fixedPlane == null)
            {
                fixedPlane = _doc.FamilyCreate.NewReferencePlane(P, P + fixedDir * len, A, view);
                fixedPlane.Name = FreePlaneName($"FF {s.Id} Turn Base");
            }
            _doc.Regenerate();   // a new reference plane has no geometry to dimension until the document regenerates

            // Angular dimension between the fixed plane and the turning plane, labelled with the angle.
            double a0 = fromU ? 0 : Math.PI / 2, a1 = th;
            double lo = Math.Min(a0, a1), hi = Math.Max(a0, a1);
            if (hi - lo < 1e-3) hi = lo + 1e-3;
            var arc = Arc.Create(P, len * 0.6, lo, hi, Ux, Wx);
            var dim = _doc.FamilyCreate.NewAngularDimension(view, arc, fixedPlane.GetReference(), turn.GetReference());
            dim.FamilyLabel = AngleParameter(s, fromU);

            // The box, drawn on the turning plane: profile across (along the turned u) and along the axis, thickness across the plane.
            double u0 = r.Min[u] - r.RotAbout[u], u1 = r.Max[u] - r.RotAbout[u];
            double z0 = r.Min[k] - r.RotAbout[k], z1 = r.Max[k] - r.RotAbout[k];
            double w0 = r.Min[w] - r.RotAbout[w], w1 = r.Max[w] - r.RotAbout[w];
            XYZ Pt(double uu, double zz) => P + Ut * U.Mm(uu) + A * U.Mm(zz);
            var loop = new CurveArray();
            var c = new[] { Pt(u0, z0), Pt(u1, z0), Pt(u1, z1), Pt(u0, z1) };
            for (int i = 0; i < 4; i++) loop.Append(Line.CreateBound(c[i], c[(i + 1) % 4]));
            var profile = new CurveArrArray(); profile.Append(loop);
            var sp = SketchPlane.Create(_doc, turn.Id);
            bool along = sp.GetPlane().Normal.DotProduct(Wt) > 0;
            var ext = _doc.FamilyCreate.NewExtrusion(!s.IsVoid, profile, sp, U.Mm(w1 - w0));
            ext.get_Parameter(BuiltInParameter.EXTRUSION_START_PARAM).Set(U.Mm(along ? w0 : -w1));
            ext.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM).Set(U.Mm(along ? w1 : -w0));
            _doc.Regenerate();
            _rep.Passed.Add($"Solid '{s.Id}': turns with '{dim.FamilyLabel.Definition.Name}' (reference plane and angular dimension).");
            return ext;
        }

        /// <summary>The angle parameter for a turned part: the named angle parameter, or one with the angle formula (90° minus it when measured from the other plane).</summary>
        private FamilyParameter AngleParameter(SolidSpec s, bool direct)
        {
            string text = s.Rotate.Angle.ToString().Trim();
            var named = _spec.Parameters.FirstOrDefault(p => string.Equals(p.Name, text, StringComparison.OrdinalIgnoreCase) && p.Kind == ParamKinds.Angle);
            if (direct && named != null && _params.TryGetValue(named.Name, out var fp)) return fp;
            var helper = U.AddParam(_fm, UniqueParamName($"FF {s.Id} Turn"), ParamKinds.Angle, false, constraintsGroup: true);
            _fm.SetFormula(helper, direct ? text : $"90° - ({text})");
            _params[helper.Definition.Name] = helper;
            return helper;
        }

        private string FreePlaneName(string name)
        {
            var names = new HashSet<string>(new FilteredElementCollector(_doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>().Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            string n = name; int i = 2;
            while (names.Contains(n)) n = $"{name} {i++}";
            return n;
        }

        // ------------------------------------------------------------------ parametric arrays

        /// <summary>
        /// A repeat whose count uses parameters becomes a Revit linear or radial array labelled with an integer parameter, so the
        /// number of copies follows the type (e.g. louvre blades from width, flange nuts from bolt count). The first copy stays;
        /// the others are replaced by the array.
        /// </summary>
        private void ArrayRepeats()
        {
            foreach (var s in _spec.Solids.Where(x => x.Repeat != null && !IsPlainNumber(x.Repeat.Count)))
            {
                string label = $"Repeat of '{s.Id}'";
                if (s.Repeat.IsCircular)
                {
                    var message = $"{label}: variable circular void arrays cannot use visibility-controlled count layouts; use a parameter-driven cut profile.";
                    _rep.Warnings.Add(message);
                    if (_opt.TestParametrics) _rep.FlexFailures.Add(message);
                    continue;
                }
                try
                {
                    var copies = _res.ResolveAll(s);
                    int n = copies.Count;
                    if (n < 2) { _rep.Warnings.Add($"{label}: the count is {n} for this type, so no array was made."); continue; }
                    if (!copies.All(c => _copyForms.ContainsKey(c.Id)))
                    { _rep.Warnings.Add($"{label}: some copies were built as free form, so the count stays fixed."); continue; }
                    var first = _copyForms[copies[0].Id];

                    var fp = CountParameter(s);
                    if (fp == null) continue;

                    BaseArray array;
                    {
                        var step = s.Repeat.Step.Take(3).Select(t => _res.Eval(t)).ToArray();
                        var move = U.P(step[0], step[1], step[2]);
                        if (move.GetLength() < 1e-6) { _rep.Warnings.Add($"{label}: the step is zero, so no array was made."); continue; }
                        var view = new FilteredElementCollector(_doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(v => !v.IsTemplate) as View ?? _front;
                        array = LinearArray.Create(_doc, view, first.Select(f => f.Id).ToList(), n, move, ArrayAnchorMember.Second);
                    }
                    // Remove the separately built copies 2..n; the array made its own.
                    foreach (var c in copies.Skip(1))
                    {
                        foreach (var f in _copyForms[c.Id])
                        {
                            _forms.RemoveAll(x => x.form.Id == f.Id);
                            _doc.Delete(f.Id);
                        }
                        _copyForms.Remove(c.Id);
                    }
                    array.Label = fp;
                    _flexArrayIds[s.Id] = array.Id;
                    foreach (var id in array.GetCopiedMemberIds())
                        if (_doc.GetElement(id) is GenericForm g) _forms.Add((s, g));
                    _rep.Passed.Add($"{label}: Revit array of {n}, count from '{fp.Definition.Name}'" +
                                        (s.Repeat.Step.Any(t => !IsPlainNumber(t)) ? " (spacing fixed at this type's value)." : "."));
                }
                catch (Exception e) { _rep.Warnings.Add($"{label}: kept as separate copies, so the count stays fixed ({e.Message})."); }
            }
        }

        private RadialArray CreateCircularArray(IList<ElementId> ids, RepeatSpec rep, int count, string owner)
        {
            var (ax, center, stepDeg) = _res.CircularRepeatParams(rep, owner);
            XYZ axisDir = ax == 0 ? XYZ.BasisX : ax == 1 ? XYZ.BasisY : XYZ.BasisZ;
            XYZ centerPt = AtTemplatePoint(center);
            var axisLine = Line.CreateBound(centerPt, centerPt + axisDir);
            // A fixed pitch is valid even in Revit 2018-2020. Never give the old API a complete 2π angle.
            return RadialArray.Create(_doc, ViewForAxis(axisDir), ids, count, axisLine, stepDeg * Math.PI / 180.0, ArrayAnchorMember.Second);
        }

        private View ViewForAxis(XYZ axisDir) =>
            new FilteredElementCollector(_doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(v => !v.IsTemplate
                                     && (v.ViewType == ViewType.FloorPlan || v.ViewType == ViewType.CeilingPlan || v.ViewType == ViewType.Elevation || v.ViewType == ViewType.Section)
                                     && Math.Abs(v.ViewDirection.DotProduct(axisDir)) > 0.99)
            ?? (Math.Abs(axisDir.Z) > 0.9 ? _plan : _front);

        private static bool IsPlainNumber(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float ||
            (t.Type == JTokenType.String && double.TryParse((string)t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)));

        /// <summary>The integer parameter that drives a repeat: the named integer parameter, or a new one with the count formula.</summary>
        private FamilyParameter CountParameter(SolidSpec s) => CountParameterFor(s.Repeat.Count, s.Id);

        private FamilyParameter CountParameterFor(JToken count, string id)
        {
            string text = count.ToString().Trim();
            var named = _spec.Parameters.FirstOrDefault(p => string.Equals(p.Name, text, StringComparison.OrdinalIgnoreCase));
            if (named != null)
            {
                if (named.Kind == ParamKinds.Integer && _params.TryGetValue(named.Name, out var ip)) return ip;
                if (named.Kind != ParamKinds.Integer)
                    _rep.Warnings.Add($"Repeat of '{id}': '{named.Name}' is not an integer parameter; a count parameter with a formula is used instead.");
            }
            string formula = FormulaUnits.ToRevit(text, FormulaDimension, 0, FormulaName);
            var fp = U.AddParam(_fm, UniqueParamName($"{id} Count"), ParamKinds.Integer, UsesInstance(text), constraintsGroup: true);
            _fm.SetFormula(fp, formula);
            _params[fp.Definition.Name] = fp;
            return fp;
        }

        // ------------------------------------------------------------------ visibility and plan symbols

        /// <summary>
        /// Visibility Settings per part (detail levels, the views it shows in; the simplified plan hides all 3D in plan)
        /// and the Visible parameter linked to a yes/no family parameter.
        /// </summary>
        private void ApplyVisibility()
        {
            int set = 0, linked = 0;
            foreach (var (s, form) in _forms.Where(f => !f.spec.IsVoid))
            {
                bool lv(string l) => s.Detail == null || s.Detail.Contains(l);
                bool vw(string v) => s.Views == null || s.Views.Contains(v);
                bool hidePlan = _opt.SimplifiedPlan || PlanSymbols.SymbolOnly(_spec);   // the 2D symbol replaces the 3D in plan
                bool plan = vw("plan") && !hidePlan;
                if (s.Detail != null || s.Views != null || hidePlan)
                {
                    try
                    {
                        form.SetVisibility(new FamilyElementVisibility(FamilyElementVisibilityType.Model)
                        {
                            IsShownInCoarse = lv("coarse"), IsShownInMedium = lv("medium"), IsShownInFine = lv("fine"),
                            IsShownInPlanRCPCut = plan, IsShownInTopBottom = plan,
                            IsShownInFrontBack = vw("front"), IsShownInLeftRight = vw("side"),
                        });
                        if (s.Detail != null || s.Views != null) set++;
                    }
                    catch (Exception e) { _rep.Warnings.Add($"Visibility settings for '{s.Id}': {e.Message}"); }
                }
                if (s.Visible != null && LinkVisible(form, s.Visible, $"'{s.Id}'")) linked++;
            }
            if (set > 0) _rep.Passed.Add($"Visibility settings: {set} part(s) set by detail level or view.");
            if (linked > 0) _rep.Passed.Add($"Visible parameter: {linked} part(s) switch with yes/no parameters.");
        }

        /// <summary>Puts parts on subcategories of the family category (made when missing), for Visibility/Graphics and object styles.</summary>
        private void SetSubcategories()
        {
            var parts = _forms.Where(f => !f.spec.IsVoid && f.spec.Subcategory != null).ToList();
            if (parts.Count == 0) return;
            var cat = _doc.OwnerFamily.FamilyCategory;
            if (cat == null) { _rep.Warnings.Add("Subcategories: the family has no category."); return; }
            var made = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            foreach (Category sc in cat.SubCategories) made[sc.Name] = sc;
            int set = 0;
            foreach (var (s, form) in parts)
            {
                try
                {
                    if (!made.TryGetValue(s.Subcategory, out var sub))
                    {
                        sub = _doc.Settings.Categories.NewSubcategory(cat, s.Subcategory);
                        made[s.Subcategory] = sub;
                    }
                    form.Subcategory = sub;
                    set++;
                }
                catch (Exception e) { _rep.Warnings.Add($"Subcategory '{s.Subcategory}' for '{s.Id}': {e.Message}"); }
            }
            if (set > 0) _rep.Passed.Add($"Subcategories: {string.Join(", ", parts.Select(p => p.spec.Subcategory).Distinct(StringComparer.OrdinalIgnoreCase))} ({set} part(s)).");
        }

        private bool LinkVisible(Element e, string paramName, string label)
        {
            try
            {
                var fp = _fm.get_Parameter(paramName);
                var ep = e.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM);
                if (fp == null || ep == null) { _rep.Warnings.Add($"Visible parameter for {label}: '{paramName}' was not found."); return false; }
                _fm.AssociateElementParameterToFamilyParameter(ep, fp);
                return true;
            }
            catch (Exception ex) { _rep.Warnings.Add($"Visible parameter for {label}: {ex.Message}"); return false; }
        }

        /// <summary>2D plan symbols: symbolic lines and arcs on the floor (shown in plan views only), and masking regions.</summary>
        private void DrawSymbols()
        {
            var symbols = FamilyForge.Core.Spec.Visibility.ResolveAll(_spec, _res);
            if (symbols.Count == 0) return;
            var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
            int drawn = 0, locked = 0;
            var made = new List<(SymbolicCurve curve, Line line)>();
            int symbolIndex = 0;
            foreach (var y in symbols)
            {
                var flexElements = new List<ElementId>();
                _flexSymbolElements[symbolIndex++] = flexElements;
                string label = y.Id != null ? $"Symbol '{y.Id}'" : "A symbol";
                try
                {
                    if (y.Kind == "text")
                    {
                        // Text in a 3D family's plan view does not show in projects; a detail component can carry it.
                        _rep.Warnings.Add($"{label}: text shows only when the 2D symbol is a detail component; skipped.");
                        continue;
                    }
                    if (y.Kind == "mask")
                    {
#if REVIT_LEGACY_ID
                        _rep.Warnings.Add($"{label}: masking regions need Revit 2024 or later; skipped.");
                        continue;
#else
                        var region = FilledRegion.CreateMaskingRegion(_doc, sp, new List<CurveLoop> { RegionLoop(y, ShortTolFt, _templateOriginMm[0], _templateOriginMm[1]) });
                        SymbolVisibility(region, y, label);
                        flexElements.Add(region.Id);
                        drawn++;
                        continue;
#endif
                    }
                    var curves = new List<Curve>();
                    if (y.Sector) curves.AddRange(SectorCurves(y, _templateOriginMm[0], _templateOriginMm[1]));   // a filled circle or pie drawn as its outline
                    else if (y.Kind == "arc")
                    {
                        var c = U.P(y.Center[0] + _templateOriginMm[0], y.Center[1] + _templateOriginMm[1], 0);
                        double r = U.Mm(y.Radius), a0 = y.A0 * Math.PI / 180, a1 = y.A1 * Math.PI / 180;
                        if (y.A1 - y.A0 >= 359.999) { curves.Add(Arc.Create(c, r, 0, Math.PI, XYZ.BasisX, XYZ.BasisY)); curves.Add(Arc.Create(c, r, Math.PI, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY)); }
                        else curves.Add(Arc.Create(c, r, a0, a1, XYZ.BasisX, XYZ.BasisY));
                    }
                    else
                    {
                        int n = y.Points.Count;
                        for (int k = 1; k < n + (y.Closed ? 1 : 0); k++)
                        {
                            XYZ p0 = U.P(y.Points[k - 1][0] + _templateOriginMm[0], y.Points[k - 1][1] + _templateOriginMm[1], 0);
                            XYZ p1 = U.P(y.Points[k % n][0] + _templateOriginMm[0], y.Points[k % n][1] + _templateOriginMm[1], 0);
                            if (p0.DistanceTo(p1) >= ShortTolFt) curves.Add(Line.CreateBound(p0, p1));
                        }
                    }
                    foreach (var curve in curves)
                    {
                        var sc = _doc.FamilyCreate.NewSymbolicCurve(curve, sp);
                        flexElements.Add(sc.Id);
                        SymbolVisibility(sc, y, label);
                        if (curve is Line ln) made.Add((sc, ln));
                    }
                    drawn++;
                }
                catch (Exception e) { _rep.Warnings.Add($"{label} was not drawn: {e.Message}"); }
            }
            // Lines on a reference plane are locked to it; lines that meet them at their ends join and stretch with them.
            if (_spec.Mode == SpecModes.Parametric && made.Count > 0 && _plan != null)
            {
                _doc.Regenerate();
                foreach (var (curve, line) in made) { try { if (LockToPlane(_plan, curve, line)) locked++; } catch { } }
            }
            _rep.LockedFaces += locked;
            if (drawn > 0)
                _rep.Passed.Add($"Plan symbols: {drawn} drawn" + (_spec.Mode != SpecModes.Parametric ? "." : locked > 0
                    ? $"; {locked} line(s) locked to reference planes, so the symbol follows the sizes."
                    : " (they keep their size when the family flexes)."));
        }

        private void SymbolVisibility(Element e, ResolvedSymbol y, string label)
        {
            if (y.Detail != null && e is SymbolicCurve sc)
            {
                bool lv(string l) => y.Detail.Contains(l);
                try { sc.SetVisibility(new FamilyElementVisibility(FamilyElementVisibilityType.ViewSpecific) { IsShownInCoarse = lv("coarse"), IsShownInMedium = lv("medium"), IsShownInFine = lv("fine") }); }
                catch (Exception ex) { _rep.Warnings.Add($"{label}: detail levels not set ({ex.Message})."); }
            }
            else if (y.Detail != null) _rep.Warnings.Add($"{label}: masking regions show at every detail level.");
            if (y.Visible != null) LinkVisible(e, y.Visible, label);
        }

        /// <summary>
        /// A masking region under the footprint, so floor patterns and lines beneath the family are hidden in plan.
        /// Revit 2024+ only (FilledRegion.CreateMaskingRegion for 3D families arrived in 2024).
        /// </summary>
        private void AddPlanMask(double x0, double x1, double y0, double y1)
        {
#if REVIT_LEGACY_ID
            _rep.Warnings.Add("Plan masking region skipped: Revit 2024 or later is needed to add one automatically.");
#else
            try
            {
                var loop = Loop(new[] { U.P(x0, y0, 0), U.P(x1, y0, 0), U.P(x1, y1, 0), U.P(x0, y1, 0) });
                var sp = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
                FilledRegion.CreateMaskingRegion(_doc, sp, new List<CurveLoop> { loop });
                _rep.Passed.Add("Plan masking region added under the footprint.");
            }
            catch (Exception e) { _rep.Warnings.Add("Plan masking region skipped: " + e.Message); }
#endif
        }

        // ------------------------------------------------------------------ types, checks, output

        private void FlexTypes()
        {
            bool audit = !_opt.TestParametrics && _spec.Mode == SpecModes.Parametric && !TwoD.Is2D(_spec);
            if (audit) MeasurePrimitiveType(_spec.Types[0], "declared");
            for (int i = 1; i < _spec.Types.Count; i++)
            {
                var type = _spec.Types[i];
                using (var t = new Transaction(_doc, "Type " + type.Name))
                {
                    var q = QuietFailures.Attach(t);
                    t.Start();
                    try
                    {
                        _fm.CurrentType = _fm.Types.Cast<FamilyType>().FirstOrDefault(x => x.Name == type.Name) ?? _fm.NewType(type.Name);
                        SetTypeValues(type, first: false);
                        _doc.Regenerate();
                    }
                    catch (Autodesk.Revit.Exceptions.RegenerationFailedException)
                    {
                        t.RollBack();
                        throw;
                    }
                    catch (Exception e) { q.Errors.Add(e.Message); }
                    if (q.Errors.Count > 0)
                    {
                        t.RollBack();
                        string msg = $"Type '{type.Name}' does not flex: {string.Join("; ", q.Errors.Distinct())}";
                        _rep.Warnings.Add(msg);
                        if (audit) FlexFailure(type.Name, "declared", msg);
                        if (_opt.TestParametrics && _spec.Mode == SpecModes.Parametric) _rep.FlexFailures.Add(msg);
                        continue;
                    }
                    if (t.Commit() != TransactionStatus.Committed)
                    {
                        string msg = $"Type '{type.Name}' was rolled back by Revit." + (q.Errors.Count == 0 ? "" : " " + string.Join("; ", q.Errors.Distinct()));
                        _rep.Warnings.Add(msg);
                        if (audit) FlexFailure(type.Name, "declared", msg);
                        if (_opt.TestParametrics && _spec.Mode == SpecModes.Parametric) _rep.FlexFailures.Add(msg);
                    }
                    else
                    {
                        _rep.Passed.Add($"Type '{type.Name}' flexes.");
                        if (audit) MeasurePrimitiveType(type, "declared");
                    }
                }
            }
            // Leave the first type current.
            using (var t = new Transaction(_doc, "Default type"))
            {
                t.Start();
                var first = _fm.Types.Cast<FamilyType>().FirstOrDefault(x => x.Name == _spec.Types[0].Name);
                if (first != null) _fm.CurrentType = first;
                if (t.Commit() != TransactionStatus.Committed)
                {
                    FlexFailure(_spec.Types[0].Name, "declared", "Revit could not restore the nominal family type.");
                    return;
                }
            }
        }

        private void Measure()
        {
            _rep.FormCount = new FilteredElementCollector(_doc).OfClass(typeof(GenericForm)).GetElementCount();
            _rep.ParameterCount = _fm.Parameters.Size;
            _rep.TypeCount = _fm.Types.Size;
            _rep.Passed.Add($"Built in Revit {_app.VersionNumber}: {_rep.FormCount} forms, {_rep.TypeCount} type(s), template {_rep.Template}.");
            if (_spec.Mode == SpecModes.Parametric) _rep.Passed.Add($"{_rep.LockedFaces} faces locked to reference planes.");
            if (TwoD.Is2D(_spec))
                _rep.Passed.Add($"Drawn: {new FilteredElementCollector(_doc).OfClass(typeof(CurveElement)).GetElementCount()} line(s), {new FilteredElementCollector(_doc).OfClass(typeof(FilledRegion)).GetElementCount()} region(s), {new FilteredElementCollector(_doc).OfClass(typeof(TextNote)).GetElementCount()} text(s).");
            int expected = _spec.Solids.Count;
            if (_rep.FormCount < expected) _rep.Warnings.Add($"{expected - _rep.FormCount} of {expected} solids were not created (see warnings above).");
        }

        /// <summary>
        /// The overall box of the solid forms and nested components as Revit built them (first type current), so the
        /// session can compare it with the preview. Voids are left out.
        /// </summary>
        private void MeasureSize()
        {
            try
            {
                var min = new XYZ(double.MaxValue, double.MaxValue, double.MaxValue);
                var max = new XYZ(double.MinValue, double.MinValue, double.MinValue);
                int n = 0;
                void Add(BoundingBoxXYZ b)
                {
                    if (b == null) return;
                    min = new XYZ(Math.Min(min.X, b.Min.X), Math.Min(min.Y, b.Min.Y), Math.Min(min.Z, b.Min.Z));
                    max = new XYZ(Math.Max(max.X, b.Max.X), Math.Max(max.Y, b.Max.Y), Math.Max(max.Z, b.Max.Z));
                    n++;
                }
                foreach (var f in new FilteredElementCollector(_doc).OfClass(typeof(GenericForm)).Cast<GenericForm>())
                    if (f.IsSolid) Add(f.get_BoundingBox(null));
                foreach (var fi in new FilteredElementCollector(_doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
                {
                    var cat = fi.Symbol?.Family?.FamilyCategory;
                    if (cat != null && cat.CategoryType == CategoryType.Annotation) continue;
                    if (fi.Symbol?.Family?.FamilyCategory?.Id == Category.GetCategory(_doc, BuiltInCategory.OST_DetailComponents)?.Id) continue;
                    Add(fi.get_BoundingBox(null));
                }
                if (n > 0) _rep.MeasuredSize = new[] { U.ToMm(max.X - min.X), U.ToMm(max.Y - min.Y), U.ToMm(max.Z - min.Z) };
            }
            catch (Exception) { /* the size check is a help, never a reason to fail the build */ }
        }

        private byte[] TryExportImage()
        {
            string dir = Path.Combine(Path.GetTempPath(), "FamilyForge", "img", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                ElementId viewId;
                using (var t = new Transaction(_doc, "Review view"))
                {
                    t.Start();
                    var vft = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                        .FirstOrDefault(x => x.ViewFamily == ViewFamily.ThreeDimensional);
                    if (vft == null) { t.RollBack(); return null; }
                    var v3 = View3D.CreateIsometric(_doc, vft.Id);
                    v3.DisplayStyle = DisplayStyle.ShadingWithEdges;
                    v3.DetailLevel = ViewDetailLevel.Fine;
                    // View from front-right-above, like a catalogue photo.
                    var forward = new XYZ(-1, 1.6, -1.1).Normalize();
                    var right = forward.CrossProduct(XYZ.BasisZ).Normalize();
                    var up = right.CrossProduct(forward).Normalize();
                    v3.SetOrientation(new ViewOrientation3D(forward.Negate().Multiply(U.Mm(10000)), up, forward));
                    viewId = v3.Id;
                    t.Commit();
                }
                var o = new ImageExportOptions
                {
                    ExportRange = ExportRange.SetOfViews,
                    FilePath = Path.Combine(dir, "review"),
                    HLRandWFViewsFileType = ImageFileType.PNG,
                    ShadowViewsFileType = ImageFileType.PNG,
                    ImageResolution = ImageResolution.DPI_150,
                    PixelSize = 1200,
                    FitDirection = FitDirectionType.Horizontal,
                    ZoomType = ZoomFitType.FitToPage,
                };
                o.SetViewsAndSheets(new List<ElementId> { viewId });
                _doc.ExportImage(o);
                var png = Directory.GetFiles(dir, "*.png").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                return png == null ? null : File.ReadAllBytes(png);
            }
            catch (Exception e)
            {
                _rep.Warnings.Add("Revit image export unavailable; the review uses the preview render. (" + e.Message + ")");
                return null;
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        private void Save()
        {
            if (!_ownsDoc && _opt.SaveFolder == null)
            {
                _rep.Passed.Add($"Built into the open family '{_doc.Title}'. It is not saved yet.");
                return;
            }
            string folder = _opt.SaveFolder ?? Path.Combine(Path.GetTempPath(), "FamilyForge", "builds", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string file = U.SafeFileName(string.IsNullOrWhiteSpace(_opt.FileName) ? _spec.Name : _opt.FileName);
            string path = Path.Combine(folder, file + ".rfa");
            // Edit existing: the family's own file is saved in place.
            if (!string.IsNullOrEmpty(_doc.PathName) && string.Equals(Path.GetFullPath(_doc.PathName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) _doc.Save();
            else _doc.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1 });
            _rep.RfaPath = path;
            _rep.FileBytes = new FileInfo(path).Length;
            _rep.Passed.Add($"File size {_rep.FileBytes / 1024.0 / 1024.0:0.00} MB.");
        }
    }
}

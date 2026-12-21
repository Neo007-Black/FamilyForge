using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>Flex independent parameters in the built family and roll back every test, including any automatic Revit changes.</summary>
    internal sealed class ParametricFlexTester
    {
        private const string ConnectorsKey = "\u001fconnectors";
        private const string SymbolsKey = "\u001fsymbols";
        private const string FormulasKey = "\u001fformulas";
        private readonly Document _doc;
        private readonly FamilySpec _spec;
        private readonly Dictionary<string, List<ElementId>> _forms, _nested;
        private readonly Dictionary<string, ElementId> _arrays;
        private readonly HashSet<string> _radialPatternGroups;
        private readonly Dictionary<int, List<ElementId>> _symbolElements;
        private readonly Dictionary<int, NativeSymbolMeasurement> _symbolSnapshots;
        private readonly bool _symbolComponent;
        private readonly double[] _origin;
        private readonly double _shortTolerance;
        private JArray _firstSymbols;
        private readonly BuildReport _report;
        private readonly NativePartChecker _parts;

        public ParametricFlexTester(Document doc, FamilySpec spec, Dictionary<string, List<ElementId>> forms,
            Dictionary<string, List<ElementId>> nested, Dictionary<string, ElementId> arrays, HashSet<string> radialPatternGroups,
            Dictionary<int, List<ElementId>> symbolElements, Dictionary<int, NativeSymbolMeasurement> symbolSnapshots, bool symbolComponent, double[] origin,
            double shortTolerance, bool cutVoids, BuildReport report)
        {
            _doc = doc;
            _spec = spec;
            _forms = forms;
            _nested = nested;
            _arrays = arrays;
            _radialPatternGroups = radialPatternGroups;
            _symbolElements = symbolElements;
            _symbolSnapshots = symbolSnapshots;
            _symbolComponent = symbolComponent;
            _origin = origin;
            _shortTolerance = shortTolerance;
            _report = report;
            _parts = new NativePartChecker(shortTolerance, origin, cutVoids);
        }

        public void Run()
        {
            var first = _spec.Types.First();
            if (_doc.FamilyManager.CurrentType?.Name != first.Name)
            {
                _report.FlexFailures.Add($"Revit could not restore default type '{first.Name}' before testing its parameters.");
                return;
            }
            var initial = SingleType(first);
            Dictionary<string, JArray> expected;
            try { expected = Expected(initial); }
            catch (Exception e)
            {
                _report.FlexSkipped.Add("Could not resolve the default size for Revit testing: " + e.Message);
                return;
            }
            _firstSymbols = Items(expected, SymbolsKey);
            var editable = _spec.Parameters.Where(p => !FlexTestValues.IsDriven(_spec, p)
                && (SpecResolver.IsNumericKind(p.Kind) || p.Kind == ParamKinds.YesNo)).ToList();
            if (editable.Count == 0) _report.FlexSkipped.Add("No editable numeric or Yes/No parameters to test.");
            VerifyType(initial, expected, expected);
            RunProbes(initial, expected, editable, mixed: true);

            foreach (var type in _spec.Types.Skip(1))
            {
                var target = SingleType(type);
                Dictionary<string, JArray> resolved;
                try { resolved = Expected(target); }
                catch (Exception e)
                {
                    _report.FlexSkipped.Add($"Type '{type.Name}': could not resolve its geometry. {e.Message}");
                    continue;
                }
                using (var group = new TransactionGroup(_doc, "FamilyForge temporary type test"))
                {
                    if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start the type test.");
                    try
                    {
                        if (!ActivateType(type.Name)) continue;
                        VerifyType(target, resolved, expected);
                        RunProbes(target, resolved, editable, mixed: true);
                    }
                    finally
                    {
                        if (group.RollBack() != TransactionStatus.RolledBack || _doc.FamilyManager.CurrentType?.Name != first.Name)
                            throw new InvalidOperationException("Revit could not restore the original family type after testing. The build cannot be saved safely.");
                    }
                }
            }
            _parts.AddReport(_report);
        }

        private FamilySpec SingleType(TypeSpec type)
        {
            var spec = _spec.Clone();
            spec.Types = new List<TypeSpec> { spec.Types.First(t => t.Name == type.Name) };
            return spec;
        }

        private bool ActivateType(string name)
        {
            var fm = _doc.FamilyManager;
            var type = fm.Types.Cast<FamilyType>().FirstOrDefault(t => t.Name == name);
            if (type == null)
            {
                _report.FlexFailures.Add($"Type '{name}': the size is missing from the built Revit family.");
                return false;
            }
            var diagnostics = new List<string>();
            bool activated = ExecuteChange("Check type " + name, () => fm.CurrentType = type, diagnostics);
            if (diagnostics.Count > 0) _report.FlexFailures.Add($"Type '{name}': {string.Join(" ", diagnostics)}");
            return activated;
        }

        private void RunProbes(FamilySpec initial, Dictionary<string, JArray> expected, List<ParamSpec> editable, bool mixed)
        {
            var extremes = new Dictionary<ParamSpec, double[]>();
            foreach (var parameter in editable)
            {
                var type = initial.Types[0];
                if (!FlexTestValues.TryValue(type, parameter, out double old)) continue;
                var candidates = FlexTestValues.Candidates(_spec, parameter, old).Where(v => Math.Abs(v - old) > 1e-6).ToList();
                if (candidates.Count == 0)
                    _report.FlexSkipped.Add($"{type.Name} / {parameter.Name}: no alternate size in the specified range.");
                var valid = new List<double>();
                foreach (double value in candidates)
                    if (RunProbe(initial, expected, new Dictionary<ParamSpec, double> { [parameter] = value })) valid.Add(value);
                if (mixed && valid.Count > 0)
                    extremes[parameter] = new[] { valid.Min(), valid.Max() }.Distinct().ToArray();
            }

            // Check mixed small/large dimensions and visibility at each declared type.
            var parameters = extremes.Keys.ToList();
            for (int i = 0; i < parameters.Count; i++)
                for (int j = i + 1; j < parameters.Count; j++)
                    foreach (double a in extremes[parameters[i]])
                        foreach (double b in extremes[parameters[j]])
                            RunProbe(initial, expected, new Dictionary<ParamSpec, double> { [parameters[i]] = a, [parameters[j]] = b });
            if (parameters.Count > 2)
            {
                RunProbe(initial, expected, extremes.ToDictionary(kv => kv.Key, kv => kv.Value.First()));
                RunProbe(initial, expected, extremes.ToDictionary(kv => kv.Key, kv => kv.Value.Last()));
            }
        }

        private bool RunProbe(FamilySpec initial, Dictionary<string, JArray> expected, Dictionary<ParamSpec, double> values)
        {
            var type = initial.Types[0];
            string label = type.Name + " / " + string.Join(", ", values.Select(kv =>
            {
                FlexTestValues.TryValue(type, kv.Key, out double old);
                return $"{kv.Key.Name} ({Format(kv.Key, old)} → {Format(kv.Key, kv.Value)})";
            }));
            var probe = initial.Clone();
            foreach (var kv in values) probe.Types[0].Values[kv.Key.Name] = FlexTestValues.Token(kv.Key, kv.Value);
            Dictionary<string, JArray> resolved;
            try
            {
                var validation = SpecValidator.Validate(probe);
                if (!validation.Ok)
                {
                    bool required = values.All(kv => FlexTestValues.TryValue(type, kv.Key, out double old) && FlexTestValues.Required(_spec, kv.Key, old, kv.Value));
                    (required ? _report.FlexFailures : _report.FlexSkipped).Add($"{label}: the spec rejects this size. {string.Join(" ", validation.Errors)}");
                    return false;
                }
                resolved = Expected(probe);
            }
            catch (Exception e)
            {
                _report.FlexSkipped.Add($"{label}: could not resolve the test size. {e.Message}");
                return false;
            }
            var changed = Changes(expected, resolved);
            Test(probe, values, label, expected, resolved);
            return changed.Count > 0;
        }

        private static Dictionary<string, JArray> Expected(FamilySpec spec)
        {
            var scene = PreviewScene.Build(spec)["scenes"][spec.Types[0].Name];
            var groups = ((JArray)scene["objects"]).GroupBy(o => (string)(o["nest"]?["id"] ?? o["sourceId"] ?? o["id"]), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new JArray(g), StringComparer.OrdinalIgnoreCase);
            groups[ConnectorsKey] = (JArray)scene["connectors"];
            groups[SymbolsKey] = (JArray)scene["symbols"];
            groups[FormulasKey] = new JArray(spec.Parameters.Where(p => FlexTestValues.IsDriven(spec, p) && scene["values"]?[p.Name] != null)
                .Select(p => new JObject { ["name"] = p.Name, ["value"] = scene["values"][p.Name] }));
            return groups;
        }

        private static IEnumerable<string> GeometryKeys(Dictionary<string, JArray> scene) =>
            scene.Where(kv => kv.Key != SymbolsKey && kv.Key != FormulasKey && kv.Value.Count > 0).Select(kv => kv.Key);

        private static JArray Items(Dictionary<string, JArray> scene, string key) => scene.TryGetValue(key, out var items) ? items : new JArray();

        private static Dictionary<string, JArray> Changes(Dictionary<string, JArray> from, Dictionary<string, JArray> to) =>
            from.Keys.Union(to.Keys, StringComparer.OrdinalIgnoreCase)
                .Where(key => !JToken.DeepEquals(Items(from, key), Items(to, key)))
                .ToDictionary(key => key, key => Items(to, key), StringComparer.OrdinalIgnoreCase);

        private void VerifyType(FamilySpec spec, Dictionary<string, JArray> expected, Dictionary<string, JArray> previous)
        {
            var failures = new List<string>();
            var unverified = new List<string>();
            int values = CheckValues(spec, failures);
            var keys = GeometryKeys(expected).Union(GeometryKeys(previous), StringComparer.OrdinalIgnoreCase).ToList();
            int checkedParts = CheckGeometry(spec, previous, expected, keys, failures, unverified);
            Report($"Type '{spec.Types[0].Name}'", failures, unverified, $"{checkedParts} parts or connectors and {values} parameter values checked in Revit.");
        }

        private void Test(FamilySpec probe, Dictionary<ParamSpec, double> values, string label, Dictionary<string, JArray> expected,
            Dictionary<string, JArray> resolved)
        {
            var fm = _doc.FamilyManager;
            var originals = new Dictionary<ParamSpec, double>();
            foreach (var p in values.Keys)
            {
                var fp = fm.get_Parameter(p.Name);
                if (fp == null || fp.IsReadOnly || !string.IsNullOrWhiteSpace(fp.Formula))
                {
                    _report.FlexFailures.Add($"{label}: driving parameter '{p.Name}' is missing or cannot be set in Revit.");
                    return;
                }
                originals[p] = Read(fm.CurrentType, fp, p);
            }
            string originalType = fm.CurrentType.Name;
            var keys = GeometryKeys(expected).Union(GeometryKeys(resolved), StringComparer.OrdinalIgnoreCase).ToList();
            var failures = new List<string>();
            var unverified = new List<string>();
            int checkedValues = 0;
            int checkedParts = 0;
            using (var group = new TransactionGroup(_doc, "FamilyForge temporary flex test"))
            {
                if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start the flex test.");
                try
                {
                    if (ExecuteChange("Test size", () =>
                    {
                        foreach (var kv in values) Set(fm, fm.get_Parameter(kv.Key.Name), kv.Key, kv.Value);
                    }, failures))
                    {
                        checkedValues = CheckValues(probe, failures);
                        checkedParts = CheckGeometry(probe, expected, resolved, keys, failures, unverified);
                    }
                }
                finally
                {
                    if (group.RollBack() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Revit could not restore the original family after a flex test. The build cannot be saved safely.");
                }
            }
            var restoredType = _doc.FamilyManager.CurrentType;
            if (restoredType?.Name != originalType) throw new InvalidOperationException("Revit could not restore the family type after its flex test.");
            foreach (var kv in originals)
            {
                var restoredParameter = _doc.FamilyManager.get_Parameter(kv.Key.Name);
                if (restoredParameter == null || (!double.IsNaN(kv.Value) && !CloseValue(Read(restoredType, restoredParameter, kv.Key), kv.Value)))
                    throw new InvalidOperationException($"Revit could not verify restoration of '{kv.Key.Name}' after its flex test. The build cannot be saved safely.");
            }
            Report(label, failures, unverified, $"{checkedParts} parts or connectors and {checkedValues} parameter values checked in Revit.");
        }

        private bool ExecuteChange(string name, Action change, List<string> failures)
        {
            using (var t = new Transaction(_doc, name))
            {
                if (t.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start the flex transaction.");
                var check = new StrictFailures();
                var options = t.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(check);
                options.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(options);
                try
                {
                    change();
                    if (t.Commit() != TransactionStatus.Committed)
                    {
                        failures.Add(check.Messages.Count == 0 ? "Revit rolled the parameter change back." : string.Join("; ", check.Messages));
                        return false;
                    }
                    foreach (var warning in check.Warnings.Distinct()) failures.Add("Revit warning during flex: " + warning);
                    return true;
                }
                catch (Exception e) { failures.Add(e.Message); return false; }
                finally { if (t.GetStatus() == TransactionStatus.Started) t.RollBack(); }
            }
        }

        private int CheckValues(FamilySpec spec, List<string> failures)
        {
            var type = spec.Types[0];
            var resolver = new SpecResolver(spec, type);
            var fm = _doc.FamilyManager;
            int checkedValues = 0;
            foreach (var parameter in spec.Parameters.Where(p => SpecResolver.IsNumericKind(p.Kind) || p.Kind == ParamKinds.YesNo))
            {
                bool driven = FlexTestValues.IsDriven(spec, parameter);
                double? wanted = driven || parameter.Kind != ParamKinds.YesNo ? resolver.Lookup(parameter.Name)
                    : FlexTestValues.TryValue(type, parameter, out double boolean) ? (double?)boolean : null;
                if (!wanted.HasValue) continue;
                checkedValues++;
                var fp = fm.get_Parameter(parameter.Name);
                if (fp == null || (driven && string.IsNullOrWhiteSpace(fp.Formula)))
                {
                    failures.Add($"{(driven ? "Formula for" : "Parameter")} '{parameter.Name}' is missing in Revit.");
                    continue;
                }
                try
                {
                    double got = Read(fm.CurrentType, fp, parameter);
                    double tolerance = parameter.Kind == ParamKinds.Length || parameter.Kind == ParamKinds.Angle ? 0.05 : 1e-5;
                    if (double.IsNaN(got) || Math.Abs(got - wanted.Value) > tolerance)
                        failures.Add($"'{parameter.Name}' expected {Format(parameter, wanted.Value)}, Revit has {Format(parameter, got)}.");
                }
                catch (Exception e) { failures.Add($"Could not read '{parameter.Name}': {e.Message}"); }
            }
            return checkedValues;
        }

        private int CheckGeometry(FamilySpec spec, Dictionary<string, JArray> previous, Dictionary<string, JArray> expected,
            List<string> keys, List<string> failures, List<string> unverified)
        {
            var parts = _parts.Resolve(spec);
            int count = parts.Values.Sum(group => group.Count);
            var allKeys = keys.Union(parts.Keys, StringComparer.OrdinalIgnoreCase)
                .Union(_forms.Keys, StringComparer.OrdinalIgnoreCase).Union(_nested.Keys, StringComparer.OrdinalIgnoreCase).Union(_arrays.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string key in allKeys)
            {
                if (key == ConnectorsKey)
                {
                    var wanted = Items(expected, key);
                    count += wanted.Count;
                    try
                    {
                        var actual = new FilteredElementCollector(_doc).OfClass(typeof(ConnectorElement)).Cast<ConnectorElement>().Select(MeasureConnector).ToList();
                        if (ConnectorMismatch(wanted, actual, out var mismatch)) failures.Add("MEP connectors: " + mismatch);
                    }
                    catch (Exception e) { unverified.Add("MEP connectors (" + e.Message + ")"); }
                }
                else
                {
                    var expectedParts = parts.TryGetValue(key, out var group) ? group : new List<NativePartChecker.Part>();
                    _parts.Check(key, expectedParts, NativeElements(key), Items(previous, key), Items(expected, key), failures, unverified);
                }
            }
            return count + CheckSymbols(spec, Items(previous, SymbolsKey), Items(expected, SymbolsKey), failures, unverified);
        }

        private int CheckSymbols(FamilySpec spec, JArray previous, JArray expected, List<string> failures, List<string> unverified)
        {
            var type = spec.Types[0];
            var symbols = FamilyForge.Core.Spec.Visibility.ResolveAll(spec, new SpecResolver(spec, type));
            bool twoD = TwoD.Is2D(spec);
            double xShift = twoD || _symbolComponent ? 0 : _origin[0];
            double yShift = twoD || _symbolComponent ? 0 : _origin[1];
            for (int i = 0; i < symbols.Count; i++)
            {
                var symbol = symbols[i];
                string id = "symbol '" + (symbol.Id ?? (i + 1).ToString()) + "'";
                bool changed = !JToken.DeepEquals(i < previous.Count ? previous[i] : null, i < expected.Count ? expected[i] : null);
                if (_symbolComponent && !_symbolSnapshots.ContainsKey(i))
                {
                    bool fixedAtDefault = JToken.DeepEquals(i < _firstSymbols.Count ? _firstSymbols[i] : null, i < expected.Count ? expected[i] : null);
                    if (!fixedAtDefault) failures.Add($"{id} expects a different size or visibility, but its nested plan symbol was built at the default size.");
                    else unverified.Add(id + " (nested plan symbol geometry could not be read)");
                    _parts.RecordSymbol(id, changed, fixedAtDefault ? (bool?)null : false);
                    continue;
                }
                try
                {
                    NativeSymbolMeasurement measurement;
                    if (_symbolComponent) measurement = _symbolSnapshots[i];
                    else measurement = NativeSymbolMeasurement.Read(_doc, _symbolElements.TryGetValue(i, out var ids) ? ids : new List<ElementId>());
                    if (!measurement.Present)
                    {
                        failures.Add($"{id} is missing from the built Revit family.");
                        _parts.RecordSymbol(id, changed, false);
                        continue;
                    }
                    bool visible = FamilyForge.Core.Spec.Visibility.IsOn(spec, type, symbol.Visible);
                    bool correct = measurement.Matches(symbol, twoD || _symbolComponent, xShift, yShift, _shortTolerance, visible);
                    if (!correct) failures.Add($"{id} has incorrect native geometry, text or visibility at this size.");
                    _parts.RecordSymbol(id, changed, correct);
                }
                catch (Exception e)
                {
                    unverified.Add($"{id} ({e.Message})");
                    _parts.RecordSymbol(id, changed, null);
                }
            }
            return symbols.Count;
        }

        private void Report(string label, List<string> failures, List<string> unverified, string passed)
        {
            if (failures.Count > 0)
                _report.FlexFailures.Add($"{label}: {string.Join(" ", failures)}" + (unverified.Count == 0 ? "" : $" Could not verify {string.Join(", ", unverified)}."));
            else if (unverified.Count > 0) _report.FlexSkipped.Add($"{label}: could not verify {string.Join(", ", unverified)}.");
            else _report.FlexPassed.Add($"{label}: {passed}");
        }

        private static bool CloseValue(double actual, double expected) => Math.Abs(actual - expected) <= Math.Max(1e-5, Math.Abs(expected) * 1e-6);

        private static double Read(FamilyType type, FamilyParameter fp, ParamSpec p)
        {
            switch (p.Kind)
            {
                case ParamKinds.Length: return U.ToMm(type.AsDouble(fp) ?? double.NaN);
                case ParamKinds.Angle: return (type.AsDouble(fp) ?? double.NaN) * 180 / Math.PI;
                case ParamKinds.YesNo:
                case ParamKinds.Integer: return type.AsInteger(fp) ?? int.MinValue;
                default: return type.AsDouble(fp) ?? double.NaN;
            }
        }

        private static void Set(FamilyManager fm, FamilyParameter fp, ParamSpec p, double value)
        {
            switch (p.Kind)
            {
                case ParamKinds.Length: fm.Set(fp, U.Mm(value)); break;
                case ParamKinds.Angle: fm.Set(fp, U.Deg(value)); break;
                case ParamKinds.Integer:
                case ParamKinds.YesNo: fm.Set(fp, (int)Math.Round(value)); break;
                default: fm.Set(fp, value); break;
            }
        }

        private static string Format(ParamSpec p, double value) => p.Kind == ParamKinds.YesNo ? (value == 0 ? "No" : "Yes")
            : value.ToString("0.###") + (p.Kind == ParamKinds.Length ? " mm" : p.Kind == ParamKinds.Angle ? "°" : "");

        private List<Element> NativeElements(string key)
        {
            var elements = new Dictionary<ElementId, Element>();
            var visited = new HashSet<ElementId>();
            void Add(ElementId id)
            {
                if (!visited.Add(id)) return;
                var element = _doc.GetElement(id);
                if (element is BaseArray array)
                {
                    foreach (var member in array.GetOriginalMemberIds().Concat(array.GetCopiedMemberIds())) Add(member);
                }
                else if (element is Group group)
                {
                    foreach (var member in group.GetMemberIds()) Add(member);
                }
                else if (element is GenericForm || element is FamilyInstance)
                {
                    // Fixed count alternatives intentionally remain in the family. The actual Visible parameter
                    // determines which members count as native geometry for this probe.
                    if (_radialPatternGroups.Contains(key) && element is FamilyInstance &&
                        element.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM)?.AsInteger() == 0) return;
                    elements[id] = element;
                }
            }
            if (_arrays.TryGetValue(key, out var arrayId) && _doc.GetElement(arrayId) is BaseArray) Add(arrayId);
            else if (_forms.TryGetValue(key, out var forms)) foreach (var id in forms) Add(id);
            if (_nested.TryGetValue(key, out var placements)) foreach (var id in placements) Add(id);
            return elements.Values.ToList();
        }

        private static double[] MeasureConnector(ConnectorElement connector)
        {
            var axis = connector.CoordinateSystem.BasisZ;
            return new[] { U.ToMm(connector.Origin.X), U.ToMm(connector.Origin.Y), U.ToMm(connector.Origin.Z), axis.X * 100, axis.Y * 100, axis.Z * 100 }
                .Concat(new[] { BuiltInParameter.CONNECTOR_DIAMETER, BuiltInParameter.CONNECTOR_WIDTH, BuiltInParameter.CONNECTOR_HEIGHT, BuiltInParameter.CONNECTOR_ANGLE }
                    .Select(bip => { var param = connector.get_Parameter(bip); return param == null ? 0 : bip == BuiltInParameter.CONNECTOR_ANGLE ? param.AsDouble() * 180 / Math.PI : U.ToMm(param.AsDouble()); })).ToArray();
        }

        private static bool SizeClose(double actual, double expected) => Math.Abs(actual - expected) <= Math.Max(0.5, Math.Abs(expected) * 0.01);

        private bool ConnectorMismatch(JArray expected, List<double[]> actual, out string mismatch)
        {
            mismatch = null;
            if (expected.Count != actual.Count)
            {
                mismatch = $"expected {expected.Count} connectors, Revit has {actual.Count}.";
                return true;
            }
            var remaining = actual.ToList();
            foreach (var connector in expected)
            {
                bool rectangular = connector["width"] != null;
                double diameter = (double?)connector["diameter"] ?? 0;
                double width = (double?)connector["width"] ?? 0, height = (double?)connector["height"] ?? 0;
                double? angle = (double?)connector["angle"];
                var position = Enumerable.Range(0, 3).Select(i => (double)connector["at"][i] + _origin[i]).ToArray();
                var direction = ((JArray)connector["dir"]).Select(v => (double)v).ToArray();
                double Distance(double[] m) => Math.Sqrt(position.Select((v, i) => Math.Pow(v - m[i], 2)).Sum());
                bool Matches(double[] m) => Distance(m) <= 0.5 && direction.Select((v, i) => v * m[i + 3] / 100).Sum() >= 0.999
                    && (rectangular ? SizeClose(m[7], width) && SizeClose(m[8], height) : diameter == 0 || SizeClose(m[6], diameter))
                    && (!angle.HasValue || Math.Abs(m[9] - angle.Value) <= 0.5);
                int match = remaining.FindIndex(Matches);
                if (match < 0)
                {
                    string size = rectangular ? $", {width:0.##} × {height:0.##} mm" : diameter > 0 ? $", Ø{diameter:0.##} mm" : "";
                    var nearest = remaining.OrderBy(Distance).FirstOrDefault();
                    string native = nearest == null ? "no matching connector" : $"closest Revit connector at ({string.Join(", ", nearest.Take(3).Select(v => v.ToString("0.##")))}) mm, Ø{nearest[6]:0.##} mm, width {nearest[7]:0.##} mm, height {nearest[8]:0.##} mm, angle {nearest[9]:0.##}°";
                    mismatch = $"connector '{(string)connector["id"] ?? (string)connector["label"] ?? "size"}' expects ({string.Join(", ", position.Select(v => v.ToString("0.##")))}) mm{size}" + (angle.HasValue ? $", angle {angle.Value:0.##}°" : "") + $" with the specified direction; {native}.";
                    return true;
                }
                remaining.RemoveAt(match);
            }
            return false;
        }

        private sealed class StrictFailures : IFailuresPreprocessor
        {
            public List<string> Messages { get; } = new List<string>();
            public List<string> Warnings { get; } = new List<string>();
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (var failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning)
                    {
                        Warnings.Add(failure.GetDescriptionText());
                        accessor.DeleteWarning(failure);
                    }
                    else Messages.Add(failure.GetDescriptionText());
                }
                return Messages.Count > 0 ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }
    }
}

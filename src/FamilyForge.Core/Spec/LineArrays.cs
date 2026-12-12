using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// Build-time change for Parametric families, any category: a repeated box whose count comes from a parameter is
    /// built the way such families are made by hand, in three families:
    /// <list type="number">
    /// <item>Item family: one copy (plain Generic Model), its sizes, angle and material as instance parameters.</item>
    /// <item>Array family: the item nested half a spacing from its start and arrayed; Count = round(Length / Spacing).</item>
    /// <item>Host: two driven planes ("Blade Start", "Blade End") the array follows, so the number of copies follows the host.</item>
    /// </list>
    /// The array family comes in two forms. Line based (Generic Model line based), when a face of another solid can host
    /// its line: Revit's API places line-based families only on faces, never on reference planes or levels. Its line
    /// ends are locked to the two planes. Otherwise, and as the fallback when the line-based one can't be placed, a
    /// Generic Model with a Length parameter between its start and end planes: the host drives Length and locks the start.
    /// Either way the array's groups stay inside the array family, so the host is never blocked by group edit mode.
    /// The preview keeps the original spec.
    /// </summary>
    public static class LineArrays
    {
        public const string Category = "Generic Models (line based)";
        public const string Spacing = "Spacing", Count = "Count", Length = "Length";

        public static FamilySpec Prepare(FamilySpec input, out List<string> made)
        {
            made = new List<string>();
            if (input.Mode != SpecModes.Parametric || TwoD.Is2D(input) || IsArrayFamily(input)) return input;
            var candidates = input.Solids.Where(s => s.Repeat != null && !s.Repeat.IsCircular && s.Kind == SolidKinds.Box && !s.IsVoid && !IsNumber(s.Repeat.Count)).ToList();
            if (candidates.Count == 0) return input;
            var spec = input.Clone();
            var res = new SpecResolver(spec, spec.Types.FirstOrDefault());
            foreach (var orig in candidates)
            {
                var s = spec.Solids.First(x => x.Id == orig.Id);
                if (TryConvert(spec, res, s)) made.Add(s.Id);
            }
            return made.Count == 0 ? input : spec;
        }

        /// <summary>A generated array family (either form): it holds the item it arrays.</summary>
        public static bool IsArrayFamily(FamilySpec s) =>
            s.Category == Category || (s.Nested?.Count == 1 && s.Solids.Count == 0 && s.Parameters.Any(p => p.Name == Count) && s.Parameters.Any(p => p.Name == Spacing));

        private sealed class Plan
        {
            public SolidSpec S; public ResolvedSolid R; public int J, K, N; public double Step;
            public string Title, PThk, PLen, PWid, PAng, PMat, SpacingText, CountText, StartName, EndName, PSpan;
            public double StartAt, Span; public int Anchor; public MaterialSpec Mat; public string HostMatParam;
            public Dictionary<string, JToken> Values;
        }

        private static bool TryConvert(FamilySpec spec, SpecResolver res, SolidSpec s)
        {
            var p = new Plan { S = s };
            double[] step;
            try { p.R = res.Resolve(s); step = (s.Repeat.Step ?? new List<JToken>()).Take(3).Select(t => res.Eval(t, false)).ToArray(); }
            catch { return false; }
            if (step.Length != 3) return false;
            var moving = Enumerable.Range(0, 3).Where(i => Math.Abs(step[i]) > 1e-9).ToList();
            if (moving.Count != 1 || step[moving[0]] <= 0) return false;              // one axis, the positive way
            p.J = moving[0]; p.Step = step[p.J];
            p.K = Enumerable.Range(0, 3).Where(i => i != p.J).OrderByDescending(i => p.R.Size[i]).First(); // item length
            p.N = 3 - p.J - p.K;
            if (s.Rotate != null && SpecResolver.AxisIndex(s.Rotate.Axis ?? "z") != p.K) return false;  // only turning about its length
            if (p.R.Size.Any(v => v < SpecValidator.MinSize)) return false;

            p.Title = Title(s.Id);
            p.PLen = $"{p.Title} Length"; p.PWid = $"{p.Title} Width"; p.PThk = $"{p.Title} Thickness";
            p.PAng = $"{p.Title} Angle"; p.PMat = $"{p.Title} Material";
            var bounds = new[] { s.X, s.Y, s.Z };
            p.SpacingText = Expand(spec, s.Repeat.Step[p.J]);
            p.CountText = Expand(spec, s.Repeat.Count);
            p.Anchor = IsNumber(bounds[p.K][0]) ? 0 : IsNumber(bounds[p.K][1]) ? 1 : -1;
            p.Mat = spec.Materials.FirstOrDefault(mt => mt.Name == s.Material);
            p.HostMatParam = p.Mat?.Param;

            // ---- host planes and parameters: the array runs from Start to End along j
            string axis = "xyz"[p.J].ToString();
            p.PSpan = $"{p.Title} Span";
            string pStart = $"{p.Title} Start";
            string start = $"(({Expand(spec, bounds[p.J][0])}) + ({Expand(spec, bounds[p.J][1])})) / 2 - ({p.SpacingText}) / 2";
            p.StartAt = res.Eval(start, false);
            p.Span = Round(res.Eval(p.CountText, false) * p.Step);
            var refs = spec.Planes.Where(x => x.Axis == axis).Select(x => (name: x.Name, at: SafeOffset(res, x.Name)))
                .Concat(new[] { (name: CenterPlane(p.J), at: 0.0) })
                .Where(x => !double.IsNaN(x.at)).ToList();
            var below = refs.Where(x => x.at <= p.StartAt - 0.5).OrderByDescending(x => x.at).FirstOrDefault();
            var above = refs.Where(x => x.at >= p.StartAt + 0.5).OrderBy(x => x.at).FirstOrDefault();
            if (below.name == null && above.name == null) return false;
            if (Uses(spec, pStart) || Uses(spec, p.PSpan)) return false;
            p.StartName = Unique(spec.Planes.Select(x => x.Name), pStart);
            p.EndName = Unique(spec.Planes.Select(x => x.Name), $"{p.Title} End");
            string refOffset(string name) => BuiltInPlanes.TryGet(name, out _) ? "0" : Expand(spec, spec.Planes.First(x => x.Name == name).Offset);

            p.Values = new Dictionary<string, JToken>
            {
                [p.PThk] = Diff(spec, bounds[p.J]),
                [p.PLen] = Diff(spec, bounds[p.K]),
                [p.PWid] = Diff(spec, bounds[p.N]),
            };
            if (s.Rotate != null)
            {
                // A plain number becomes an angle parameter on the host, so the turn can be changed in the family editor.
                JToken turn = s.Rotate.Angle;
                if (Angles.IsPlainNumber(turn))
                {
                    string angName = Unique(spec.Parameters.Select(x => x.Name), p.PAng);
                    spec.Parameters.Add(new ParamSpec { Name = angName, Kind = ParamKinds.Angle, Value = new JValue(Angles.NumberOf(turn)) });
                    turn = angName;
                }
                p.Values[p.PAng] = turn;
            }
            if (p.Mat != null && p.HostMatParam != null) p.Values[p.PMat] = p.HostMatParam;

            var face = FindFace(spec, s, p);
            var point = PointRoute(p);
            NestedSpec primary = point;
            if (face != null)
            {
                primary = LineRoute(p, face.Value.solid, face.Value.side, face.Value.at, face.Value.lineK);
                primary.Fallback = point;
            }

            spec.Parameters.Add(new ParamSpec
            {
                Name = pStart, Kind = ParamKinds.Length,
                Formula = below.name != null ? $"({start}) - ({refOffset(below.name)})" : $"({refOffset(above.name)}) - ({start})",
            });
            spec.Parameters.Add(new ParamSpec { Name = p.PSpan, Kind = ParamKinds.Length, Formula = $"({p.CountText}) * ({p.SpacingText})" });
            spec.Planes.Add(new PlaneSpec { Name = p.StartName, Axis = axis, Offset = start });
            spec.Planes.Add(new PlaneSpec { Name = p.EndName, Axis = axis, Offset = $"{start} + ({p.CountText}) * ({p.SpacingText})" });
            spec.Dimensions.Add(below.name != null
                ? new DimSpec { From = below.name, To = p.StartName, Param = pStart }
                : new DimSpec { From = p.StartName, To = above.name, Param = pStart });
            spec.Dimensions.Add(new DimSpec { From = p.StartName, To = p.EndName, Param = p.PSpan });
            spec.Nested = spec.Nested ?? new List<NestedSpec>();
            spec.Nested.Add(primary);
            spec.Solids.Remove(s);
            return true;
        }

        /// <summary>
        /// Generic Model array: axes as the host's; Start (Left/Front/Bottom) at 0 and End at Length on the array axis.
        /// The host drives Length with the span and locks the Start plane to its own start plane.
        /// </summary>
        private static NestedSpec PointRoute(Plan p)
        {
            var r = p.R;
            double lineK = p.Anchor == 0 ? r.Min[p.K] : p.Anchor == 1 ? r.Max[p.K] : (r.Min[p.K] + r.Max[p.K]) / 2;
            string[] lo = { "Left", "Front", "Bottom" }, hi = { "Right", "Back", "Top" };
            string ax = "xyz"[p.J].ToString();
            var item = Item(p, "xyz"[p.J], "xyz"[p.K], "xyz"[p.N], LenOffsets(p, lineK), 0, centredWidth: true);
            var array = ArrayFamily(p, item, "Generic Models", new List<JToken> { 0, 0, 0 }, ax);
            array.Parameters.Single(x => x.Name == Length).Value = p.Span;
            array.Planes = new List<PlaneSpec>
            {
                new PlaneSpec { Name = lo[p.J], Axis = ax, Offset = 0 },
                new PlaneSpec { Name = hi[p.J], Axis = ax, Offset = Length },
            };
            array.Dimensions = new List<DimSpec> { new DimSpec { From = lo[p.J], To = hi[p.J], Param = Length } };
            var at = new double[3];
            at[p.J] = p.StartAt; at[p.K] = lineK; at[p.N] = (r.Min[p.N] + r.Max[p.N]) / 2;
            var values = new Dictionary<string, JToken>(p.Values) { [Length] = p.PSpan };
            return new NestedSpec
            {
                Id = p.S.Id, Spec = array, Values = values,
                Placements = new List<PlacementSpec> { new PlacementSpec { At = at.Select(v => (JToken)Round(v)).ToList(), From = p.StartName } },
            };
        }

        /// <summary>
        /// Line-based array hosted on a face of another solid: local X runs along the line (host j), +Y up the item's
        /// length (host +k; the line is drawn the other way if Revit faces it wrong), +Z out of the host face.
        /// </summary>
        private static NestedSpec LineRoute(Plan p, string solid, string side, double faceAt, double lineK)
        {
            var r = p.R;
            int outward = side[0] == '-' ? -1 : 1;
            double widCentre = ((r.Min[p.N] + r.Max[p.N]) / 2 - faceAt) * outward;   // item centre off the face, along its normal
            var item = Item(p, 'x', 'y', 'z', LenOffsets(p, lineK), widCentre, centredWidth: Math.Abs(widCentre) < 1e-9);
            var array = ArrayFamily(p, item, Category, new List<JToken> { 0, 0, 0 }, "x");
            array.Parameters.Single(x => x.Name == Length).Value = p.Span;
            var at = new double[3];
            at[p.J] = p.StartAt; at[p.K] = lineK; at[p.N] = faceAt;
            return new NestedSpec
            {
                Id = p.S.Id, Spec = array, Values = new Dictionary<string, JToken>(p.Values),
                Placements = new List<PlacementSpec>
                {
                    new PlacementSpec
                    {
                        At = at.Select(v => (JToken)Round(v)).ToList(),
                        Along = "xyz"[p.J].ToString(), Normal = "xyz"[p.N].ToString(), Length = p.Span,
                        From = p.StartName, To = p.EndName, Facing = "+" + "xyz"[p.K], OnFace = solid, FaceSide = side,
                    },
                },
            };
        }

        /// <summary>The item's extent along its length, from the array's origin: one end fixed, the other a parameter away.</summary>
        private static (JToken lo, JToken hi, bool anchored, double mid) LenOffsets(Plan p, double lineK)
        {
            var r = p.R;
            double c = Round((r.Min[p.K] + r.Max[p.K]) / 2 - lineK);
            if (p.Anchor == 0) { double a = Round(r.Min[p.K] - lineK); return (a, Plus(a, p.PLen), true, c); }
            if (p.Anchor == 1) { double b = Round(r.Max[p.K] - lineK); return (Plus(b, "-" + p.PLen), b, true, c); }
            return (Plus(c, $"-{p.PLen}/2"), Plus(c, $"{p.PLen}/2"), false, c);
        }

        private static JToken Plus(double a, string term)
        {
            if (Math.Abs(a) < 1e-9) return term;
            string sign = term.StartsWith("-") ? " - " : " + ";
            return $"{Convert.ToString(a, CultureInfo.InvariantCulture)}{sign}{term.TrimStart('-')}";
        }

        private static FamilySpec Item(Plan p, char thkAxis, char lenAxis, char widAxis, (JToken lo, JToken hi, bool anchored, double mid) len, double widCentre, bool centredWidth)
        {
            var r = p.R;
            string T(char a, string end) => $"Item {end}{char.ToUpperInvariant(a)}";
            string c(double v) => Convert.ToString(Round(v), CultureInfo.InvariantCulture);
            var item = new FamilySpec
            {
                Name = p.Title, Category = "Generic Models", Mode = SpecModes.Parametric,
                Parameters = new List<ParamSpec>
                {
                    new ParamSpec { Name = p.PThk, Kind = ParamKinds.Length, Value = Round(r.Size[p.J]) },
                    new ParamSpec { Name = p.PLen, Kind = ParamKinds.Length, Value = Round(r.Size[p.K]) },
                    new ParamSpec { Name = p.PWid, Kind = ParamKinds.Length, Value = Round(r.Size[p.N]) },
                },
                Planes = new List<PlaneSpec>
                {
                    new PlaneSpec { Name = T(thkAxis, "-"), Axis = thkAxis.ToString(), Offset = $"-{p.PThk}/2" },
                    new PlaneSpec { Name = T(thkAxis, "+"), Axis = thkAxis.ToString(), Offset = $"{p.PThk}/2" },
                    new PlaneSpec { Name = T(lenAxis, "-"), Axis = lenAxis.ToString(), Offset = len.lo },
                    new PlaneSpec { Name = T(lenAxis, "+"), Axis = lenAxis.ToString(), Offset = len.hi },
                    new PlaneSpec { Name = T(widAxis, "-"), Axis = widAxis.ToString(), Offset = centredWidth ? (JToken)$"-{p.PWid}/2" : $"{c(widCentre)} - {p.PWid}/2" },
                    new PlaneSpec { Name = T(widAxis, "+"), Axis = widAxis.ToString(), Offset = centredWidth ? (JToken)$"{p.PWid}/2" : $"{c(widCentre)} + {p.PWid}/2" },
                },
                Dimensions = new List<DimSpec>
                {
                    new DimSpec { From = T(thkAxis, "-"), To = T(thkAxis, "+"), Param = p.PThk },
                    new DimSpec { From = T(lenAxis, "-"), To = T(lenAxis, "+"), Param = p.PLen },
                    new DimSpec { From = T(widAxis, "-"), To = T(widAxis, "+"), Param = p.PWid },
                },
                Equalities = new List<List<string>> { new List<string> { T(thkAxis, "-"), CenterPlane(Idx(thkAxis)), T(thkAxis, "+") } },
                Solids = new List<SolidSpec>(),
                Types = new List<TypeSpec> { new TypeSpec { Name = p.Title, Values = new Dictionary<string, JToken>() } },
            };
            var bound = new Dictionary<char, List<JToken>>
            {
                [thkAxis] = new List<JToken> { T(thkAxis, "-"), T(thkAxis, "+") },
                [lenAxis] = new List<JToken> { T(lenAxis, "-"), T(lenAxis, "+") },
                [widAxis] = new List<JToken> { T(widAxis, "-"), T(widAxis, "+") },
            };
            if (centredWidth) item.Equalities.Add(new List<string> { T(widAxis, "-"), CenterPlane(Idx(widAxis)), T(widAxis, "+") });
            else
            {
                // An unmoving mid plane keeps the width centred where the item sits off the host face.
                item.Planes.Add(new PlaneSpec { Name = T(widAxis, "Mid "), Axis = widAxis.ToString(), Offset = Round(widCentre) });
                item.Equalities.Add(new List<string> { T(widAxis, "-"), T(widAxis, "Mid "), T(widAxis, "+") });
            }
            if (!len.anchored)
            {
                item.Planes.Add(new PlaneSpec { Name = T(lenAxis, "Mid "), Axis = lenAxis.ToString(), Offset = len.mid });
                item.Equalities.Add(new List<string> { T(lenAxis, "-"), T(lenAxis, "Mid "), T(lenAxis, "+") });
            }
            var box = new SolidSpec
            {
                Id = p.S.Id, Kind = SolidKinds.Box, Material = p.S.Material, Detail = p.S.Detail, Views = p.S.Views, Subcategory = p.S.Subcategory,
                X = bound['x'], Y = bound['y'], Z = bound['z'],
            };
            if (p.S.Rotate != null)
            {
                item.Parameters.Add(new ParamSpec { Name = p.PAng, Kind = ParamKinds.Angle, Value = Round(r.RotDeg) });
                var about = new List<JToken> { 0, 0, 0 };
                about[Idx(widAxis)] = centredWidth ? 0 : Round(widCentre);
                box.Rotate = new RotateSpec { Axis = lenAxis.ToString(), About = about, Angle = p.PAng };
            }
            item.Solids.Add(box);
            if (p.Mat != null)
            {
                item.Materials.Add(new MaterialSpec { Name = p.Mat.Name, Color = p.Mat.Color, Transparency = p.Mat.Transparency, Param = p.HostMatParam != null ? p.PMat : null });
                if (p.HostMatParam != null) item.Parameters.Add(new ParamSpec { Name = p.PMat, Kind = ParamKinds.Material, Value = p.Mat.Name });
            }
            return item;
        }

        /// <summary>The array family around the item: Length, Spacing, Count = round(Length / Spacing), the item's parameters passed through.</summary>
        private static FamilySpec ArrayFamily(Plan p, FamilySpec item, string category, List<JToken> origin, string axis)
        {
            int a = Idx(axis[0]);
            var at = new List<JToken>(origin); at[a] = $"{Spacing}/2";
            var step = new List<JToken> { 0, 0, 0 }; step[a] = Spacing;
            var array = new FamilySpec
            {
                Name = $"{p.Title} Array", Category = category, Mode = SpecModes.Parametric,
                Parameters = new List<ParamSpec>
                {
                    new ParamSpec { Name = Length, Kind = ParamKinds.Length, Value = p.Span },
                    new ParamSpec { Name = Spacing, Kind = ParamKinds.Length, Value = Round(p.Step) },
                    new ParamSpec { Name = Count, Kind = ParamKinds.Integer, Formula = $"round({Length} / {Spacing})" },
                },
                Solids = new List<SolidSpec>(),
                Types = new List<TypeSpec> { new TypeSpec { Name = $"{p.Title} Array", Values = new Dictionary<string, JToken>() } },
            };
            foreach (var q in item.Parameters) array.Parameters.Add(new ParamSpec { Name = q.Name, Kind = q.Kind, Value = q.Value });
            if (p.Mat != null) array.Materials.Add(new MaterialSpec { Name = p.Mat.Name, Color = p.Mat.Color, Transparency = p.Mat.Transparency });
            array.Nested = new List<NestedSpec>
            {
                new NestedSpec
                {
                    Id = p.S.Id, Spec = item,
                    Values = item.Parameters.ToDictionary(x => x.Name, x => (JToken)x.Name),
                    Placements = new List<PlacementSpec> { new PlacementSpec { At = at, Repeat = new RepeatSpec { Count = Count, Step = step } } },
                },
            };
            return array;
        }

        /// <summary>
        /// A face of another box that can host the line for every type: perpendicular to the item's width axis, at a
        /// fixed position, covering the whole line along the array and a fixed strip across it.
        /// </summary>
        private static (string solid, string side, double at, double lineK)? FindFace(FamilySpec spec, SolidSpec item, Plan p)
        {
            var types = spec.Types.Count > 0 ? spec.Types : new List<TypeSpec> { null };
            var best = ((string solid, string side, double at, double lineK)?)null;
            double bestGap = double.MaxValue;
            double centre = (p.R.Min[p.N] + p.R.Max[p.N]) / 2;
            foreach (var host in spec.Solids.Where(x => x != item && x.Kind == SolidKinds.Box && !x.IsVoid && x.Rotate == null && x.Repeat == null))
            {
                foreach (int sideSign in new[] { -1, 1 })
                {
                    double? at0 = null, kLo = double.MinValue, kHi = double.MaxValue;
                    bool ok = true;
                    foreach (var t in types)
                    {
                        try
                        {
                            var res = new SpecResolver(spec, t);
                            var h = res.Resolve(host);
                            var it = res.Resolve(item);
                            double count = res.Eval(p.CountText, false), sp = res.Eval(p.SpacingText, false);
                            double start = (it.Min[p.J] + it.Max[p.J]) / 2 - sp / 2, end = start + count * sp;
                            double at = sideSign < 0 ? h.Min[p.N] : h.Max[p.N];
                            if (at0 == null) at0 = at;
                            if (Math.Abs(at - at0.Value) > 0.01 || h.Min[p.J] > start + 0.01 || h.Max[p.J] < end - 0.01) { ok = false; break; }
                            kLo = Math.Max(kLo.Value, h.Min[p.K]); kHi = Math.Min(kHi.Value, h.Max[p.K]);
                        }
                        catch (FormatException) { ok = false; break; }
                    }
                    if (!ok || at0 == null || kHi - kLo < 2) continue;
                    double gap = Math.Abs(at0.Value - centre);
                    if (gap < bestGap) { bestGap = gap; best = (host.Id, (sideSign < 0 ? "-" : "+") + "xyz"[p.N], at0.Value, Round((kLo.Value + kHi.Value) / 2)); }
                }
            }
            return best;
        }

        private static string CenterPlane(int axis) => axis == 0 ? BuiltInPlanes.CenterLR : axis == 1 ? BuiltInPlanes.CenterFB : BuiltInPlanes.RefLevel;
        private static int Idx(char a) => a == 'x' ? 0 : a == 'y' ? 1 : 2;

        private static double SafeOffset(SpecResolver res, string plane) { try { return res.PlaneOffset(plane); } catch { return double.NaN; } }

        private static bool Uses(FamilySpec spec, string name) => spec.Parameters.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        private static string Unique(IEnumerable<string> taken, string name)
        {
            var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            string n = name; int i = 2;
            while (set.Contains(n)) n = $"{name} {i++}";
            return n;
        }

        /// <summary>"blade" → "Blade", "fin_left-2" → "Fin Left 2".</summary>
        public static string Title(string id)
        {
            var words = (id ?? "Item").Replace('-', ' ').Replace('_', ' ').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? "Item" : string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        }

        /// <summary>A bound as an expression of parameters: plane names become their offsets.</summary>
        private static string Expand(FamilySpec spec, JToken t, int depth = 0)
        {
            if (t == null) return "0";
            if (t.Type != JTokenType.String) return Convert.ToString(t.Value<double>(), CultureInfo.InvariantCulture);
            string s = ((string)t).Trim();
            if (BuiltInPlanes.TryGet(s, out _)) return "0";
            var plane = spec.Planes.FirstOrDefault(p => string.Equals(p.Name, s, StringComparison.OrdinalIgnoreCase));
            if (plane != null && depth < 4) return $"({Expand(spec, plane.Offset, depth + 1)})";
            return s;
        }

        /// <summary>hi - lo, as a number when both are numbers.</summary>
        private static JToken Diff(FamilySpec spec, List<JToken> b)
        {
            if (IsNumber(b[0]) && IsNumber(b[1])) return Round(Num(b[1]) - Num(b[0]));
            return $"({Expand(spec, b[1])}) - ({Expand(spec, b[0])})";
        }

        private static double Num(JToken t) => t.Type == JTokenType.String ? double.Parse((string)t, CultureInfo.InvariantCulture) : t.Value<double>();
        private static double Round(double v) => Math.Round(v, 3);

        private static bool IsNumber(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float ||
            (t.Type == JTokenType.String && double.TryParse((string)t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)));
    }
}

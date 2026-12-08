using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>
    /// Deeply analyses an open Revit family (.rfa) for "Edit existing .rfa":
    /// 1) A comprehensive text report (with Revit #elementIds) of all geometry, parameters, constraints and behaviour for the AI,
    /// 2) A structured JSON summary for the UI's Family Analysis panel, and
    /// 3) A skeleton FamilySpec (parameters, materials, planes, types) so edits merge and validate cleanly.
    /// </summary>
    public static class FamilyReader
    {
        public sealed class Result
        {
            public string Title, Path, Category;
            public string Summary;
            public FamilySpec Skeleton;
            public JObject Details;
        }

        public static Result Read(Document doc)
        {
            if (doc == null || !doc.IsFamilyDocument)
                throw new InvalidOperationException("Open the family (.rfa) in Revit first, and make it the active window.");

            var fm = doc.FamilyManager;
            var owner = doc.OwnerFamily;
            var sk = new FamilySpec
            {
                Name = doc.Title.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase) ? doc.Title.Substring(0, doc.Title.Length - 4) : doc.Title,
                Category = owner?.FamilyCategory?.Name ?? "Generic Models",
                EditExisting = true,
            };
            var sb = new StringBuilder();
            sb.AppendLine($"Family: {sk.Name}");
            sb.AppendLine($"Category: {sk.Category}");

            // ---- 1. Family-level behaviour & subcategories
            var behaviorTags = new List<string>();
            if (owner != null)
            {
                if (BoolParam(owner, BuiltInParameter.FAMILY_WORK_PLANE_BASED)) behaviorTags.Add("Work-plane based");
                if (BoolParam(owner, BuiltInParameter.FAMILY_ALWAYS_VERTICAL)) behaviorTags.Add("Always vertical");
                if (BoolParam(owner, BuiltInParameter.FAMILY_SHARED)) behaviorTags.Add("Shared family");
                if (BoolParam(owner, BuiltInParameter.ROOM_CALCULATION_POINT)) behaviorTags.Add("Room calculation point");
                if (BoolParam(owner, BuiltInParameter.FAMILY_ALLOW_CUT_WITH_VOIDS)) behaviorTags.Add("Cuts with voids when loaded");
                var ptParam = owner.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
                if (ptParam != null && ptParam.HasValue)
                {
                    int ptInt = ptParam.AsInteger();
                    if (ptInt > 0 && Enum.IsDefined(typeof(PartType), ptInt))
                    {
                        var pt = (PartType)ptInt;
                        if (pt != PartType.Undefined && pt != PartType.Normal) behaviorTags.Add($"Part Type: {pt}");
                    }
                }
            }
            var subcats = new List<string>();
            if (owner?.FamilyCategory?.SubCategories != null)
            {
                foreach (Category sc in owner.FamilyCategory.SubCategories)
                    if (sc != null && !string.IsNullOrWhiteSpace(sc.Name)) subcats.Add(sc.Name);
            }
            sb.AppendLine("Family behaviour: " + (behaviorTags.Count == 0 ? "Standard unhosted / level-based" : string.Join(", ", behaviorTags)));
            if (subcats.Count > 0) sb.AppendLine("Subcategories: " + string.Join(", ", subcats.OrderBy(s => s)));

            // ---- 2. Parameters, formulas & materials referenced by parameters
            var cur = fm.CurrentType;
            var usedMaterials = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
            var uiParams = new JArray();
            int formulaCount = 0;
            sb.AppendLine("\nParameters (name · kind · scope · value · formula):");
            foreach (FamilyParameter fp in fm.GetParameters().Cast<FamilyParameter>().OrderBy(p => p.Definition?.Name ?? ""))
            {
                if (fp.Definition == null) continue;
                string pName = fp.Definition.Name;
                if (pName.StartsWith("FF ")) continue; // FamilyForge internal helper parameters
                string kind = Kind(fp);
                string scope = fp.IsInstance ? "instance" : "type";
                if (fp.IsReporting) scope += ", reporting";
                if (fp.IsShared) scope += ", shared";
                string formula = string.IsNullOrWhiteSpace(fp.Formula) ? null : fp.Formula.Trim();
                if (formula != null) formulaCount++;

                if (kind != null)
                {
                    var val = Value(cur, fp, kind, doc, usedMaterials);
                    sk.Parameters.Add(new ParamSpec { Name = pName, Kind = kind, Instance = fp.IsInstance, Value = val });
                    string valText = FormatToken(val, kind);
                    sb.AppendLine($"- {pName} · {kind} · {scope} · {valText}" + (formula != null ? $" · formula: = {formula}" : ""));
                    uiParams.Add(new JObject
                    {
                        ["name"] = pName, ["kind"] = kind, ["instance"] = fp.IsInstance,
                        ["value"] = valText, ["formula"] = formula,
                    });
                }
                else
                {
                    string rawKind = DataTypeLabel(fp);
                    string rawVal = RawValueText(cur, fp, doc);
                    sb.AppendLine($"- {pName} · {rawKind} (Revit-managed) · {scope} · {rawVal}" + (formula != null ? $" · formula: = {formula}" : ""));
                    uiParams.Add(new JObject
                    {
                        ["name"] = pName, ["kind"] = rawKind, ["instance"] = fp.IsInstance,
                        ["value"] = rawVal, ["formula"] = formula,
                    });
                }
            }

            // ---- 3. Family types
            foreach (FamilyType t in fm.Types)
            {
                if (string.IsNullOrWhiteSpace(t.Name)) continue;
                var ty = new TypeSpec { Name = t.Name };
                foreach (var ps in sk.Parameters.Where(x => !x.Instance))
                {
                    var fp = fm.get_Parameter(ps.Name);
                    if (fp == null || !string.IsNullOrWhiteSpace(fp.Formula)) continue;
                    var v = Value(t, fp, ps.Kind, doc, usedMaterials);
                    if (v != null) ty.Values[ps.Name] = v;
                }
                sk.Types.Add(ty);
            }
            if (sk.Types.Count == 0) sk.Types.Add(new TypeSpec { Name = "Default" });
            if (cur != null && !string.IsNullOrWhiteSpace(cur.Name))
            {
                var first = sk.Types.FirstOrDefault(x => x.Name == cur.Name);
                if (first != null) { sk.Types.Remove(first); sk.Types.Insert(0, first); }
            }
            sb.AppendLine($"Types ({sk.Types.Count}, active '{sk.Types[0].Name}'): " + string.Join(", ", sk.Types.Select(x => x.Name)));

            // ---- 4. Lookup tables (FamilySizeTableManager)
            var lookupSummaries = new List<string>();
            try
            {
                if (owner != null)
                {
                    var mgr = FamilySizeTableManager.GetFamilySizeTableManager(doc, owner.Id);
                    if (mgr != null && mgr.NumberOfSizeTables > 0)
                    {
                        foreach (string tn in mgr.GetAllSizeTableNames())
                        {
                            var tbl = mgr.GetSizeTable(tn);
                            if (tbl == null) continue;
                            var cols = new List<string>();
                            for (int c = 0; c < tbl.NumberOfColumns; c++) cols.Add(tbl.GetColumnHeader(c)?.Name ?? $"col{c}");
                            string line = $"Lookup table '{tn}': {tbl.NumberOfRows} row(s), columns [{string.Join(", ", cols)}]";
                            lookupSummaries.Add(line);
                        }
                    }
                }
            }
            catch { /* optional in some family templates */ }
            if (lookupSummaries.Count > 0)
            {
                sb.AppendLine("\nLookup tables:");
                foreach (var l in lookupSummaries) sb.AppendLine("- " + l);
            }

            // ---- 5. Reference planes & reference lines
            sb.AppendLine("\nReference planes (#id · name · axis · offset mm · role):");
            int namedPlaneCount = 0;
            foreach (var rp in new FilteredElementCollector(doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>())
            {
                long id = U.IdValue(rp.Id);
                string rName = string.IsNullOrWhiteSpace(rp.Name) ? "(unnamed)" : rp.Name;
                int axis = Math.Abs(rp.Normal.X) > 0.999 ? 0 : Math.Abs(rp.Normal.Y) > 0.999 ? 1 : Math.Abs(rp.Normal.Z) > 0.999 ? 2 : -1;
                string role = PlaneRole(doc, rp);
                if (axis < 0)
                {
                    if (!string.IsNullOrWhiteSpace(rp.Name))
                    {
                        namedPlaneCount++;
                        sb.AppendLine($"- #{id} · {rName} · angled normal [{rp.Normal.X:0.###}, {rp.Normal.Y:0.###}, {rp.Normal.Z:0.###}] through [{U.ToMm(rp.BubbleEnd.X):0.#}, {U.ToMm(rp.BubbleEnd.Y):0.#}, {U.ToMm(rp.BubbleEnd.Z):0.#}] mm · {role}");
                    }
                    continue;
                }
                double off = Math.Round(U.ToMm(rp.BubbleEnd[axis]), 1);
                if (rp.Name == BuiltInPlanes.CenterLR || rp.Name == BuiltInPlanes.CenterFB || rp.Name == BuiltInPlanes.RefLevel)
                {
                    namedPlaneCount++;
                    sb.AppendLine($"- #{id} · {rName} · {"xyz"[axis]} · 0 mm (built-in origin plane) · {role}");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(rp.Name)) continue;
                namedPlaneCount++;
                if (!sk.Planes.Any(x => x.Name.Equals(rp.Name, StringComparison.OrdinalIgnoreCase)))
                    sk.Planes.Add(new PlaneSpec { Name = rp.Name, Axis = "xyz"[axis].ToString(), Offset = off });
                sb.AppendLine($"- #{id} · {rName} · {"xyz"[axis]} · {off:0.#} mm · {role}");
            }

            var refLines = new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).OfType<ModelCurve>().Where(mc => mc.IsReferenceLine).ToList();
            if (refLines.Count > 0)
            {
                sb.AppendLine($"\nReference lines ({refLines.Count}):");
                foreach (var rl in refLines.Take(25))
                {
                    var cv = rl.GeometryCurve;
                    string span = cv != null
                        ? $"[{U.ToMm(cv.GetEndPoint(0).X):0.#}, {U.ToMm(cv.GetEndPoint(0).Y):0.#}, {U.ToMm(cv.GetEndPoint(0).Z):0.#}] → [{U.ToMm(cv.GetEndPoint(1).X):0.#}, {U.ToMm(cv.GetEndPoint(1).Y):0.#}, {U.ToMm(cv.GetEndPoint(1).Z):0.#}] mm (len {U.ToMm(cv.Length):0.#} mm)"
                        : "curve";
                    sb.AppendLine($"- #{U.IdValue(rl.Id)} · {span}");
                }
            }

            // ---- 6. Dimensions, EQ constraints, locked alignments & parametric arrays
            var uiConstraints = new JArray();
            int labelledDimCount = 0, eqCount = 0, lockedAlignCount = 0;
            var labelledLines = new List<string>();
            var eqLines = new List<string>();
            foreach (var dim in new FilteredElementCollector(doc).OfClass(typeof(Dimension)).Cast<Dimension>())
            {
                if (dim is SpotDimension) continue;
                long id = U.IdValue(dim.Id);
                var refs = DimRefNames(doc, dim);
                FamilyParameter lbl = null;
                try { lbl = dim.FamilyLabel; } catch { }
                if (lbl?.Definition != null)
                {
                    labelledDimCount++;
                    string dKind = dim.DimensionShape.ToString();
                    string valStr = FormatDimValue(dim);
                    string line = $"#{id} · Label '{lbl.Definition.Name}' ({dKind}{valStr}) between [{string.Join(" ↔ ", refs)}]";
                    labelledLines.Add(line);
                    uiConstraints.Add($"Dim '{lbl.Definition.Name}'{valStr} → {string.Join(" ↔ ", refs)}");
                }
                else if (dim.NumberOfSegments > 1 && dim.AreSegmentsEqual)
                {
                    eqCount++;
                    string line = $"#{id} · EQ equality across [{string.Join(" = ", refs)}]";
                    eqLines.Add(line);
                    uiConstraints.Add($"EQ → {string.Join(" = ", refs)}");
                }
                else
                {
                    bool locked = false;
                    try
                    {
                        if (dim.NumberOfSegments == 0) locked = dim.IsLocked;
                        else foreach (DimensionSegment seg in dim.Segments) if (seg.IsLocked) { locked = true; break; }
                    }
                    catch { }
                    if (locked) lockedAlignCount++;
                }
            }

            var arrays = new FilteredElementCollector(doc).OfClass(typeof(BaseArray)).Cast<BaseArray>().ToList();
            var arrayLines = new List<string>();
            foreach (var arr in arrays)
            {
                string kind = arr is RadialArray ? "RadialArray" : "LinearArray";
                string lbl = null;
                try { lbl = arr.Label?.Definition?.Name; } catch { }
                string line = $"#{U.IdValue(arr.Id)} · {kind} ({arr.NumMembers} members" + (lbl != null ? $", driven by '{lbl}'" : ", fixed count") + ")";
                arrayLines.Add(line);
                uiConstraints.Add($"{kind} ×{arr.NumMembers}" + (lbl != null ? $" ('{lbl}')" : ""));
            }
            foreach (var l in lookupSummaries) uiConstraints.Add(l);
            if (lockedAlignCount > 0) uiConstraints.Add($"{lockedAlignCount} locked alignment/constraint(s)");

            sb.AppendLine($"\nParametric behaviour & constraints ({labelledDimCount} labelled dimension(s), {eqCount} EQ constraint(s), {lockedAlignCount} locked alignment(s), {arrays.Count} array(s)):");
            foreach (var l in labelledLines) sb.AppendLine("- " + l);
            foreach (var l in eqLines) sb.AppendLine("- " + l);
            foreach (var l in arrayLines) sb.AppendLine("- " + l);

            // ---- 7. 3D Geometry forms (Extrusion, Revolve, Blend, Sweep, SweptBlend, FreeForm)
            var forms = new FilteredElementCollector(doc).OfClass(typeof(GenericForm)).Cast<GenericForm>().ToList();
            var overallBox = Box(forms.Where(f => f.IsSolid).Select(f => SafeBox(f)));
            double[] overallSize = overallBox == null ? null : new[]
            {
                Math.Round(overallBox[3] - overallBox[0], 1),
                Math.Round(overallBox[4] - overallBox[1], 1),
                Math.Round(overallBox[5] - overallBox[2], 1),
            };
            int solidCount = forms.Count(f => f.IsSolid), voidCount = forms.Count(f => !f.IsSolid);
            sb.AppendLine($"\n3D Geometry ({solidCount} solid(s), {voidCount} void(s)" +
                          (overallBox == null ? "" : $"; overall bounding box X [{overallBox[0]:0.#}..{overallBox[3]:0.#}], Y [{overallBox[1]:0.#}..{overallBox[4]:0.#}], Z [{overallBox[2]:0.#}..{overallBox[5]:0.#}] mm; overall size {overallSize[0]:0.#} × {overallSize[1]:0.#} × {overallSize[2]:0.#} mm") + "):");

            var uiGeometry = new JArray();
            foreach (var f in forms)
            {
                long id = U.IdValue(f.Id);
                string kind = FormKind(f);
                var bb = Box(new[] { SafeBox(f) });
                string sizeStr = bb == null ? "no bounds" : $"{bb[3] - bb[0]:0.#} × {bb[4] - bb[1]:0.#} × {bb[5] - bb[2]:0.#} mm";
                string spanStr = bb == null ? "" : $"X [{bb[0]:0.#}..{bb[3]:0.#}], Y [{bb[1]:0.#}..{bb[4]:0.#}], Z [{bb[2]:0.#}..{bb[5]:0.#}] mm";
                string subcat = f.Subcategory?.Name;

                string matInfo = null;
                var matParam = f.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM);
                if (matParam != null)
                {
                    var assocMat = SafeAssoc(fm, matParam);
                    var matElem = matParam.AsElementId() != null && matParam.AsElementId() != ElementId.InvalidElementId
                        ? doc.GetElement(matParam.AsElementId()) as Material : null;
                    if (matElem != null && !string.IsNullOrWhiteSpace(matElem.Name)) usedMaterials[matElem.Name] = matElem;
                    if (assocMat != null) matInfo = matElem != null ? $"{matElem.Name} (param '{assocMat}')" : $"param '{assocMat}'";
                    else if (matElem != null) matInfo = matElem.Name;
                }

                string visInfo = FormVisibility(fm, f);
                var parts = new List<string> { $"#{id}", f.IsSolid ? kind : $"Void {kind}", sizeStr };
                if (!string.IsNullOrEmpty(spanStr)) parts.Add(spanStr);
                if (!string.IsNullOrEmpty(subcat)) parts.Add($"subcat '{subcat}'");
                if (!string.IsNullOrEmpty(matInfo)) parts.Add($"material: {matInfo}");
                if (!string.IsNullOrEmpty(visInfo)) parts.Add($"visibility: {visInfo}");
                sb.AppendLine("- " + string.Join(" · ", parts));

                uiGeometry.Add(new JObject
                {
                    ["id"] = id,
                    ["kind"] = kind,
                    ["isVoid"] = !f.IsSolid,
                    ["size"] = sizeStr,
                    ["span"] = spanStr,
                    ["subcategory"] = subcat,
                    ["material"] = matInfo,
                    ["visibility"] = visInfo,
                });
            }

            // Populate skeleton.Materials so SpecValidator knows every existing material
            foreach (var kv in usedMaterials.Values)
            {
                if (!sk.Materials.Any(m => m.Name.Equals(kv.Name, StringComparison.OrdinalIgnoreCase)))
                    sk.Materials.Add(new MaterialSpec { Name = kv.Name, Color = U.ToHexColor(kv.Color), Transparency = Math.Max(0, Math.Min(100, kv.Transparency)) });
            }

            // ---- 8. MEP Connectors
            var conns = new FilteredElementCollector(doc).OfClass(typeof(ConnectorElement)).Cast<ConnectorElement>().ToList();
            var uiConnectors = new JArray();
            sb.AppendLine($"\nMEP Connectors ({conns.Count}):");
            foreach (var c in conns)
            {
                long id = U.IdValue(c.Id);
                string desc = DescribeConnector(fm, c);
                sb.AppendLine($"- #{id} · {desc}");
                uiConnectors.Add($"#{id} · {desc}");
            }

            // ---- 9. Nested families & 2D plan graphics
            var uiNestedAnd2d = new JArray();
            var instances = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().ToList();
            sb.AppendLine($"\nNested family instances ({instances.Count}):");
            foreach (var inst in instances.Take(40))
            {
                long id = U.IdValue(inst.Id);
                string fName = inst.Symbol?.Family?.Name ?? "Component";
                string tName = inst.Symbol?.Name;
                string catName = inst.Category?.Name ?? "";
                string loc = DescribeLocation(inst.Location);
                string line = $"#{id} · {fName}" + (!string.IsNullOrEmpty(tName) && tName != fName ? $" : {tName}" : "") +
                              (!string.IsNullOrEmpty(catName) ? $" ({catName})" : "") + (loc != null ? $" at {loc}" : "");
                sb.AppendLine("- " + line);
                uiNestedAnd2d.Add("Nested " + line);
            }
            if (instances.Count > 40) sb.AppendLine($"- …and {instances.Count - 40} more nested instance(s).");

            var symCurves = new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).Cast<CurveElement>()
                .Where(c => c.CurveElementType == CurveElementType.SymbolicCurve || c.CurveElementType == CurveElementType.DetailCurve).ToList();
            var regions = new FilteredElementCollector(doc).OfClass(typeof(FilledRegion)).Cast<FilledRegion>().ToList();
            sb.AppendLine($"\n2D Symbolic / Detail graphics ({symCurves.Count} curve(s), {regions.Count} filled/masking region(s)):");
            if (symCurves.Count > 0)
            {
                var curveIds = symCurves.Select(c => "#" + U.IdValue(c.Id)).ToList();
                var curveBox = Box(symCurves.Select(c => SafeBox(c)));
                string span2d = curveBox == null ? "" : $" spanning X [{curveBox[0]:0.#}..{curveBox[3]:0.#}], Y [{curveBox[1]:0.#}..{curveBox[4]:0.#}] mm";
                sb.AppendLine($"- Curve element IDs ({symCurves.Count}{span2d}): " + string.Join(", ", curveIds.Take(60)) + (curveIds.Count > 60 ? "…" : ""));
                foreach (var sc in symCurves.Take(20))
                {
                    var g = sc.GeometryCurve;
                    string gDesc = g is Arc a
                        ? $"Arc center [{U.ToMm(a.Center.X):0.#}, {U.ToMm(a.Center.Y):0.#}] r={U.ToMm(a.Radius):0.#} mm"
                        : g is Line ln
                            ? $"Line [{U.ToMm(ln.GetEndPoint(0).X):0.#}, {U.ToMm(ln.GetEndPoint(0).Y):0.#}] → [{U.ToMm(ln.GetEndPoint(1).X):0.#}, {U.ToMm(ln.GetEndPoint(1).Y):0.#}] mm"
                            : g?.GetType().Name ?? "Curve";
                    string gs = sc.LineStyle?.Name;
                    sb.AppendLine($"  • #{U.IdValue(sc.Id)} · {gDesc}" + (!string.IsNullOrEmpty(gs) ? $" ({gs})" : ""));
                }
                uiNestedAnd2d.Add($"{symCurves.Count} 2D symbolic/detail line(s){span2d}");
            }
            foreach (var rg in regions)
            {
                long id = U.IdValue(rg.Id);
                var rb = Box(new[] { SafeBox(rg) });
                string rSpan = rb == null ? "" : $" X [{rb[0]:0.#}..{rb[3]:0.#}], Y [{rb[1]:0.#}..{rb[4]:0.#}] mm";
                string rLine = $"#{id} · {(rg.IsMasking ? "Masking region" : "Filled region")}{rSpan}";
                sb.AppendLine("- " + rLine);
                uiNestedAnd2d.Add(rLine);
            }

            var details = new JObject
            {
                ["title"] = doc.Title,
                ["name"] = sk.Name,
                ["category"] = sk.Category,
                ["path"] = doc.PathName,
                ["overallSize"] = overallSize == null ? null : JArray.FromObject(overallSize),
                ["behavior"] = JArray.FromObject(behaviorTags.Count > 0 ? behaviorTags : new List<string> { "Standard level-based" }),
                ["subcategories"] = JArray.FromObject(subcats),
                ["counts"] = new JObject
                {
                    ["solids"] = solidCount,
                    ["voids"] = voidCount,
                    ["params"] = uiParams.Count,
                    ["formulas"] = formulaCount,
                    ["types"] = sk.Types.Count,
                    ["planes"] = namedPlaneCount,
                    ["labelledDims"] = labelledDimCount,
                    ["equalities"] = eqCount,
                    ["arrays"] = arrays.Count,
                    ["connectors"] = conns.Count,
                    ["nested"] = instances.Count,
                    ["symbols"] = symCurves.Count + regions.Count,
                    ["lookups"] = lookupSummaries.Count,
                },
                ["geometry"] = uiGeometry,
                ["parameters"] = uiParams,
                ["types"] = JArray.FromObject(sk.Types.Select(t => t.Name)),
                ["currentType"] = sk.Types[0].Name,
                ["constraints"] = uiConstraints,
                ["connectors"] = uiConnectors,
                ["nestedAnd2d"] = uiNestedAnd2d,
            };

            return new Result { Title = doc.Title, Path = doc.PathName, Category = sk.Category, Summary = sb.ToString(), Skeleton = sk, Details = details };
        }

        private static bool BoolParam(Element e, BuiltInParameter bip)
        {
            try { var p = e.get_Parameter(bip); return p != null && p.AsInteger() != 0; }
            catch { return false; }
        }

        private static string SafeAssoc(FamilyManager fm, Parameter p)
        {
            if (p == null) return null;
            try { return fm.GetAssociatedFamilyParameter(p)?.Definition?.Name; }
            catch { return null; }
        }

        private static string FormKind(GenericForm f)
        {
            if (f is Extrusion) return "Extrusion";
            if (f is Revolution) return "Revolve";
            if (f is Blend) return "Blend";
            if (f is Sweep) return "Sweep";
            if (f is SweptBlend) return "SweptBlend";
            if (f is FreeFormElement) return "FreeForm";
            return f.GetType().Name;
        }

        private static string FormVisibility(FamilyManager fm, GenericForm f)
        {
            var notes = new List<string>();
            try
            {
                var v = f.GetVisibility();
                if (v != null)
                {
                    if (!v.IsShownInCoarse || !v.IsShownInMedium || !v.IsShownInFine)
                    {
                        var dl = new List<string>();
                        if (v.IsShownInCoarse) dl.Add("Coarse");
                        if (v.IsShownInMedium) dl.Add("Medium");
                        if (v.IsShownInFine) dl.Add("Fine");
                        notes.Add(dl.Count == 0 ? "hidden at all detail levels" : "detail: " + string.Join("/", dl));
                    }
                    if (!v.IsShownInTopBottom || !v.IsShownInFrontBack || !v.IsShownInLeftRight)
                    {
                        var vw = new List<string>();
                        if (v.IsShownInTopBottom) vw.Add("Plan");
                        if (v.IsShownInFrontBack) vw.Add("Front/Back");
                        if (v.IsShownInLeftRight) vw.Add("Left/Right");
                        notes.Add(vw.Count == 0 ? "hidden in ortho views" : "views: " + string.Join("/", vw));
                    }
                }
            }
            catch { }
            var visParam = f.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM);
            string assocVis = SafeAssoc(fm, visParam);
            if (assocVis != null) notes.Add($"visible param '{assocVis}'");
            else if (visParam != null && visParam.HasValue && visParam.AsInteger() == 0) notes.Add("Visible = No");
            return notes.Count == 0 ? null : string.Join(", ", notes);
        }

        private static string PlaneRole(Document doc, ReferencePlane rp)
        {
            try
            {
                var p = rp.get_Parameter(BuiltInParameter.ELEM_REFERENCE_NAME);
                string s = p?.AsValueString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
            catch { }
            return "Reference";
        }

        private static List<string> DimRefNames(Document doc, Dimension dim)
        {
            var list = new List<string>();
            try
            {
                foreach (Reference r in dim.References)
                {
                    var el = r?.ElementId != null ? doc.GetElement(r.ElementId) : null;
                    if (el is ReferencePlane rp && !string.IsNullOrWhiteSpace(rp.Name)) list.Add(rp.Name);
                    else if (el != null) list.Add($"{el.GetType().Name}#{U.IdValue(el.Id)}");
                }
            }
            catch { }
            return list;
        }

        private static string FormatDimValue(Dimension dim)
        {
            try
            {
                if (!dim.Value.HasValue) return "";
                if (dim.DimensionShape == DimensionShape.Angular)
                    return $" = {dim.Value.Value * 180 / Math.PI:0.#}°";
                return $" = {U.ToMm(dim.Value.Value):0.#} mm";
            }
            catch { return ""; }
        }

        private static string DescribeConnector(FamilyManager fm, ConnectorElement c)
        {
            string pos = $"at [{U.ToMm(c.Origin.X):0.#}, {U.ToMm(c.Origin.Y):0.#}, {U.ToMm(c.Origin.Z):0.#}] mm facing [{c.CoordinateSystem.BasisZ.X:0.##}, {c.CoordinateSystem.BasisZ.Y:0.##}, {c.CoordinateSystem.BasisZ.Z:0.##}]";
            var sizeParts = new List<string>();
            try
            {
                if (c.Domain == Domain.DomainHvac || c.Domain == Domain.DomainPiping || c.Domain == Domain.DomainCableTrayConduit)
                {
                    var shape = c.Shape;
                    sizeParts.Add(shape.ToString());
                    if (shape == ConnectorProfileType.Round)
                    {
                        var dp = c.get_Parameter(BuiltInParameter.CONNECTOR_DIAMETER) ?? c.get_Parameter(BuiltInParameter.CONNECTOR_RADIUS);
                        string assoc = SafeAssoc(fm, dp);
                        double dMm = c.get_Parameter(BuiltInParameter.CONNECTOR_DIAMETER) != null
                            ? U.ToMm(c.get_Parameter(BuiltInParameter.CONNECTOR_DIAMETER).AsDouble())
                            : U.ToMm(c.Radius * 2);
                        sizeParts.Add($"Ø{dMm:0.#} mm" + (assoc != null ? $" (param '{assoc}')" : ""));
                    }
                    else if (shape == ConnectorProfileType.Rectangular || shape == ConnectorProfileType.Oval)
                    {
                        string wAssoc = SafeAssoc(fm, c.get_Parameter(BuiltInParameter.CONNECTOR_WIDTH));
                        string hAssoc = SafeAssoc(fm, c.get_Parameter(BuiltInParameter.CONNECTOR_HEIGHT));
                        sizeParts.Add($"{U.ToMm(c.Width):0.#}×{U.ToMm(c.Height):0.#} mm" +
                                      (wAssoc != null || hAssoc != null ? $" (params '{wAssoc ?? "-"}' × '{hAssoc ?? "-"}')" : ""));
                    }
                }
            }
            catch { }
            return $"{c.Domain}" + (sizeParts.Count > 0 ? " · " + string.Join(" ", sizeParts) : "") + " · " + pos;
        }

        private static string DescribeLocation(Location loc)
        {
            if (loc is LocationPoint lp && lp.Point != null)
                return $"[{U.ToMm(lp.Point.X):0.#}, {U.ToMm(lp.Point.Y):0.#}, {U.ToMm(lp.Point.Z):0.#}] mm";
            if (loc is LocationCurve lc && lc.Curve != null)
                return $"line [{U.ToMm(lc.Curve.GetEndPoint(0).X):0.#}, {U.ToMm(lc.Curve.GetEndPoint(0).Y):0.#}, {U.ToMm(lc.Curve.GetEndPoint(0).Z):0.#}] → [{U.ToMm(lc.Curve.GetEndPoint(1).X):0.#}, {U.ToMm(lc.Curve.GetEndPoint(1).Y):0.#}, {U.ToMm(lc.Curve.GetEndPoint(1).Z):0.#}] mm";
            return null;
        }

        private static BoundingBoxXYZ SafeBox(Element e)
        {
            try { return e?.get_BoundingBox(null); } catch { return null; }
        }

        private static string Kind(FamilyParameter fp)
        {
#if REVIT_LEGACY_PARAMS
            ParameterType pt;
            try { pt = fp.Definition.ParameterType; } catch { return null; }
            switch (pt)
            {
                case ParameterType.Length: return ParamKinds.Length;
                case ParameterType.Angle: return ParamKinds.Angle;
                case ParameterType.Number: return ParamKinds.Number;
                case ParameterType.Integer: return ParamKinds.Integer;
                case ParameterType.YesNo: return ParamKinds.YesNo;
                case ParameterType.Text: return ParamKinds.Text;
                case ParameterType.Material: return ParamKinds.Material;
                default: return null;
            }
#else
            ForgeTypeId dt;
            try { dt = fp.Definition.GetDataType(); } catch { return null; }
            if (dt == SpecTypeId.Length) return ParamKinds.Length;
            if (dt == SpecTypeId.Angle) return ParamKinds.Angle;
            if (dt == SpecTypeId.Number) return ParamKinds.Number;
            if (dt == SpecTypeId.Int.Integer) return ParamKinds.Integer;
            if (dt == SpecTypeId.Boolean.YesNo) return ParamKinds.YesNo;
            if (dt == SpecTypeId.String.Text) return ParamKinds.Text;
            if (dt == SpecTypeId.Reference.Material) return ParamKinds.Material;
            return null;
#endif
        }

        private static string DataTypeLabel(FamilyParameter fp)
        {
            try
            {
#if REVIT_LEGACY_PARAMS
                return LabelUtils.GetLabelFor(fp.Definition.ParameterType);
#else
                var dt = fp.Definition.GetDataType();
                return LabelUtils.GetLabelForSpec(dt);
#endif
            }
            catch { return fp.StorageType.ToString(); }
        }

        private static string RawValueText(FamilyType t, FamilyParameter fp, Document doc)
        {
            if (t == null || !t.HasValue(fp)) return "-";
            try
            {
                string vs = t.AsValueString(fp);
                if (!string.IsNullOrWhiteSpace(vs)) return vs;
                switch (fp.StorageType)
                {
                    case StorageType.String: return t.AsString(fp) ?? "";
                    case StorageType.Integer: return (t.AsInteger(fp) ?? 0).ToString();
                    case StorageType.Double: return (t.AsDouble(fp) ?? 0).ToString("0.###");
                    case StorageType.ElementId:
                        var id = t.AsElementId(fp);
                        return id == null || id == ElementId.InvalidElementId ? "-" : (doc.GetElement(id)?.Name ?? "#" + U.IdValue(id));
                }
            }
            catch { }
            return "-";
        }

        private static string FormatToken(JToken val, string kind)
        {
            if (val == null || val.Type == JTokenType.Null) return "-";
            if (kind == ParamKinds.Length) return $"{val} mm";
            if (kind == ParamKinds.Angle) return $"{val}°";
            if (kind == ParamKinds.YesNo) return val.Value<bool>() ? "Yes" : "No";
            return val.ToString();
        }

        private static JToken Value(FamilyType t, FamilyParameter fp, string kind, Document doc, Dictionary<string, Material> usedMaterials)
        {
            if (t == null || !t.HasValue(fp)) return null;
            try
            {
                switch (kind)
                {
                    case ParamKinds.Length: return Math.Round(U.ToMm(t.AsDouble(fp) ?? 0), 2);
                    case ParamKinds.Angle: return Math.Round((t.AsDouble(fp) ?? 0) * 180 / Math.PI, 3);
                    case ParamKinds.Number: return t.AsDouble(fp) ?? 0;
                    case ParamKinds.Integer: return t.AsInteger(fp) ?? 0;
                    case ParamKinds.YesNo: return (t.AsInteger(fp) ?? 0) != 0;
                    case ParamKinds.Text: return t.AsString(fp) ?? "";
                    case ParamKinds.Material:
                        var id = t.AsElementId(fp);
                        if (id == null || id == ElementId.InvalidElementId) return null;
                        var mat = doc.GetElement(id) as Material;
                        if (mat != null && !string.IsNullOrWhiteSpace(mat.Name)) { usedMaterials[mat.Name] = mat; return mat.Name; }
                        return doc.GetElement(id)?.Name;
                }
            }
            catch { }
            return null;
        }

        private static double[] Box(IEnumerable<BoundingBoxXYZ> boxes)
        {
            double[] b = null;
            foreach (var x in boxes)
            {
                if (x == null) continue;
                var v = new[] { U.ToMm(x.Min.X), U.ToMm(x.Min.Y), U.ToMm(x.Min.Z), U.ToMm(x.Max.X), U.ToMm(x.Max.Y), U.ToMm(x.Max.Z) };
                if (b == null) b = v;
                else for (int i = 0; i < 3; i++) { b[i] = Math.Min(b[i], v[i]); b[i + 3] = Math.Max(b[i + 3], v[i + 3]); }
            }
            return b;
        }
    }
}

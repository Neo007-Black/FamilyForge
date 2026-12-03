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
    /// Reads a family that is open in Revit for "Edit existing .rfa": a summary for the AI, and a skeleton spec with its
    /// parameters, named reference planes and types, so the AI's additions can reuse them by name.
    /// </summary>
    public static class FamilyReader
    {
        public sealed class Result
        {
            public string Title, Path, Category;
            public string Summary;
            public FamilySpec Skeleton;
        }

        public static Result Read(Document doc)
        {
            if (doc == null || !doc.IsFamilyDocument) throw new InvalidOperationException("Open the family (.rfa) in Revit first, and make it the active window.");
            var fm = doc.FamilyManager;
            var sk = new FamilySpec { Name = doc.Title.Replace(".rfa", ""), Category = doc.OwnerFamily?.FamilyCategory?.Name ?? "Generic Models", EditExisting = true };
            var sb = new StringBuilder();
            sb.AppendLine($"Family: {sk.Name}");
            sb.AppendLine($"Category: {sk.Category}");

            // Parameters with the current type's values
            var cur = fm.CurrentType;
            sb.AppendLine("Parameters (name · kind · type/instance · value or formula):");
            foreach (FamilyParameter fp in fm.GetParameters())
            {
                if (fp.Definition == null || fp.Definition.Name.StartsWith("FF ")) continue;   // FamilyForge's own helper parameters
                string kind = Kind(fp);
                if (kind == null) continue;
                var ps = new ParamSpec { Name = fp.Definition.Name, Kind = kind, Instance = fp.IsInstance, Value = Value(cur, fp, kind, doc) };
                sk.Parameters.Add(ps);
                sb.AppendLine($"- {ps.Name} · {kind} · {(fp.IsInstance ? "instance" : "type")} · " + (string.IsNullOrWhiteSpace(fp.Formula) ? (ps.Value?.ToString() ?? "-") : "= " + fp.Formula));
            }

            // Types
            foreach (FamilyType t in fm.Types)
            {
                if (string.IsNullOrWhiteSpace(t.Name)) continue;
                var ty = new TypeSpec { Name = t.Name };
                foreach (var ps in sk.Parameters.Where(x => !x.Instance))
                {
                    var fp = fm.get_Parameter(ps.Name);
                    if (fp == null || !string.IsNullOrWhiteSpace(fp.Formula)) continue;
                    var v = Value(t, fp, ps.Kind, doc);
                    if (v != null) ty.Values[ps.Name] = v;
                }
                sk.Types.Add(ty);
            }
            if (sk.Types.Count == 0) sk.Types.Add(new TypeSpec { Name = "Default" });
            if (cur != null) { var first = sk.Types.FirstOrDefault(x => x.Name == cur.Name); if (first != null) { sk.Types.Remove(first); sk.Types.Insert(0, first); } }
            sb.AppendLine("Types: " + string.Join(", ", sk.Types.Select(x => x.Name)));

            // Named reference planes (the built-in centre planes are always there)
            sb.AppendLine("Named reference planes (name · axis · offset mm):");
            foreach (var rp in new FilteredElementCollector(doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>())
            {
                if (string.IsNullOrWhiteSpace(rp.Name)) continue;
                int axis = Math.Abs(rp.Normal.X) > 0.999 ? 0 : Math.Abs(rp.Normal.Y) > 0.999 ? 1 : Math.Abs(rp.Normal.Z) > 0.999 ? 2 : -1;
                if (axis < 0) continue;
                double off = Math.Round(U.ToMm(rp.BubbleEnd[axis]), 1);
                if (rp.Name == BuiltInPlanes.CenterLR || rp.Name == BuiltInPlanes.CenterFB || rp.Name == BuiltInPlanes.RefLevel) { sb.AppendLine($"- {rp.Name} · {"xyz"[axis]} · 0 (built in)"); continue; }
                if (sk.Planes.Any(x => x.Name.Equals(rp.Name, StringComparison.OrdinalIgnoreCase))) continue;
                sk.Planes.Add(new PlaneSpec { Name = rp.Name, Axis = "xyz"[axis].ToString(), Offset = off });
                sb.AppendLine($"- {rp.Name} · {"xyz"[axis]} · {off}");
            }

            // Geometry, connectors, nested families, 2D
            var forms = new FilteredElementCollector(doc).OfClass(typeof(GenericForm)).Cast<GenericForm>().ToList();
            var box = Box(forms.Where(f => f.IsSolid).Select(f => f.get_BoundingBox(null)));
            sb.AppendLine($"Existing geometry: {forms.Count(f => f.IsSolid)} solid form(s), {forms.Count(f => !f.IsSolid)} void(s)" +
                          (box == null ? "" : $"; overall box X {box[0]:0} to {box[3]:0}, Y {box[1]:0} to {box[4]:0}, Z {box[2]:0} to {box[5]:0} mm"));
            var conns = new FilteredElementCollector(doc).OfClass(typeof(ConnectorElement)).Cast<ConnectorElement>().ToList();
            sb.AppendLine($"Connectors: {conns.Count}" + (conns.Count == 0 ? "" : " (" + string.Join("; ", conns.Select(c =>
                $"{c.Domain} at [{U.ToMm(c.Origin.X):0}, {U.ToMm(c.Origin.Y):0}, {U.ToMm(c.Origin.Z):0}] facing [{c.CoordinateSystem.BasisZ.X:0.##}, {c.CoordinateSystem.BasisZ.Y:0.##}, {c.CoordinateSystem.BasisZ.Z:0.##}]")) + ")"));
            var nested = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().Select(f => f.Symbol?.Family?.Name).Where(n => n != null).Distinct().ToList();
            sb.AppendLine("Nested families: " + (nested.Count == 0 ? "none" : string.Join(", ", nested)));
            int lines = new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).Cast<CurveElement>().Count(c => c.CurveElementType == CurveElementType.SymbolicCurve);
            sb.AppendLine($"Symbolic lines (2D plan symbol): {lines}");

            return new Result { Title = doc.Title, Path = doc.PathName, Category = sk.Category, Summary = sb.ToString(), Skeleton = sk };
        }

        private static string Kind(FamilyParameter fp)
        {
            ForgeTypeId dt;
            try { dt = fp.Definition.GetDataType(); } catch { return null; }
            if (dt == SpecTypeId.Length) return ParamKinds.Length;
            if (dt == SpecTypeId.Angle) return ParamKinds.Angle;
            if (dt == SpecTypeId.Number) return ParamKinds.Number;
            if (dt == SpecTypeId.Int.Integer) return ParamKinds.Integer;
            if (dt == SpecTypeId.Boolean.YesNo) return ParamKinds.YesNo;
            if (dt == SpecTypeId.String.Text) return ParamKinds.Text;
            if (dt == SpecTypeId.Reference.Material) return ParamKinds.Material;
            return null;   // other kinds (areas, flows, MEP sizes) are kept by Revit and left alone
        }

        private static JToken Value(FamilyType t, FamilyParameter fp, string kind, Document doc)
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
                    case ParamKinds.Material: var id = t.AsElementId(fp); return id == null || id == ElementId.InvalidElementId ? null : (JToken)(doc.GetElement(id)?.Name);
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

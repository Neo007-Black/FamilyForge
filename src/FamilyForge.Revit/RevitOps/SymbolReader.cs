using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>
    /// Reads a 2D symbol the user fixed in Revit (a generic annotation or detail item family open in the editor) back
    /// into FamilyForge symbols: detail lines and arcs, filled and masking regions (circles and pies kept exact), and text.
    /// Annotation families are drawn at printed size, so their millimetres are printed mm.
    /// </summary>
    public static class SymbolReader
    {
        /// <summary>
        /// The symbol family to read: the open "&lt;family&gt; - Plan Tag/Plan Symbol" when given a family name, else the
        /// active document if it is a generic annotation or detail item family. Null when there is none.
        /// </summary>
        public static Document Find(Autodesk.Revit.UI.UIApplication uiapp, string familyName)
        {
            var docs = uiapp.Application.Documents.Cast<Document>().Where(d => d.IsFamilyDocument && Is2D(d)).ToList();
            if (!string.IsNullOrWhiteSpace(familyName))
            {
                var named = docs.FirstOrDefault(d => d.Title.StartsWith(familyName + " - Plan", StringComparison.OrdinalIgnoreCase));
                if (named != null) return named;
            }
            var active = uiapp.ActiveUIDocument?.Document;
            return active != null && active.IsFamilyDocument && Is2D(active) ? active : null;
        }

        private static bool Is2D(Document d)
        {
            var cat = d.OwnerFamily?.FamilyCategory;
            if (cat == null) return false;
            return Is(d, cat, BuiltInCategory.OST_GenericAnnotation) || Is(d, cat, BuiltInCategory.OST_DetailComponents);
        }

        /// <summary>"annotation" or "detail", from the family category.</summary>
        public static string KindOf(Document d) =>
            Is(d, d.OwnerFamily.FamilyCategory, BuiltInCategory.OST_GenericAnnotation) ? PlanSymbols.Annotation : PlanSymbols.Detail;

        // Compared by ElementId, which works the same in every Revit version.
        private static bool Is(Document d, Category cat, BuiltInCategory bic) => Category.GetCategory(d, bic)?.Id == cat.Id;

        public static List<SymbolSpec> Read(Document d)
        {
            var list = new List<SymbolSpec>();
            int n = 0;
            string Id(string k) => $"{k}-{++n}";

            // Lines and arcs; arcs that make up a whole circle become one circle.
            var arcs = new List<Arc>();
            foreach (var c in new FilteredElementCollector(d).OfClass(typeof(CurveElement)).Cast<CurveElement>())
            {
                if (c.CurveElementType != CurveElementType.DetailCurve && c.CurveElementType != CurveElementType.SymbolicCurve) continue;
                var g = c.GeometryCurve;
                if (g is Line ln)
                    list.Add(new SymbolSpec { Id = Id("line"), Kind = "line", Points = new List<List<JToken>> { Pt(ln.GetEndPoint(0)), Pt(ln.GetEndPoint(1)) } });
                else if (g is Arc a) arcs.Add(a);
                else
                    list.Add(new SymbolSpec { Id = Id("curve"), Kind = "polyline", Points = g.Tessellate().Select(Pt).ToList() });
            }
            foreach (var grp in arcs.GroupBy(a => (R(a.Center.X), R(a.Center.Y), R(a.Radius))))
            {
                double sweep = grp.Sum(a => a.Length / a.Radius) * 180 / Math.PI;
                var first = grp.First();
                if (sweep >= 359.5)
                    list.Add(new SymbolSpec { Id = Id("circle"), Kind = "circle", Center = Pt(first.Center), Radius = Mm(first.Radius) });
                else
                    foreach (var a in grp)
                    {
                        var (a0, a1) = Angles(a);
                        list.Add(new SymbolSpec { Id = Id("arc"), Kind = "arc", Center = Pt(a.Center), Radius = Mm(a.Radius), Angle = new List<JToken> { a0, a1 } });
                    }
            }

            // Filled and masking regions: a circle or pie stays exact; anything else becomes its outline points.
            foreach (var r in new FilteredElementCollector(d).OfClass(typeof(FilledRegion)).Cast<FilledRegion>())
            {
                string kind = r.IsMasking ? "mask" : "filled";
                foreach (var loop in r.GetBoundaries())
                {
                    var curves = loop.ToList();
                    var loopArcs = curves.OfType<Arc>().ToList();
                    var lines = curves.OfType<Line>().ToList();
                    if (loopArcs.Count > 0 && loopArcs.All(a => a.Center.IsAlmostEqualTo(loopArcs[0].Center) && Math.Abs(a.Radius - loopArcs[0].Radius) < 1e-6)
                        && lines.All(l => ThroughCentre(l, loopArcs[0].Center)))
                    {
                        var a = loopArcs[0];
                        double sweep = loopArcs.Sum(x => x.Length / x.Radius) * 180 / Math.PI;
                        var y = new SymbolSpec { Id = Id(kind), Kind = kind, Center = Pt(a.Center), Radius = Mm(a.Radius) };
                        if (sweep < 359.5 && loopArcs.Count == 1) { var (a0, a1) = Angles(a); y.Angle = new List<JToken> { a0, a1 }; }
                        list.Add(y);
                        continue;
                    }
                    var pts = new List<List<JToken>>();
                    foreach (var cv in curves)
                    {
                        var t = cv.Tessellate();
                        for (int i = 0; i < t.Count - 1; i++)   // the last point is the next curve's first
                            if (pts.Count == 0 || Dist(pts[pts.Count - 1], t[i]) >= 1) pts.Add(Pt(t[i]));
                    }
                    if (pts.Count >= 3) list.Add(new SymbolSpec { Id = Id(kind), Kind = kind, Points = pts });
                }
            }

            // Text (its letter height from the text type).
            foreach (var t in new FilteredElementCollector(d).OfClass(typeof(TextNote)).Cast<TextNote>())
            {
                double h = Mm(d.GetElement(t.GetTypeId())?.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? U.Mm(2.5));
                if (!string.IsNullOrWhiteSpace(t.Text))
                    list.Add(new SymbolSpec { Id = Id("text"), Kind = "text", Center = Pt(t.Coord), Text = t.Text.Trim(), Height = h });
            }
            return list;
        }

        private static double R(double v) => Math.Round(v * 304.8, 2);
        private static double Mm(double ft) => Math.Round(U.ToMm(ft), 3);
        private static List<JToken> Pt(XYZ p) => new List<JToken> { Mm(p.X), Mm(p.Y) };
        private static double Dist(List<JToken> a, XYZ b) => Math.Sqrt(Math.Pow((double)a[0] - Mm(b.X), 2) + Math.Pow((double)a[1] - Mm(b.Y), 2));

        /// <summary>Start and end of an arc in degrees, counter-clockwise from +x (as the symbols use).</summary>
        private static (double, double) Angles(Arc a)
        {
            XYZ s = a.GetEndPoint(0) - a.Center, e = a.GetEndPoint(1) - a.Center;
            double a0 = Math.Atan2(s.Y, s.X) * 180 / Math.PI, a1 = Math.Atan2(e.Y, e.X) * 180 / Math.PI;
            if (a.Normal.Z < 0) (a0, a1) = (a1, a0);   // drawn clockwise
            if (a1 <= a0) a1 += 360;
            return (Math.Round(a0, 2), Math.Round(a1, 2));
        }

        private static bool ThroughCentre(Line l, XYZ c)
        {
            XYZ a = l.GetEndPoint(0), b = l.GetEndPoint(1), ab = b - a;
            if (ab.GetLength() < 1e-9) return false;
            return (c - a).CrossProduct(ab).GetLength() / ab.GetLength() < U.Mm(0.05);
        }
    }
}

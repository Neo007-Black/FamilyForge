using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using FamilyForge.Core.Spec;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>Detached measurements of a drawing item, including items in a nested plan-symbol family.</summary>
    internal sealed class NativeSymbolMeasurement
    {
        private sealed class CurveMeasurement
        {
            public double Length;
            public XYZ[] Points;

            public CurveMeasurement(Curve curve)
            {
                Length = curve.Length;
                Points = new[] { 0.0, 0.25, 0.5, 0.75, 1.0 }.Select(t => curve.Evaluate(t, true)).ToArray();
            }

            public bool Matches(CurveMeasurement actual)
            {
                double tolerance = U.Mm(0.5);
                return Math.Abs(Length - actual.Length) <= tolerance &&
                    (Points.Zip(actual.Points, (a, b) => a.DistanceTo(b) <= tolerance).All(ok => ok)
                    || Points.Zip(actual.Points.Reverse(), (a, b) => a.DistanceTo(b) <= tolerance).All(ok => ok));
            }
        }

        private readonly List<CurveMeasurement> _curves = new List<CurveMeasurement>();
        private readonly List<bool> _visibility = new List<bool>();
        private string _text;
        private XYZ _textPosition;
        private double? _textHeight;
        public bool Present => _visibility.Count > 0;

        public static NativeSymbolMeasurement Read(Document doc, IEnumerable<ElementId> ids)
        {
            var result = new NativeSymbolMeasurement();
            foreach (var id in ids)
            {
                var element = doc.GetElement(id);
                if (element == null) continue;
                result._visibility.Add(element.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM)?.AsInteger() != 0);
                if (element is TextNote note)
                {
                    result._text = note.Text;
                    result._textPosition = note.Coord;
                    var height = doc.GetElement(note.GetTypeId())?.get_Parameter(BuiltInParameter.TEXT_SIZE);
                    if (height != null) result._textHeight = U.ToMm(height.AsDouble());
                }
                else if (element is CurveElement line) result._curves.Add(new CurveMeasurement(line.GeometryCurve));
                else if (element is FilledRegion region)
                    result._curves.AddRange(region.GetBoundaries().SelectMany(loop => loop).Select(curve => new CurveMeasurement(curve)));
            }
            return result;
        }

        public bool Matches(ResolvedSymbol symbol, bool twoD, double xShift, double yShift, double shortTolerance, bool visible)
        {
            if (!Present || (symbol.Visible != null && _visibility.Any(v => v != visible))) return false;
            if (symbol.Kind == "text")
                return _text == symbol.Text && _textPosition != null && _textPosition.DistanceTo(U.P(symbol.Center[0] + xShift, symbol.Center[1] + yShift, 0)) <= U.Mm(0.5)
                    && _textHeight.HasValue && Math.Abs(_textHeight.Value - symbol.TextHeight) <= 0.1;
            var expected = FamilyBuilder.ExpectedSymbolCurves(symbol, twoD, xShift, yShift, shortTolerance).Select(curve => new CurveMeasurement(curve)).ToList();
            if (expected.Count != _curves.Count) return false;
            var remaining = _curves.ToList();
            foreach (var curve in expected)
            {
                int match = remaining.FindIndex(curve.Matches);
                if (match < 0) return false;
                remaining.RemoveAt(match);
            }
            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// Converts a spec into detached display data for the Three.js preview (Z-up, mm).
    /// One scene per type so the UI can switch types without re-evaluating formulas in JavaScript.
    /// </summary>
    public static class PreviewScene
    {
        private static JArray Arr(IEnumerable<double[]> pts) => new JArray(pts.Select(p => new JArray(p)));

        private static JObject Section(ResolvedSection sec)
        {
            var o = new JObject { ["s"] = new JArray(sec.S) };
            if (sec.Poly != null) o["poly"] = Arr(sec.Poly);
            return o;
        }

        /// <summary>Detached display data for one resolved solid; field names match geom.js resolveScene.</summary>
        public static JObject ToJson(ResolvedSolid r, MaterialSpec mat)
        {
            var o = new JObject
            {
                ["id"] = r.Id,
                ["sourceId"] = r.SourceId,
                ["kind"] = r.Kind,
                ["void"] = r.IsVoid,
                ["color"] = r.IsVoid ? "#FF5A5A" : (mat?.Color ?? "#B0B0B0"),
                ["opacity"] = r.IsVoid ? 0.25 : 1.0 - (mat?.Transparency ?? 0) / 100.0,
                ["material"] = r.Material,
                ["min"] = new JArray(r.Min),
                ["max"] = new JArray(r.Max),
            };
            if (r.RotAxis >= 0 && Math.Abs(r.RotDeg) > 1e-9)
                o["rotate"] = new JObject { ["axis"] = "xyz"[r.RotAxis].ToString(), ["about"] = new JArray(r.RotAbout), ["deg"] = r.RotDeg };
            switch (r.Kind)
            {
                case SolidKinds.Box:
                    if (r.Fillet > 0) o["fillet"] = r.Fillet;
                    if (r.BoxLocalMin != null)
                    {
                        o["boxMin"] = new JArray(r.BoxLocalMin);
                        o["boxMax"] = new JArray(r.BoxLocalMax);
                    }
                    break;
                case SolidKinds.Cylinder:
                case SolidKinds.Polygon:
                    o["axis"] = r.Axis; o["radius"] = r.Radius; o["center"] = new JArray(r.Center);
                    o["range"] = new JArray(r.RangeStart, r.RangeEnd);
                    if (r.InnerRadius > 0) o["innerRadius"] = r.InnerRadius;
                    if (r.Kind == SolidKinds.Polygon) { o["sides"] = r.Sides; o["vertices"] = Arr(r.Points); }
                    break;
                case SolidKinds.Extrude:
                    o["plane"] = r.Plane; o["range"] = new JArray(r.RangeStart, r.RangeEnd);
                    o["profile"] = Arr(r.Points);
                    if (r.Holes != null && r.Holes.Count > 0) o["holes"] = new JArray(r.Holes.Select(Arr));
                    break;
                case SolidKinds.Revolve:
                    o["axis"] = r.Axis; o["center"] = new JArray(r.Center); o["profile"] = Arr(r.Points);
                    o["angle"] = new JArray(r.AngleStart, r.AngleEnd);
                    break;
                case SolidKinds.Loft:
                    o["sections"] = new JArray(r.Sections.Select(Section));
                    o["bottom"] = new JArray(r.LoftBottom); o["top"] = new JArray(r.LoftTop);
                    break;
                case SolidKinds.Sweep:
                    o["path"] = Arr(r.Path); o["bend"] = r.Bend;
                    if (r.Points != null) o["profile"] = Arr(r.Points);
                    else if (r.ProfileSize != null) o["size"] = new JArray(r.ProfileSize);
                    else { o["radius"] = r.Radius; if (r.InnerRadius > 0) o["innerRadius"] = r.InnerRadius; }
                    break;
                case SolidKinds.SweptBlend:
                    o["path"] = Arr(r.Path);
                    o["start"] = Section(r.Sections[0]); o["end"] = Section(r.Sections[1]);
                    break;
            }
            return o;
        }

        /// <summary>Plan symbols for the preview; field names match geom.js.</summary>
        private static JArray Symbols(FamilySpec spec, TypeSpec t, SpecResolver res)
        {
            var arr = new JArray();
            // A generic annotation is drawn in printed mm: the preview shows it at 1:50.
            double k = PlanSymbols.AsAnnotation(spec) ? PlanSymbols.AnnotationPreviewScale : 1;
            JArray P(double[] p) => new JArray(p.Select(v => v * k));
            foreach (var y in Visibility.ResolveAll(spec, res))
            {
                var o = new JObject { ["kind"] = y.Kind };
                if (y.Id != null) o["id"] = y.Id;
                if (y.Points != null) { o["points"] = new JArray(y.Points.Select(P)); o["closed"] = y.Closed; }
                if (y.Kind == "arc") { o["center"] = P(y.Center); o["radius"] = y.Radius * k; o["a0"] = y.A0; o["a1"] = y.A1; }
                if (y.Kind == "text") { o["center"] = P(y.Center); o["text"] = y.Text; o["height"] = y.TextHeight; }
                if (y.Detail != null) o["detail"] = new JArray(y.Detail);
                if (y.Visible != null) { o["visible"] = y.Visible; o["hidden"] = !Visibility.IsOn(spec, t, y.Visible); }
                arr.Add(o);
            }
            return arr;
        }

private static JArray ConnectorsJson(FamilySpec spec, SpecResolver res)
        {
            var arr = new JArray();
            foreach (var c in Connectors.ResolveAll(spec, res))
            {
                var o = new JObject { ["domain"] = c.Domain, ["shape"] = c.Shape, ["at"] = new JArray(c.At), ["dir"] = new JArray(c.Dir) };
                if (c.Id != null) o["id"] = c.Id;
                if (c.System != null) o["system"] = c.System;
                if (c.Label != null) o["label"] = c.Label;
                if (c.Flow != null) o["flow"] = c.Flow;
                if (c.Diameter > 0) o["diameter"] = c.Diameter;
                if (c.Width > 0) { o["width"] = c.Width; o["height"] = c.Height; }
                if (c.Angle.HasValue) o["angle"] = c.Angle.Value;
                arr.Add(o);
            }
            return arr;
        }

                public static JObject Build(FamilySpec spec)
        {
            var colors = spec.Materials.ToDictionary(m => m.Name, m => m, StringComparer.OrdinalIgnoreCase);
            var scenes = new JObject();
            foreach (var t in spec.Types)
            {
                var res = new SpecResolver(spec, t);
                var objs = new JArray();
                foreach (var s in spec.Solids)
                {
                    List<ResolvedSolid> copies;
                    try { copies = res.ResolveAll(s); } catch (FormatException) { continue; }
                    colors.TryGetValue(s.Material ?? "", out var mat);
                    bool on = Visibility.IsOn(spec, t, s.Visible);
                    foreach (var r in copies)
                    {
                        var o = ToJson(r, mat);
                        if (s.Detail != null) o["detail"] = new JArray(s.Detail);
                        if (s.Views != null) o["views"] = new JArray(s.Views);
                        if (s.Visible != null) { o["visible"] = s.Visible; o["hidden"] = !on; }
                        objs.Add(o);
                    }
                }
                foreach (var n in spec.Nested ?? new List<NestedSpec>())
                {
                    if (n?.Spec == null) continue;
                    var subColors = n.Spec.Materials.ToDictionary(m => m.Name, m => m, StringComparer.OrdinalIgnoreCase);
                    List<ResolvedSolid> parts;
                    try { parts = Nested.ResolveAll(new FamilySpec { Nested = new List<NestedSpec> { n } }, res); } catch (FormatException) { continue; }
                    foreach (var r in parts)
                    {
                        subColors.TryGetValue(r.Material ?? "", out var mat);
                        // Geometry stays in the component's own coordinates (drawn with the nest transform);
                        // min/max are the placed bounds, lmin/lmax the local box.
                        var o = ToJson(r.Local, mat);
                        o["id"] = r.Id;
                        if (r.Hidden) o["hidden"] = true;
                        o["lmin"] = o["min"]; o["lmax"] = o["max"];
                        o["min"] = new JArray(r.Min); o["max"] = new JArray(r.Max);
                        o["nest"] = new JObject { ["id"] = n.Id, ["at"] = new JArray(r.NestAt), ["rotation"] = r.NestRotation };
                        if (r.NestRadialAxis >= 0)
                        {
                            o["nest"]["radialAxis"] = "xyz"[r.NestRadialAxis].ToString();
                            o["nest"]["radialDeg"] = r.NestRadialDeg;
                        }
                        objs.Add(o);
                    }
                }
                var planes = new JArray();
                if (spec.Mode == SpecModes.Parametric)
                    foreach (var p in spec.Planes)
                    {
                        try { planes.Add(new JObject { ["name"] = p.Name, ["axis"] = p.Axis, ["offset"] = res.PlaneOffset(p.Name) }); }
                        catch (FormatException) { }
                    }
                scenes[t.Name] = new JObject
                {
                    ["objects"] = objs,
                    ["symbols"] = Symbols(spec, t, res),
                    ["connectors"] = ConnectorsJson(spec, res),
                    ["planes"] = planes,
                    ["values"] = JObject.FromObject(res.Values),
                    ["symbolOnly"] = PlanSymbols.SymbolOnly(spec),
                };
            }
            return new JObject
            {
                ["name"] = spec.Name,
                ["mode"] = spec.Mode,
                ["types"] = new JArray(spec.Types.Select(t => t.Name)),
                ["scenes"] = scenes,
            };
        }
    }
}

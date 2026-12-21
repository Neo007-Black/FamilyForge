using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Resolves nested families: their parameter values from the host, and their parts placed in the host.</summary>
    public static class Nested
    {
        public sealed class Spot
        {
            public double[] at;
            public double rot;
            public int radialAxis = -1;
            public double radialDeg;
        }
        public const int MaxPlacements = 50;

        public static bool HasPhysicalSolid(FamilySpec host) =>
            (host.Nested ?? new List<NestedSpec>()).Any(n => n?.Spec?.Solids?.Any(s => !s.IsVoid) == true);

        /// <summary>The component's numeric and Yes/No values for one host type. Materials are associated in Revit.</summary>
        public static TypeSpec SubType(NestedSpec n, SpecResolver host)
        {
            var t = new TypeSpec { Name = n.Spec?.Types?.FirstOrDefault()?.Name ?? "Default", Values = new Dictionary<string, JToken>() };
            var first = n.Spec?.Types?.FirstOrDefault();
            if (first?.Values != null) foreach (var kv in first.Values) t.Values[kv.Key] = kv.Value;
            if (n.Values == null || n.Spec == null) return t;
            foreach (var kv in n.Values)
            {
                var p = n.Spec.Parameters.FirstOrDefault(x => string.Equals(x.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                if (p?.Kind == ParamKinds.YesNo && kv.Value?.Type == JTokenType.String)
                    t.Values[p.Name] = host.IsVisible(kv.Value.Value<string>().Trim());
                else if (p != null && SpecResolver.IsNumericKind(p.Kind))
                    t.Values[p.Name] = host.Eval(kv.Value, allowPlanes: false);
            }
            return t;
        }

        /// <summary>
        /// Revit refuses a type parameter whose formula uses an instance parameter, so every formula parameter that
        /// depends (directly or through other formulas) on an instance parameter becomes an instance parameter too.
        /// </summary>
        public static void PropagateInstance(FamilySpec s)
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                var inst = new HashSet<string>(s.Parameters.Where(x => x.Instance).Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var p in s.Parameters.Where(x => !x.Instance && !string.IsNullOrWhiteSpace(x.Formula)))
                    if (Expr.Identifiers(p.Formula).Any(inst.Contains)) { p.Instance = true; changed = true; }
            }
        }

        /// <summary>Every part of every nested family, placed in host coordinates. Ids are "handle/knob", "handle#2/knob", …</summary>
        public static List<ResolvedSolid> ResolveAll(FamilySpec host, SpecResolver hostRes)
        {
            var list = new List<ResolvedSolid>();
            foreach (var n in host.Nested ?? new List<NestedSpec>())
            {
                if (n?.Spec == null) continue;
                var sub = new SpecResolver(n.Spec, SubType(n, hostRes));
                var parts = new List<ResolvedSolid>();
                foreach (var s in n.Spec.Solids)
                {
                    bool hidden = !sub.IsVisible(s.Visible);
                    var copies = sub.ResolveAll(s);
                    foreach (var part in copies) part.Hidden = hidden;
                    parts.AddRange(copies);
                }
                var spots = Spots(n, hostRes);
                for (int k = 0; k < spots.Count; k++)
                {
                    var spot = spots[k];
                    var at = spot.at;
                    var rot = spot.rot;
                    string prefix = n.Id + (k == 0 ? "" : "#" + (k + 1));
                    foreach (var r0 in parts)
                    {
                        var r = Clone(r0);
                        r.Id = prefix + "/" + r0.Id;
                        r.NestId = n.Id; r.NestAt = at; r.NestRotation = rot; r.Local = r0;
                        r.NestRadialAxis = spot.radialAxis; r.NestRadialDeg = spot.radialDeg;
                        Place(r0.Min, r0.Max, at, rot, out r.Min, out r.Max, spot.radialAxis, spot.radialDeg);
                        list.Add(r);
                    }
                }
            }
            return list;
        }

        /// <summary>Every insertion point and rotation, with placement repeats expanded (copy k at at + k × step).</summary>
        public static List<Spot> Spots(NestedSpec n, SpecResolver hostRes)
        {
            var list = new List<Spot>();
            foreach (var pl in n.Placements)
            {
                var at = new[] { 0, 1, 2 }.Select(i => pl.At != null && i < pl.At.Count ? hostRes.Bound(pl.At[i]) : 0.0).ToArray();
                double rot = pl.Rotation == null ? 0 : hostRes.Eval(pl.Rotation, allowPlanes: false);
                int count = 1; var step = new double[3];
                if (pl.Repeat != null)
                {
                    count = (int)Math.Round(hostRes.Eval(pl.Repeat.Count, false));
                    if (count < 1 || count > 200) throw new FormatException($"Nested '{n.Id}': placement 'repeat.count' must be 1-200 (it is {count}).");
                    if (pl.Repeat.IsCircular)
                    {
                        var (ax, center, stepDeg) = hostRes.CircularRepeatParams(pl.Repeat, $"Nested '{n.Id}'");
                        for (int k = 0; k < count; k++)
                        {
                            double deg = stepDeg * k;
                            list.Add(new Spot { at = SpecResolver.RotatePoint3D(at, ax, center, deg),
                                rot = ax == 2 ? rot + deg : rot, radialAxis = ax == 2 ? -1 : ax, radialDeg = ax == 2 ? 0 : deg });
                        }
                        continue;
                    }
                    for (int i = 0; i < 3; i++) step[i] = pl.Repeat.Step != null && i < pl.Repeat.Step.Count ? hostRes.Eval(pl.Repeat.Step[i], false) : 0;
                }
                for (int k = 0; k < count; k++) list.Add(new Spot { at = new[] { at[0] + step[0] * k, at[1] + step[1] * k, at[2] + step[2] * k }, rot = rot });
            }
            return list;
        }

        /// <summary>Bounding box of a box rotated about z by deg, then moved to at.</summary>
        public static void Place(double[] min, double[] max, double[] at, double deg, out double[] pmin, out double[] pmax, int radialAxis = -1, double radialDeg = 0)
        {
            pmin = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            pmax = new[] { double.MinValue, double.MinValue, double.MinValue };
            foreach (var x in new[] { min[0], max[0] })
                foreach (var y in new[] { min[1], max[1] })
                    foreach (var z in new[] { min[2], max[2] })
                    {
                        var point = SpecResolver.RotatePoint3D(new[] { x, y, z }, 2, new double[3], deg);
                        if (radialAxis >= 0) point = SpecResolver.RotatePoint3D(point, radialAxis, new double[3], radialDeg);
                        for (int i = 0; i < 3; i++)
                        {
                            pmin[i] = Math.Min(pmin[i], point[i] + at[i]);
                            pmax[i] = Math.Max(pmax[i], point[i] + at[i]);
                        }
                    }
            for (int i = 0; i < 3; i++) { pmin[i] = Math.Round(pmin[i], 6); pmax[i] = Math.Round(pmax[i], 6); }
        }

        private static ResolvedSolid Clone(ResolvedSolid r)
        {
            var c = (ResolvedSolid)r.GetType().GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(r, null);
            c.Min = (double[])r.Min.Clone(); c.Max = (double[])r.Max.Clone();
            return c;
        }

        /// <summary>Checks for the nested families of a host spec (errors are prefixed with the component id).</summary>
        public static void Validate(FamilySpec s, ValidationResult r)
        {
            if (s.Nested == null || s.Nested.Count == 0) return;
            var ids = new HashSet<string>(s.Solids.Select(x => x.Id ?? ""), StringComparer.OrdinalIgnoreCase);
            foreach (var n in s.Nested)
            {
                if (n == null) continue;
                string label = $"Nested '{n.Id}'";
                if (string.IsNullOrWhiteSpace(n.Id)) { r.Errors.Add("A nested family has no 'id'."); continue; }
                if (!ids.Add(n.Id)) r.Errors.Add($"{label}: the id is already used by another part.");
                if (n.Spec == null) { r.Errors.Add($"{label}: 'spec' is required."); continue; }
                // One exception: a generated array family (line based) holds the item it arrays (see LineArrays).
                if (n.Spec.Nested != null && n.Spec.Nested.Count > 0 && !LineArrays.IsArrayFamily(n.Spec))
                    r.Errors.Add($"{label}: nested families can't contain further nested families.");
                if (string.IsNullOrWhiteSpace(n.Spec.Name)) n.Spec.Name = n.Id;
                if (string.IsNullOrWhiteSpace(n.Spec.Category)) n.Spec.Category = "Generic Models";
                if (string.IsNullOrWhiteSpace(n.Spec.Mode)) n.Spec.Mode = SpecModes.Complex;
                var sub = SpecValidator.Validate(n.Spec);
                r.Errors.AddRange(sub.Errors.Select(e => $"{label}: {e}"));
                r.Warnings.AddRange(sub.Warnings.Where(w => !w.Contains("will not flex")).Select(w => $"{label}: {w}"));
                if (n.Placements == null || n.Placements.Count == 0) r.Errors.Add($"{label}: add at least one placement ('at': [x, y, z]).");
                else if (n.Placements.Count > MaxPlacements) r.Errors.Add($"{label}: at most {MaxPlacements} placements.");
                foreach (var pl in n.Placements ?? new List<PlacementSpec>())
                    if (pl.At == null || pl.At.Count != 3) r.Errors.Add($"{label}: each placement needs 'at': [x, y, z].");

                foreach (var kv in n.Values ?? new Dictionary<string, JToken>())
                {
                    var p = n.Spec.Parameters.FirstOrDefault(x => string.Equals(x.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                    if (p == null) { r.Errors.Add($"{label}: 'values' sets '{kv.Key}', which the component doesn't have."); continue; }
                    if (p.Kind == ParamKinds.Material)
                    {
                        string hostParam = kv.Value?.Type == JTokenType.String ? kv.Value.Value<string>() : null;
                        if (!s.Parameters.Any(x => x.Kind == ParamKinds.Material && string.Equals(x.Name, hostParam, StringComparison.OrdinalIgnoreCase)))
                            r.Errors.Add($"{label}: '{kv.Key}' must name a material parameter of this family.");
                    }
                    else if (p.Kind == ParamKinds.YesNo)
                    {
                        string hostParam = kv.Value?.Type == JTokenType.String ? kv.Value.Value<string>().Trim() : null;
                        if (!s.Parameters.Any(x => x.Kind == ParamKinds.YesNo && string.Equals(x.Name, hostParam, StringComparison.OrdinalIgnoreCase)))
                            r.Errors.Add($"{label}: '{kv.Key}' must name a Yes/No parameter of this family.");
                        if (!string.IsNullOrWhiteSpace(p.Formula))
                            r.Errors.Add($"{label}: clear the formula on '{kv.Key}' so the parent family can drive it.");
                    }
                    else if (!SpecResolver.IsNumericKind(p.Kind)) r.Errors.Add($"{label}: only length, number, angle, integer, Yes/No and material parameters can be driven ('{kv.Key}' is {p.Kind}).");
                }
                if (r.Errors.Count > 0) continue;
                foreach (var t in s.Types)
                {
                    try { ResolveAll(new FamilySpec { Nested = new List<NestedSpec> { n } }, new SpecResolver(s, t)); }
                    catch (FormatException e) { r.Errors.Add($"{label}, type '{t.Name}': {e.Message}"); break; }
                }
            }
            // A component's fallback (built too, placed when it can't be) must stand on its own in this host.
            foreach (var n in s.Nested.Where(x => x?.Fallback != null).ToList())
            {
                var alone = new FamilySpec
                {
                    Name = s.Name, Category = s.Category, Mode = s.Mode, Parameters = s.Parameters, Materials = s.Materials,
                    Planes = s.Planes, Types = s.Types, Solids = new List<SolidSpec>(), Nested = new List<NestedSpec> { n.Fallback },
                };
                var fr = new ValidationResult();
                Validate(alone, fr);
                r.Errors.AddRange(fr.Errors.Select(e => $"Fallback of '{n.Id}': {e}"));
            }
        }
    }
}

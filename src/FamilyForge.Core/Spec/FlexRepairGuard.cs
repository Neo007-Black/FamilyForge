using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Protects the existing design while allowing its constraints and nesting to be repaired.</summary>
    public static class FlexRepairGuard
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        public static List<string> Check(FamilySpec before, FamilySpec after)
        {
            var errors = new List<string>();
            if (before.Category != after.Category || before.BuiltInCategory != after.BuiltInCategory ||
                before.TemplateKind != after.TemplateKind || before.WorkPlaneBased != after.WorkPlaneBased ||
                before.AlwaysVertical != after.AlwaysVertical || before.Shared != after.Shared)
                errors.Add("Keep the existing category, family template and hosting settings.");
            if (!before.Types.Select(t => t.Name).SequenceEqual(after.Types.Select(t => t.Name), Names))
                errors.Add("Keep all existing family types in their original order and with their original names.");
            if (!SameJson(before.Lookups, after.Lookups))
                errors.Add("Keep the original lookup table columns and every manufacturer's size row.");

            var main = new HashSet<string>(ParametricDesign.MainInputs(before), Names);
            foreach (var p in before.Parameters)
            {
                var revised = after.Parameters.FirstOrDefault(q => Names.Equals(p.Name, q.Name));
                if (revised == null || p.Kind != revised.Kind || p.Min != revised.Min || p.Max != revised.Max)
                {
                    errors.Add($"Keep parameter '{p.Name}', its unit kind and its declared safe range.");
                    continue;
                }
                if (main.Contains(p.Name) && (FlexTestValues.IsDriven(after, revised) || !SameValue(p.Value, revised.Value)))
                    errors.Add($"Keep '{p.Name}' editable with its original default value.");
            }

            foreach (var type in before.Types)
            {
                var revisedType = after.Types.FirstOrDefault(t => Names.Equals(t.Name, type.Name));
                if (revisedType == null) continue;
                var originalValues = new SpecResolver(before, type);
                var revisedValues = new SpecResolver(after, revisedType);
                foreach (var name in main.Concat(type.Values.Keys).Distinct(Names))
                {
                    double? a = originalValues.Lookup(name), b = revisedValues.Lookup(name);
                    bool same = a.HasValue ? b.HasValue && Math.Abs(a.Value - b.Value) < 1e-6
                        : !type.Values.TryGetValue(name, out var raw) || (revisedType.Values.TryGetValue(name, out var value) && SameValue(raw, value));
                    if (!same) errors.Add($"Keep the original size value of '{name}' in type '{type.Name}'.");
                }
            }

            var original = new SpecResolver(before, before.Types.FirstOrDefault());
            var repaired = new SpecResolver(after, after.Types.FirstOrDefault());
            var parts = Parts(before, original);
            var candidates = Parts(after, repaired);
            foreach (var group in parts.GroupBy(p => p.Id, Names))
            {
                var matching = candidates.Where(p => Names.Equals(p.Id, group.Key)).ToList();
                if (group.Count() != matching.Count || group.Any(p => !TakeMatch(matching, p)))
                    errors.Add($"Preserve the reference shape, openings, position, material and copy count of part '{group.Key}' at the original default size. Keep its leaf solid ID when moving it into a nested family.");
            }
            foreach (var added in candidates.Select(p => p.Id).Distinct(Names).Except(parts.Select(p => p.Id), Names))
                errors.Add($"Unexpected new part '{added}'. Keep the original physical parts and their IDs.");

            var originalConnectors = Connectors.ResolveAll(before, original);
            var revisedConnectors = Connectors.ResolveAll(after, repaired);
            if (originalConnectors.Count != revisedConnectors.Count || originalConnectors.Any(c => !revisedConnectors.Any(d =>
                Names.Equals(c.Id, d.Id) && c.Domain == d.Domain && c.System == d.System && c.Shape == d.Shape &&
                Near(c.At, d.At, 0.25) && Near(c.Dir, d.Dir, 0.005) && Near(new[] { c.Diameter, c.Width, c.Height }, new[] { d.Diameter, d.Width, d.Height }, 0.25))))
                errors.Add("Keep every MEP connector's original default position, orientation, domain and size in the host.");

            foreach (var dimension in before.DrawingDims ?? new List<DrawingDim>())
                if (!(after.DrawingDims ?? new List<DrawingDim>()).Any(d => Names.Equals(d.Label, dimension.Label) && Math.Abs(d.Value - dimension.Value) < 1e-6))
                    errors.Add($"Keep the reference drawing dimension '{dimension.Label}' ({dimension.Value} mm). Update its measurement path if the part moves into a nested family.");
            var newChecks = SizeCheck.Run(after);
            foreach (var dimension in SizeCheck.Run(before).Where(d => d.Ok))
                if (!newChecks.Any(d => Names.Equals(d.Label, dimension.Label) && d.Ok))
                    errors.Add($"The reference dimension '{dimension.Label}' matched before repair and must still match.");
            return errors;
        }

        /// <summary>Confirm the dependency graph actually changes each part, using declared sizes and sampled main inputs.</summary>
        public static List<string> CheckMotion(FamilySpec spec, IEnumerable<string> main)
        {
            var first = spec.Types.FirstOrDefault() ?? new TypeSpec { Name = "Default" };
            var baseline = Parts(spec, new SpecResolver(spec, first))
                .GroupBy(p => p.LogicalId, Names).ToDictionary(g => g.Key, g => g.ToList(), Names);
            var fixedParts = new HashSet<string>(baseline.Keys, Names);
            var probes = spec.Types.Skip(1).ToList();
            foreach (var parameter in spec.Parameters.Where(p => main.Contains(p.Name, Names)))
            {
                if (!FlexTestValues.TryValue(first, parameter, out double original)) continue;
                foreach (double value in FlexTestValues.Candidates(spec, parameter, original).Where(v => Math.Abs(v - original) > 1e-9))
                {
                    var probe = new TypeSpec { Name = parameter.Name + " = " + value, Values = new Dictionary<string, JToken>(first.Values, Names) };
                    probe.Values[parameter.Name] = FlexTestValues.Token(parameter, value);
                    probes.Add(probe);
                }
            }
            foreach (var probe in probes)
            {
                if (fixedParts.Count == 0) break;
                try
                {
                    var parts = Parts(spec, new SpecResolver(spec, probe)).GroupBy(p => p.LogicalId, Names)
                        .ToDictionary(g => g.Key, g => g.ToList(), Names);
                    foreach (string id in fixedParts.ToList())
                    {
                        if (!parts.TryGetValue(id, out var matching) || matching.Count != baseline[id].Count ||
                            baseline[id].Any(p => !TakeMatch(matching, p)))
                            fixedParts.Remove(id);
                    }
                }
                catch (FormatException) { /* An out-of-range sample may be invalid; native flex checks report those separately. */ }
            }
            return fixedParts.Select(id => $"Part '{id}' stays the same at every sampled main size. Make its geometry or location actually respond to the main drivers.").ToList();
        }

        private static bool SameJson(object a, object b) => a == null || b == null ? a == b : JToken.DeepEquals(JToken.FromObject(a), JToken.FromObject(b));

        private static bool SameValue(JToken a, JToken b) => SpecResolver.TryNumber(a, out var x) && SpecResolver.TryNumber(b, out var y)
            ? Math.Abs(x - y) < 1e-6 : JToken.DeepEquals(a, b);

        private static bool Near(double[] a, double[] b, double tolerance) => a.Length == b.Length &&
            a.Zip(b, (x, y) => Math.Abs(x - y) <= tolerance).All(v => v);

        private static bool TakeMatch(List<Part> candidates, Part original)
        {
            int index = candidates.FindIndex(original.Matches);
            if (index < 0) return false;
            candidates.RemoveAt(index);
            return true;
        }

        private static List<Part> Parts(FamilySpec spec, SpecResolver resolver)
        {
            var result = new List<Part>();
            foreach (var solid in spec.Solids)
                foreach (var copy in resolver.ResolveAll(solid))
                {
                    copy.Hidden = !resolver.IsVisible(solid.Visible);
                    result.Add(new Part(copy, spec.Materials));
                }
            foreach (var r in Nested.ResolveAll(spec, resolver))
                result.Add(new Part(r, spec.Nested.First(n => Names.Equals(n.Id, r.NestId)).Spec.Materials));
            return result;
        }

        private sealed class Part
        {
            public string Id { get; }
            public string LogicalId { get; }
            private readonly ResolvedSolid _shape;
            private readonly List<double[]> _points = new List<double[]>();
            private readonly List<double> _dimensions = new List<double>();
            private readonly double _tolerance;
            private readonly string _appearance;

            public Part(ResolvedSolid part, IEnumerable<MaterialSpec> materials)
            {
                _shape = part.Local ?? part;
                Id = _shape.SourceId;
                LogicalId = part.NestId == null ? Id : part.NestId + "/" + Id;
                var material = materials?.FirstOrDefault(m => Names.Equals(m.Name, _shape.Material));
                _appearance = material == null ? null : material.Color?.ToUpperInvariant() + "/" + material.Transparency;
                double size = _shape.Size.Max();
                _tolerance = Math.Max(0.05, Math.Min(1, size * 0.005));
                var r = _shape;

                void World(double[] point)
                {
                    if (r.RotAxis >= 0) point = SpecResolver.RotatePoint3D(point, r.RotAxis, r.RotAbout, r.RotDeg);
                    if (part.NestAt != null)
                    {
                        point = SpecResolver.RotatePoint3D(point, 2, new double[3], part.NestRotation);
                        if (part.NestRadialAxis >= 0)
                            point = SpecResolver.RotatePoint3D(point, part.NestRadialAxis, new double[3], part.NestRadialDeg);
                        point = point.Zip(part.NestAt, (x, y) => x + y).ToArray();
                    }
                    _points.Add(point);
                }

                void OnPlane(int[] uv, int axis, double u, double v, double h)
                {
                    var pt = new double[3];
                    pt[uv[0]] = u; pt[uv[1]] = v; pt[axis] = h;
                    World(pt);
                }

                void LocalProfile(IEnumerable<double[]> profile)
                {
                    var list = profile?.ToList() ?? new List<double[]>();
                    _dimensions.Add(list.Count);
                    foreach (var point in list) _dimensions.AddRange(point);
                }

                switch (r.Kind)
                {
                    case SolidKinds.Box:
                        foreach (double x in new[] { r.BoxMin[0], r.BoxMax[0] })
                            foreach (double y in new[] { r.BoxMin[1], r.BoxMax[1] })
                                foreach (double z in new[] { r.BoxMin[2], r.BoxMax[2] }) World(new[] { x, y, z });
                        _dimensions.Add(r.Fillet);
                        break;
                    case SolidKinds.Cylinder:
                    case SolidKinds.Polygon:
                    {
                        int axis = SpecResolver.AxisIndex(r.Axis);
                        int[] uv = SpecResolver.OtherAxes(axis);
                        foreach (double h in new[] { r.RangeStart, r.RangeEnd })
                        {
                            OnPlane(uv, axis, r.Center[0], r.Center[1], h);
                            if (r.Points != null)
                                foreach (var p in r.Points) OnPlane(uv, axis, r.Center[0] + p[0], r.Center[1] + p[1], h);
                        }
                        _dimensions.AddRange(new[] { r.Radius, r.InnerRadius, (double)r.Sides });
                        break;
                    }
                    case SolidKinds.Extrude:
                    {
                        int axis = SpecResolver.NormalAxis(r.Plane);
                        int[] uv = SpecResolver.PlaneAxes(r.Plane);
                        var loops = new List<List<double[]>> { r.Points };
                        loops.AddRange(r.Holes ?? new List<List<double[]>>());
                        _dimensions.Add(loops.Count);
                        foreach (var loop in loops)
                        {
                            _dimensions.Add(loop.Count);
                            foreach (var p in loop)
                            {
                                OnPlane(uv, axis, p[0], p[1], r.RangeStart);
                                OnPlane(uv, axis, p[0], p[1], r.RangeEnd);
                                _dimensions.Add(p.Length > 2 ? p[2] : 0);
                            }
                        }
                        break;
                    }
                    case SolidKinds.Revolve:
                    {
                        int axis = SpecResolver.AxisIndex(r.Axis);
                        int[] uv = SpecResolver.OtherAxes(axis);
                        double sweep = r.AngleEnd - r.AngleStart;
                        _dimensions.AddRange(new[] { sweep, r.TubeRadius, r.TubeInner, r.TubeBend });
                        foreach (var p in r.Points)
                        {
                            OnPlane(uv, axis, r.Center[0], r.Center[1], p[1]);
                            _dimensions.Add(p[0]);
                            if (Math.Abs(sweep) < 359.999)
                                foreach (double angle in new[] { r.AngleStart, r.AngleStart + sweep / 2, r.AngleEnd })
                                {
                                    double a = angle * Math.PI / 180;
                                    OnPlane(uv, axis, r.Center[0] + p[0] * Math.Cos(a), r.Center[1] + p[0] * Math.Sin(a), p[1]);
                                }
                        }
                        break;
                    }
                    case SolidKinds.Loft:
                        foreach (var section in r.Sections)
                        {
                            var s = section.S;
                            if (section.Poly != null)
                                foreach (var p in section.Poly)
                                {
                                    World(new[] { p[0], p[1], s[4] });
                                    _dimensions.Add(p[2]);
                                }
                            else
                            {
                                foreach (double x in new[] { s[0] - s[2] / 2, s[0] + s[2] / 2 })
                                    foreach (double y in new[] { s[1] - s[3] / 2, s[1] + s[3] / 2 }) World(new[] { x, y, s[4] });
                                _dimensions.Add(s[5]);
                            }
                            _dimensions.Add(section.Poly?.Count ?? 0);
                        }
                        break;
                    case SolidKinds.Sweep:
                    case SolidKinds.SweptBlend:
                        foreach (var point in r.Path) World(point);
                        _dimensions.AddRange(new[] { r.Radius, r.InnerRadius, r.Bend });
                        if (r.ProfileSize != null) _dimensions.AddRange(r.ProfileSize);
                        LocalProfile(r.Points);
                        foreach (var section in r.Sections ?? new List<ResolvedSection>())
                        {
                            _dimensions.AddRange(section.S);
                            LocalProfile(section.Poly);
                        }
                        break;
                }
            }

            public bool Matches(Part other)
            {
                if (_shape.Kind != other._shape.Kind || _shape.IsVoid != other._shape.IsVoid ||
                    _shape.Hidden != other._shape.Hidden || !Names.Equals(_shape.Material, other._shape.Material) ||
                    _appearance != other._appearance ||
                    (_shape.InnerRadius > 0) != (other._shape.InnerRadius > 0) ||
                    (_shape.TubeInner > 0) != (other._shape.TubeInner > 0) ||
                    !Near(_dimensions.ToArray(), other._dimensions.ToArray(), _tolerance) ||
                    _points.Count != other._points.Count) return false;

                // Box and regular polygon vertices may start at a different corner after moving to local coordinates.
                if (_shape.Kind == SolidKinds.Box || _shape.Kind == SolidKinds.Polygon)
                {
                    var remaining = other._points.ToList();
                    foreach (var point in _points)
                    {
                        int index = remaining.FindIndex(p => Near(point, p, _tolerance));
                        if (index < 0) return false;
                        remaining.RemoveAt(index);
                    }
                    return true;
                }
                return _points.Zip(other._points, (a, b) => Near(a, b, _tolerance)).All(v => v);
            }
        }
    }
}

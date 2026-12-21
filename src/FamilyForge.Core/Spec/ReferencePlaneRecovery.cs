using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Restores omitted planes when their axes and offsets can be recovered from the spec.</summary>
    internal static class ReferencePlaneRecovery
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        public static void Restore(FamilySpec spec, ValidationResult result)
        {
            if (spec.EditExisting || TwoD.Is2D(spec)) return;

            var declared = new HashSet<string>(spec.Planes.Select(p => p.Name), Names);
            var parameters = new HashSet<string>(spec.Parameters.Select(p => p.Name), Names);
            var lengths = new HashSet<string>(spec.Parameters.Where(p => p.Kind == ParamKinds.Length).Select(p => p.Name), Names);
            var references = new Dictionary<string, HashSet<int>>(Names);

            void Record(IEnumerable<JToken> coordinates, int axis)
            {
                if (coordinates == null) return;
                foreach (var token in coordinates)
                {
                    if (token?.Type != JTokenType.String) continue;
                    string name = token.Value<string>().Trim();
                    if (name.Length == 0 || !char.IsLetter(name[0]) ||
                        !name.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '_')) continue;
                    if (declared.Contains(name) || parameters.Contains(name) || BuiltInPlanes.TryGet(name, out _)) continue;
                    if (!references.TryGetValue(name, out var axes)) references[name] = axes = new HashSet<int>();
                    axes.Add(axis);
                }
            }

            foreach (var part in spec.Solids)
            {
                switch (part.Kind)
                {
                    case SolidKinds.Box:
                        Record(part.X, 0);
                        Record(part.Y, 1);
                        Record(part.Z, 2);
                        break;
                    case SolidKinds.Cylinder:
                    case SolidKinds.Polygon:
                        int axis = SpecResolver.AxisIndex(part.Axis ?? "z");
                        var transverse = SpecResolver.OtherAxes(axis);
                        Record(part.Range, axis);
                        Record(part.Center?.Take(1), transverse[0]);
                        Record(part.Center?.Skip(1).Take(1), transverse[1]);
                        break;
                    case SolidKinds.Extrude:
                        var profileAxes = SpecResolver.PlaneAxes(part.Plane ?? "xy");
                        Record(part.Range, SpecResolver.NormalAxis(part.Plane ?? "xy"));
                        var profiles = new[] { part.Profile }.Concat(part.Holes ?? Enumerable.Empty<List<List<JToken>>>());
                        foreach (var profile in profiles.Where(p => p != null))
                        foreach (var point in profile.Where(p => p != null))
                        {
                            Record(point.Take(1), profileAxes[0]);
                            Record(point.Skip(1).Take(1), profileAxes[1]);
                        }
                        break;
                }
            }

            var recovered = new List<PlaneSpec>();
            foreach (var reference in references.Where(r => r.Value.Count == 1))
            {
                string name = reference.Key;
                int axis = reference.Value.Single();
                string expression = FindOffset(spec, lengths, name, axis);
                if (expression == null) continue;
                recovered.Add(new PlaneSpec { Name = name, Axis = "xyz"[axis].ToString(), Offset = expression });
                result.Fixes.Add($"Restored reference plane '{name}' using offset {expression}.");
            }
            spec.Planes.AddRange(recovered);
        }

        private static string FindOffset(FamilySpec spec, HashSet<string> lengths, string name, int axis)
        {
            var stems = name.EndsWith(" Axis", StringComparison.OrdinalIgnoreCase)
                ? new[] { name, name.Substring(0, name.Length - 5) }
                : new[] { name };
            var positionParameters = stems.SelectMany(stem => new[] { stem + " Offset", stem + " Position" })
                .Where(lengths.Contains).ToList();
            if (positionParameters.Count != 0)
                return positionParameters.Count == 1 ? positionParameters[0] : null;

            bool left = Names.Equals(name, "Left"), right = Names.Equals(name, "Right");
            bool front = Names.Equals(name, "Front"), back = Names.Equals(name, "Back");
            if (!(axis == 0 && (left || right) || axis == 1 && (front || back))) return null;

            string opposite = left ? "Right" : right ? "Left" : front ? "Back" : "Front";
            string center = axis == 0 ? "Center (Left/Right)" : "Center (Front/Back)";
            bool centered = spec.Equalities.Any(eq => eq?.Count == 3 && Names.Equals(eq[1], center) &&
                (Names.Equals(eq[0], name) && Names.Equals(eq[2], opposite) ||
                 Names.Equals(eq[0], opposite) && Names.Equals(eq[2], name)));
            var dimensions = spec.Dimensions.Where(d => Names.Equals(d.From, name) || Names.Equals(d.To, name)).ToList();
            string span = axis == 0 ? "Width" : "Depth";
            bool negative = left || front;
            if (dimensions.Count > 0)
            {
                if (dimensions.Count != 1) return null;
                var dimension = dimensions[0];
                string other = Names.Equals(dimension.From, name) ? dimension.To : dimension.From;
                if (!Names.Equals(other, opposite) || string.IsNullOrWhiteSpace(dimension.Param)) return null;
                span = dimension.Param;
                var oppositePlane = spec.Planes.FirstOrDefault(p => Names.Equals(p.Name, opposite) && p.Axis == "xyz"[axis].ToString());
                if (!centered && lengths.Contains(span) && oppositePlane?.Offset != null &&
                    (oppositePlane.Offset.Type == JTokenType.String || SpecResolver.TryNumber(oppositePlane.Offset, out _)))
                {
                    string offset = oppositePlane.Offset.Type == JTokenType.String
                        ? oppositePlane.Offset.Value<string>()
                        : oppositePlane.Offset.ToString(Newtonsoft.Json.Formatting.None);
                    return $"({offset}) {(negative ? "-" : "+")} ({span})";
                }
            }

            // Hosted families can use the host face as their depth origin. An existing opposite side may also indicate an off-center origin.
            if (!centered && (spec.Planes.Any(p => Names.Equals(p.Name, opposite)) ||
                axis == 1 && spec.TemplateKind != null && spec.TemplateKind != "non hosted"))
                return null;
            return lengths.Contains(span) ? $"{(negative ? "-" : "")}({span}) / 2" : null;
        }
    }
}

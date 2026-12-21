using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public static class HardwareNesting
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private static string Words(string name) => Regex.Replace(Regex.Replace(name ?? "", "([a-z])([A-Z])", "$1 $2"), "[^a-zA-Z0-9]+", " ").ToLowerInvariant();

        private static bool Nut(string name) => Regex.IsMatch(Words(name), @"\b(?:nuts?|hexnuts?|locknuts?|jamnuts?|wingnuts?|capnuts?|flangenuts?|packingnuts?)\b");
        private static bool Wheel(string name) => Regex.IsMatch(Words(name), @"\b(?:hand\s*wheel|wheel\s*(?:rim|hub|spoke|ring|crown)|spokes?)\b");
        private static bool Nut(SolidSpec s) => Nut(s.ComponentRole) || Nut(s.Id);
        private static bool Wheel(SolidSpec s) => !Nut(s) && (Wheel(s.ComponentRole) || Wheel(s.Id));
        private static bool Stem(SolidSpec s) => !Nut(s) &&
            Regex.IsMatch(Words(s.ComponentRole) + " " + Words(s.Id), @"\b(?:stem|packing|gland)\b");

        public static List<string> Check(FamilySpec spec)
        {
            var errors = new List<string>();
            if (spec.EditExisting || TwoD.Is2D(spec)) return errors;
            bool accessory = Fittings.IsAccessory(spec) || Names.Equals(spec.BuiltInCategory, "OST_PipeAccessory") ||
                             Names.Equals(spec.BuiltInCategory, "OST_DuctAccessory");

            var referenceNuts = new HashSet<string>(Names);
            var referenceWheel = new HashSet<string>(Names);
            foreach (var part in spec.ImageParts ?? new List<ImagePart>())
            {
                if (Nut(part.Part)) referenceNuts.UnionWith(part.Ids ?? new List<string>());
                else if (accessory && Wheel(part.Part)) referenceWheel.UnionWith(part.Ids ?? new List<string>());
            }
            bool IsNut(SolidSpec s) => Nut(s) || referenceNuts.Contains(s.Id);
            bool IsWheel(SolidSpec s) => !IsNut(s) && (Wheel(s) || referenceWheel.Contains(s.Id));

            foreach (var solid in spec.Solids)
            {
                if (solid.IsVoid && solid.Repeat?.IsCircular == true && !SpecResolver.TryNumber(solid.Repeat.Count, out _))
                    errors.Add($"Circular cutter '{solid.Id}' has a variable count. Use a parameter-driven cut profile or explicitly modeled manufacturer size layouts so inactive voids cannot cut the family.");
                if (solid.IsVoid) continue;
                if (IsNut(solid)) errors.Add($"Nut '{solid.Id}' must be a separate nested nut family (componentRole: nut). Reuse the same child for identical nuts.");
                if (accessory && IsWheel(solid)) errors.Add($"Handwheel part '{solid.Id}' must belong to the complete nested handwheel, with its rim, hub and spokes in one child family.");
                if (accessory && Stem(solid) && !IsWheel(solid))
                    errors.Add($"Stem or packing part '{solid.Id}' must belong to a linked nested stem/packing assembly.");
            }

            var wheelComponents = new List<NestedSpec>();
            foreach (var n in spec.Nested ?? new List<NestedSpec>())
            {
                if (n?.Spec == null) continue;
                var solids = n.Spec.Solids.Where(s => !s.IsVoid).ToList();
                bool nut = Nut(n.ComponentRole) || Nut(n.Id) || Nut(n.Spec.Name) || referenceNuts.Contains(n.Id);
                var nutParts = solids.Where(IsNut).ToList();
                if (nutParts.Count > 0 && !nut && solids.Any(s => !IsNut(s)))
                    errors.Add($"Nut parts {string.Join(", ", nutParts.Select(s => s.Id))} in '{n.Id}' need their own nested nut family, separate from other hardware.");
                if (nut && solids.Any(IsWheel))
                    errors.Add($"Nested nut '{n.Id}' contains handwheel geometry. Use separate nested nut and handwheel families.");
                if (spec.Mode == SpecModes.Parametric && (nut || nutParts.Count > 0) && n.Spec.Mode != SpecModes.Parametric)
                    errors.Add($"Nested nut '{n.Id}' must be parametric and link its dimensions to the host parameters.");
                if (accessory && !nut && (Wheel(n.ComponentRole) || Wheel(n.Id) || Wheel(n.Spec.Name) || referenceWheel.Contains(n.Id) || solids.Any(IsWheel)))
                    wheelComponents.Add(n);
            }
            if (accessory && wheelComponents.Count > 1)
            {
                // A spoke-only or rim-only child means one physical wheel was split into separate host families.
                var fragments = wheelComponents.Where(n => !Names.Equals(n.ComponentRole, "handwheel") &&
                    (Regex.IsMatch(Words(n.Id), @"\b(?:spoke|rim|hub|ring|crown)\b") ||
                     n.Spec.Solids.All(s => Regex.IsMatch(Words(s.Id), @"\b(?:spoke|rim|hub|ring|crown)\b")))).ToList();
                if (fragments.Count > 0)
                    errors.Add("Combine the handwheel rim, hub and spoke fragments into the complete nested handwheel family. Use a separate nested handwheel for each distinct physical wheel.");
            }
            foreach (var n in wheelComponents)
                if (spec.Mode == SpecModes.Parametric && n.Spec.Mode != SpecModes.Parametric)
                    errors.Add($"Nested handwheel '{n.Id}' must use the parent-linked parametric family method.");
            return errors;
        }

        /// <summary>Make a faithful nested seed for a legacy nut or a circularly repeated solid. Its coordinates are
        /// the original host coordinates, so the insertion at the host origin preserves every feature.</summary>
        public static NestedSpec Seed(FamilySpec host, SolidSpec original)
        {
            var resolver = new SpecResolver(host, host.Types.FirstOrDefault());
            var json = JObject.FromObject(original);
            json.Remove("repeat");
            // Plane references are local to the host. Transfer their expressions to the seed before collecting inputs.
            foreach (var token in json.Descendants().OfType<JValue>().Where(t => t.Type == JTokenType.String).ToList())
            {
                var name = token.Value<string>();
                if (BuiltInPlanes.TryGet(name, out _)) token.Replace(new JValue(0));
                else if (host.Planes.FirstOrDefault(p => Names.Equals(p.Name, name)) is PlaneSpec plane)
                    token.Replace(plane.Offset.DeepClone());
            }
            var solid = json.ToObject<SolidSpec>();
            var used = new HashSet<string>(json.Descendants().OfType<JValue>().Where(t => t.Type == JTokenType.String)
                .SelectMany(t => Expr.Identifiers(t.Value<string>()).Concat(new[] { t.Value<string>() })), Names);
            var child = new FamilySpec { Name = host.Name + " " + original.Id, Category = "Generic Models", Mode = host.Mode,
                Solids = new List<SolidSpec> { solid }, Types = new List<TypeSpec> { new TypeSpec { Name = "Default" } } };
            var values = new Dictionary<string, JToken>(Names);
            var material = host.Materials.FirstOrDefault(m => Names.Equals(m.Name, original.Material));
            if (material != null)
            {
                child.Materials.Add(JObject.FromObject(material).ToObject<MaterialSpec>());
                if (material.Param != null) used.Add(material.Param);
            }
            foreach (var p in host.Parameters.Where(p => used.Contains(p.Name)))
            {
                if (!SpecResolver.IsNumericKind(p.Kind) && p.Kind != ParamKinds.YesNo && p.Kind != ParamKinds.Material) continue;
                var cp = JObject.FromObject(p).ToObject<ParamSpec>();
                cp.Formula = null;
                cp.Min = cp.Max = null;
                cp.Instance = p.Kind != ParamKinds.Material && host.Mode == SpecModes.Parametric;
                if (SpecResolver.IsNumericKind(p.Kind)) cp.Value = new JValue(resolver.Lookup(p.Name) ?? 0);
                else if (p.Kind == ParamKinds.YesNo) cp.Value = new JValue(resolver.IsVisible(p.Name));
                child.Parameters.Add(cp);
                values[p.Name] = new JValue(p.Name);
            }
            return new NestedSpec { Id = original.Id, ComponentRole = Nut(original) ? "nut" : null, Spec = child, Values = values,
                Placements = new List<PlacementSpec> { new PlacementSpec { At = new List<JToken> { 0, 0, 0 }, Repeat = original.Repeat } } };
        }

        /// <summary>Legacy direct nuts and variable radial seed geometry are built as linked nested components.</summary>
        public static FamilySpec Prepare(FamilySpec input, bool nestedComponent = false)
        {
            if (input.EditExisting || TwoD.Is2D(input)) return input;
            var convert = input.Solids.Where(s => !s.IsVoid && ((!nestedComponent && Nut(s)) || input.Mode == SpecModes.Parametric &&
                s.Repeat?.IsCircular == true && !SpecResolver.TryNumber(s.Repeat.Count, out _))).ToList();
            if (convert.Count == 0) return input;
            var spec = input.Clone();
            if (spec.Nested == null) spec.Nested = new List<NestedSpec>();
            foreach (var solid in spec.Solids.Where(s => convert.Any(x => Names.Equals(x.Id, s.Id))).ToList())
            {
                spec.Nested.Add(Seed(input, solid));
                spec.Solids.Remove(solid);
            }
            return spec;
        }
    }
}

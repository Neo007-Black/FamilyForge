using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Recover editable nested inputs without changing the component at its reference size.</summary>
    public static class NestedParameterLinks
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        public static bool HasAssociation(FamilySpec host, ParamSpec child, JToken value)
        {
            if (child == null || value?.Type != JTokenType.String || SpecResolver.TryNumber(value, out _)) return false;
            string expression = value.Value<string>().Trim();
            string directName = expression.StartsWith("[", StringComparison.Ordinal) && expression.EndsWith("]", StringComparison.Ordinal)
                ? expression.Substring(1, expression.Length - 2) : expression;
            var direct = host.Parameters.FirstOrDefault(p => Names.Equals(p.Name, directName));
            if (direct != null) return Names.Equals(direct.Kind, child.Kind);
            return Expr.Identifiers(expression).Any(name => host.Parameters.Any(p =>
                SpecResolver.IsNumericKind(p.Kind) && Names.Equals(p.Name, name)));
        }

        public static void Recover(FamilySpec host, ValidationResult result)
        {
            if (host.Mode != SpecModes.Parametric || host.EditExisting || TwoD.Is2D(host) ||
                host.Nested == null || host.Nested.Count == 0 || !UniqueNames(host)) return;
            var originalParameters = new List<ParamSpec>(host.Parameters);
            var main = new HashSet<string>(ParametricDesign.MainInputs(host), Names);
            bool all = host.ParameterControl == "all";
            foreach (var component in host.Nested) RecoverComponent(component);
            Nested.PropagateInstance(host);

            void RecoverComponent(NestedSpec component)
            {
                var child = component?.Spec;
                if (child == null || child.EditExisting || TwoD.Is2D(child)) return;
                // A parametric parent must be able to associate the editable child sketch dimensions.
                if (child.Mode != SpecModes.Parametric)
                {
                    child.Mode = SpecModes.Parametric;
                    result.Fixes.Add($"Nested '{component.Id}': enabled parametric child mode.");
                }
                SpecValidator.Normalize(child, new ValidationResult());
                if (!UniqueNames(child)) return;
                if (LineArrays.IsArrayFamily(child)) Recover(child, result);
                var values = new Dictionary<string, JToken>(Names);
                foreach (var kv in component.Values ?? new Dictionary<string, JToken>()) values[kv.Key] = kv.Value;
                var parentDefault = new SpecResolver(host, host.Types.FirstOrDefault());
                ImportHostInputs(host, component, values, parentDefault, result);
                var roots = ParametricDesign.Roots(child, child.Solids.SelectMany(ParametricDesign.GeometryTokens)
                    .Concat((child.Nested ?? new List<NestedSpec>()).SelectMany(n =>
                        (n.Values ?? new Dictionary<string, JToken>()).Values.Concat(n.Placements.Select(p => JToken.FromObject(p))))));
                var childDefault = new SpecResolver(child, child.Types.FirstOrDefault());

                // A local formula or lookup output already derives from its independent child inputs. Revit
                // cannot associate a calculated child parameter directly, so keep the formula and link its roots.
                foreach (var parameter in child.Parameters.Where(p => SpecResolver.IsNumericKind(p.Kind) && FlexTestValues.IsDriven(child, p)))
                    if (values.Remove(parameter.Name)) result.Fixes.Add($"Nested '{component.Id}': kept the local calculation for '{parameter.Name}' and will link its inputs.");

                foreach (var parameter in child.Parameters.Where(p => roots.Contains(p.Name)))
                {
                    values.TryGetValue(parameter.Name, out JToken old);
                    bool associated = HasAssociation(host, parameter, old) && CanResolve(host, parameter, old, respectBounds: false);
                    var mappedRoots = associated ? ParametricDesign.Roots(host, new[] { old }, allowPlanes: false) : new HashSet<string>(Names);
                    if (associated && (mappedRoots.Count == 0 || all || mappedRoots.IsSubsetOf(main)))
                    {
                        parameter.Instance = true;
                        continue;
                    }

                    // Preserve the actual reference value, including an explicit literal placement override.
                    double? nominal = childDefault.Lookup(parameter.Name);
                    if (old != null)
                    {
                        try { nominal = parentDefault.Eval(old, allowPlanes: false); }
                        catch (FormatException) { }
                    }
                    if (!nominal.HasValue || double.IsNaN(nominal.Value) || double.IsInfinity(nominal.Value)) continue;
                    double size = nominal.Value;

                    var roles = GeometryRoles(child, parameter.Name);
                    var candidates = originalParameters.Where(p => Names.Equals(p.Kind, parameter.Kind) &&
                        DrivesMain(host, p, main, all))
                        .Select(p => new { Parameter = p, Score = MatchScore(component, parameter, p, roles) })
                        .Where(p => all ? p.Score >= 1000 : parameter.Kind == ParamKinds.Length || p.Score >= 100)
                        .OrderByDescending(p => p.Score).ThenByDescending(p => main.Contains(p.Parameter.Name)).ToList();

                    string binding = null;
                    string chosen = null;
                    int chosenScore = 0;
                    string widerBinding = null, widerSource = null;
                    int widerScore = 0;
                    foreach (var candidate in candidates)
                    {
                        string source = candidate.Parameter.Name;
                        if (!parentDefault.Lookup(source).HasValue) continue;
                        double original = parentDefault.Lookup(source).Value;
                        if (Math.Abs(size - original) < 1e-8 && (Math.Abs(size) > 1e-9 || candidate.Score >= 100)) binding = Reference(source);
                        else if (parameter.Kind == ParamKinds.Length && Math.Abs(original) > 1e-9 && Math.Abs(size) > 1e-9)
                            binding = $"{Reference(source)} * {Number(size / original)}";
                        else if (parameter.Kind == ParamKinds.Integer && candidate.Score >= 1000)
                            binding = $"{Reference(source)} + ({Number(size - original)})";
                        else if ((parameter.Kind == ParamKinds.Angle || parameter.Kind == ParamKinds.Number) && candidate.Score >= 1000 && Math.Abs(original) > 1e-9)
                            binding = $"{Reference(source)} * {Number(size / original)}";
                        if (binding != null && CanResolve(host, parameter, new JValue(binding))) { chosen = source; chosenScore = candidate.Score; break; }
                        if (binding != null && widerBinding == null && CanResolve(host, parameter, new JValue(binding), respectBounds: false))
                        {
                            widerBinding = binding;
                            widerSource = source;
                            widerScore = candidate.Score;
                        }
                        binding = null;
                    }

                    if (binding == null && widerBinding != null)
                    {
                        binding = widerBinding;
                        chosen = widerSource;
                        chosenScore = widerScore;
                        var sizes = host.Types.Select(t => new SpecResolver(host, t).Eval(new JValue(binding), allowPlanes: false)).ToList();
                        if (parameter.Min.HasValue) parameter.Min = Math.Min(parameter.Min.Value, sizes.Min());
                        if (parameter.Max.HasValue) parameter.Max = Math.Max(parameter.Max.Value, sizes.Max());
                        result.Warnings.Add($"Nested '{component.Id}': expanded the local range of '{parameter.Name}' to cover the declared parent sizes.");
                    }

                    // A named dimensionless scale is also a legitimate parent size control for a length.
                    if (binding == null && !all && parameter.Kind == ParamKinds.Length && Math.Abs(size) > 1e-9)
                    {
                        var scale = originalParameters.FirstOrDefault(p => p.Kind == ParamKinds.Number && main.Contains(p.Name) &&
                            Words(p.Name).Contains("scale") && Math.Abs(parentDefault.Lookup(p.Name) ?? 0) > 1e-9);
                        if (scale != null)
                        {
                            string formula = $"{Reference(scale.Name)} * {Number(size / parentDefault.Lookup(scale.Name).Value)}";
                            if (CanResolve(host, parameter, new JValue(formula))) { binding = formula; chosen = scale.Name; }
                        }
                    }

                    if (binding == null)
                    {
                        // All-manual mode exposes missing independent inputs in the host. A fixed datum, angle
                        // or count without a corresponding size control is linked to a calculated constant.
                        bool selected = (host.MainParameters ?? new List<string>()).Contains(parameter.Name, Names) &&
                            !host.Parameters.Any(p => Names.Equals(p.Name, parameter.Name));
                        bool independent = all || main.Count == 0 || selected;
                        string name = selected ? parameter.Name : UniqueName(host, component.Id, parameter.Name);
                        var promoted = new ParamSpec { Name = name, Kind = parameter.Kind, Value = new JValue(size),
                            Instance = independent, Formula = independent ? null : Number(size), Min = parameter.Min, Max = parameter.Max };
                        host.Parameters.Add(promoted);
                        if (independent)
                        {
                            main.Add(name);
                            if (!all) originalParameters.Add(promoted);
                            parentDefault = new SpecResolver(host, host.Types.FirstOrDefault());
                        }
                        binding = Reference(name);
                        result.Fixes.Add($"Nested '{component.Id}': associated '{parameter.Name}' with parent parameter '{name}' ({(independent ? "editable" : "fixed reference value")}).");
                    }
                    else
                    {
                        result.Fixes.Add($"Nested '{component.Id}': associated '{parameter.Name}' with '{binding}'.");
                        if (!Names.Equals(binding, Reference(chosen)) || chosenScore < 1000)
                            result.Warnings.Add($"Nested '{component.Id}': inferred '{parameter.Name}' from '{chosen}' at the original design size. Review the relation against any manufacturer size table.");
                    }
                    values[parameter.Name] = new JValue(binding);
                    parameter.Instance = true;
                }
                if (values.Count > 0 || component.Values != null) component.Values = values;
                Nested.PropagateInstance(child);
                if (component.Fallback != null) RecoverComponent(component.Fallback);
            }
        }

        private static bool UniqueNames(FamilySpec spec) => spec.Parameters != null && spec.Planes != null &&
            spec.Parameters.All(p => p != null && !string.IsNullOrWhiteSpace(p.Name)) &&
            spec.Parameters.Select(p => p.Name).Distinct(Names).Count() == spec.Parameters.Count &&
            spec.Planes.All(p => p != null && !string.IsNullOrWhiteSpace(p.Name)) &&
            spec.Planes.Select(p => p.Name).Distinct(Names).Count() == spec.Planes.Count;

        /// <summary>AI specifications sometimes use a parent's named dimension directly in local geometry.
        /// Introduce the matching child input and explicit value association when the parent declaration is known.</summary>
        private static void ImportHostInputs(FamilySpec host, NestedSpec component, Dictionary<string, JToken> values,
            SpecResolver parent, ValidationResult result)
        {
            var child = component.Spec;
            var used = new HashSet<string>(Names);
            void Read(JToken token, bool allowPlanes)
            {
                if (token is JObject obj)
                    foreach (var property in obj.Properties().Where(p => p.Name != "axis" && p.Name != "plane" && p.Name != "kind")) Read(property.Value, allowPlanes);
                else if (token is JArray array) foreach (var item in array) Read(item, allowPlanes);
                else if (token?.Type == JTokenType.String)
                {
                    string text = token.Value<string>().Trim();
                    if (allowPlanes && (BuiltInPlanes.TryGet(text, out _) || child.Planes.Any(p => Names.Equals(p.Name, text)))) return;
                    if (host.Parameters.Any(p => Names.Equals(p.Name, text)) || values.ContainsKey(text)) used.Add(text);
                    used.UnionWith(Expr.Identifiers(text));
                }
            }
            foreach (var token in child.Solids.SelectMany(ParametricDesign.GeometryTokens)) Read(token, true);
            foreach (var plane in child.Planes) Read(plane.Offset, false);
            foreach (var parameter in child.Parameters.Where(p => !string.IsNullOrWhiteSpace(p.Formula))) Read(new JValue(parameter.Formula), false);
            foreach (var dimension in child.Dimensions) used.Add(dimension.Param);
            foreach (string name in used.Where(n => !string.IsNullOrWhiteSpace(n) && !child.Parameters.Any(p => Names.Equals(p.Name, n))).ToList())
            {
                values.TryGetValue(name, out JToken mapping);
                string sourceName = mapping?.Type == JTokenType.String ? mapping.Value<string>().Trim().Trim('[', ']') : name;
                var source = host.Parameters.FirstOrDefault(p => Names.Equals(p.Name, sourceName) && SpecResolver.IsNumericKind(p.Kind));
                if (source == null) continue;
                mapping = mapping ?? new JValue(Reference(source.Name));
                double nominal;
                try { nominal = parent.Eval(mapping, allowPlanes: false); }
                catch (FormatException) { continue; }
                child.Parameters.Add(new ParamSpec { Name = name, Kind = source.Kind, Value = new JValue(nominal), Instance = true });
                values[name] = mapping;
                result.Fixes.Add($"Nested '{component.Id}': declared child input '{name}' from parent parameter '{source.Name}'.");
            }
            foreach (string unused in values.Keys.Where(name => !used.Contains(name) && !child.Parameters.Any(p => Names.Equals(p.Name, name))).ToList())
            {
                values.Remove(unused);
                result.Fixes.Add($"Nested '{component.Id}': removed obsolete association '{unused}' because the child has no such input.");
            }
        }

        private static bool CanResolve(FamilySpec host, ParamSpec child, JToken value, bool respectBounds = true)
        {
            foreach (var type in host.Types)
            {
                double v;
                try { v = new SpecResolver(host, type).Eval(value, allowPlanes: false); }
                catch (FormatException) { return false; }
                if (double.IsNaN(v) || double.IsInfinity(v) || respectBounds &&
                    (child.Min.HasValue && v < child.Min.Value - 1e-6 || child.Max.HasValue && v > child.Max.Value + 1e-6) ||
                    child.Kind == ParamKinds.Integer && Math.Abs(v - Math.Round(v)) > 1e-6) return false;
            }
            return true;
        }

        private static bool DrivesMain(FamilySpec host, ParamSpec parameter, HashSet<string> main, bool all)
        {
            var roots = ParametricDesign.Roots(host, new[] { (JToken)new JValue(parameter.Name) }, allowPlanes: false);
            return roots.Overlaps(main) && (all || roots.IsSubsetOf(main));
        }

        private static string Number(double value) => value.ToString("G15", CultureInfo.InvariantCulture);
        private static string Reference(string name) => Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_ ]*$") ? name : $"[{name}]";
        private static string Key(string name) => Regex.Replace(name ?? "", @"[^\p{L}\p{N}]", "").ToLowerInvariant();

        private static int MatchScore(NestedSpec component, ParamSpec child, ParamSpec parent, HashSet<string> roles)
        {
            string a = Key(child.Name), b = Key(parent.Name);
            if (a == b || Key(component.Id) + a == b || Key(component.Spec.Name) + a == b) return 1000;
            var childWords = Words(child.Name);
            var parentWords = Words(parent.Name);
            int shared = childWords.Intersect(parentWords).Count();
            int score = shared * 100;
            if (roles.Contains("radial") && !roles.Contains("axial") && parentWords.Contains("radial")) score += 50;
            if (roles.Contains("axial") && !roles.Contains("radial") && (parentWords.Contains("length") || parentWords.Contains("axial"))) score += 50;
            if (roles.Contains("radial") && !roles.Contains("axial") && parentWords.Contains("length") && !parentWords.Contains("radial")) score -= 150;
            if (roles.Contains("axial") && !roles.Contains("radial") && parentWords.Contains("radial") && !parentWords.Contains("length")) score -= 150;
            var childTerms = Terms(child.Name);
            var parentTerms = Terms(parent.Name);
            if (childTerms.Overlaps(new[] { "bore", "inner", "id" }))
            {
                if (parentTerms.Overlaps(new[] { "outer", "outside", "od" })) score -= 300;
                if (parentTerms.Contains("shaft") || parentTerms.Overlaps(new[] { "bore", "inner", "id" })) score += 100;
            }
            if (childTerms.Overlaps(new[] { "outer", "outside", "od" }) && parentTerms.Overlaps(new[] { "bore", "inner", "id" })) score -= 300;
            return score;
        }

        private static HashSet<string> GeometryRoles(FamilySpec child, string name)
        {
            var roles = new HashSet<string>(Names);
            void Read(string role, IEnumerable<JToken> tokens)
            {
                if (ParametricDesign.Roots(child, tokens).Contains(name)) roles.Add(role);
            }
            foreach (var solid in child.Solids)
            {
                if (solid.Kind == SolidKinds.Cylinder || solid.Kind == SolidKinds.Polygon || solid.Kind == SolidKinds.Revolve)
                {
                    Read("radial", new[] { solid.Radius, solid.InnerRadius, solid.AcrossFlats, solid.Bend });
                    Read("axial", solid.Range ?? new List<JToken>());
                    if (solid.Kind == SolidKinds.Revolve && solid.Profile != null)
                    {
                        Read("radial", solid.Profile.Select(p => p.ElementAtOrDefault(0)));
                        Read("axial", solid.Profile.Select(p => p.ElementAtOrDefault(1)));
                    }
                }
            }
            return roles;
        }

        private static HashSet<string> Words(string name)
        {
            return new HashSet<string>(Terms(name).Where(w => w.Length > 1 && w != "size" && w != "overall" && w != "nominal")
                .Select(w => new[] { "dia", "diameter", "radius", "bore", "dn", "od", "id" }.Contains(w) ? "radial" : w), Names);
        }

        private static HashSet<string> Terms(string name) => new HashSet<string>(Regex.Split(
            Regex.Replace(name ?? "", "([a-z0-9])([A-Z])", "$1 $2").ToLowerInvariant(), @"[^\p{L}\p{N}]+"), Names);

        private static string UniqueName(FamilySpec host, string componentId, string childName)
        {
            string name = Regex.Replace($"{componentId} {childName}", @"[^\p{L}\p{N}_ ]+", " ");
            name = Regex.Replace(name.Trim(), " +", " ");
            if (name.Length == 0 || !char.IsLetter(name[0]) && name[0] != '_') name = "Nested " + name;
            string unique = name;
            int number = 2;
            while (host.Parameters.Any(p => Names.Equals(p.Name, unique)) || host.Planes.Any(p => Names.Equals(p.Name, unique))) unique = $"{name} {number++}";
            return unique;
        }
    }
}

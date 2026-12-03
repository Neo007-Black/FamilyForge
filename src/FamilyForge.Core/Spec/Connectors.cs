using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    public sealed class ResolvedConnector
    {
        public string Id, Domain, System, Shape, Flow, Label;
        public double[] At;
        /// <summary>Unit vector the connector faces.</summary>
        public double[] Dir;
        public int Axis;          // 0 x, 1 y, 2 z
        public double Diameter, Width, Height;
        /// <summary>Parameter names that drive the size (null when a number).</summary>
        public string DiameterParam, WidthParam, HeightParam;
        /// <summary>Fittings: connector angle in degrees and the parameter that drives it.</summary>
        public double? Angle;
        public string AngleParam;
    }

    /// <summary>MEP connectors shared by the validator, preview and builder.</summary>
    public static class Connectors
    {
        public static readonly string[] Domains = { "duct", "pipe", "electrical", "cabletray", "conduit" };
        public static readonly string[] Directions = { "+x", "-x", "+y", "-y", "+z", "-z" };

        public static void Normalize(FamilySpec s)
        {
            if (s.Connectors == null) return;
            s.Connectors.RemoveAll(c => c == null);
            foreach (var c in s.Connectors)
            {
                c.Domain = (c.Domain ?? "duct").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "");
                if (c.Domain == "cable" || c.Domain == "tray") c.Domain = "cabletray";
                if (c.Domain == "power" || c.Domain == "electric") c.Domain = "electrical";
                if (!(c.Direction is JArray))
                {
                    string d = (c.Direction?.Type == JTokenType.String ? (string)c.Direction : "-z").Trim().ToLowerInvariant();
                    if (d.Length == 1) d = "+" + d;
                    c.Direction = d;
                }
                c.Shape = (c.Shape ?? (c.Width != null && c.Height != null ? "rect" : "round")).Trim().ToLowerInvariant();
                if (c.Shape == "rectangular" || c.Shape == "rectangle") c.Shape = "rect";
                if (c.Shape == "circular" || c.Shape == "circle") c.Shape = "round";
                if (c.Domain == "pipe" || c.Domain == "conduit") c.Shape = "round";
                if (c.Domain == "cabletray") c.Shape = "rect";
                if (c.Flow != null) c.Flow = c.Flow.Trim().ToLowerInvariant();
            }
            if (s.Connectors.Count == 0) s.Connectors = null;
        }

        public static void Validate(FamilySpec s, ValidationResult r)
        {
            if (s.Connectors == null) return;
            if (s.Connectors.Count > 20) r.Errors.Add($"Too many connectors ({s.Connectors.Count}); the limit is 20.");
            var res = new SpecResolver(s, s.Types.FirstOrDefault());
            for (int i = 0; i < s.Connectors.Count; i++)
            {
                var c = s.Connectors[i];
                string label = $"Connector '{c.Id ?? (i + 1).ToString()}'";
                if (!Domains.Contains(c.Domain)) { r.Errors.Add($"{label}: 'domain' must be one of {string.Join(", ", Domains)}."); continue; }
                if (c.Direction is JArray arr ? arr.Count != 3 : !Directions.Contains((string)c.Direction))
                { r.Errors.Add($"{label}: 'direction' must be one of {string.Join(", ", Directions)}, or [dx, dy, dz]."); continue; }
                if (c.Flow != null && c.Flow != "in" && c.Flow != "out" && c.Flow != "bidirectional")
                    r.Errors.Add($"{label}: 'flow' must be in, out or bidirectional.");
                foreach (var t in s.Types)
                {
                    try { Resolve(c, new SpecResolver(s, t), label); }
                    catch (FormatException e) { r.Errors.Add($"Type '{t.Name}': {e.Message}"); break; }
                }
            }
        }

        public static List<ResolvedConnector> ResolveAll(FamilySpec s, SpecResolver res)
        {
            var list = new List<ResolvedConnector>();
            if (s.Connectors == null) return list;
            for (int i = 0; i < s.Connectors.Count; i++)
            {
                try { list.Add(Resolve(s.Connectors[i], res, $"Connector '{s.Connectors[i].Id ?? (i + 1).ToString()}'")); }
                catch (FormatException) { /* reported by the validator */ }
            }
            return list;
        }

        /// <summary>Unit vector of "+x"… or of [dx, dy, dz] expressions.</summary>
        public static double[] Direction(JToken t, SpecResolver res, string label)
        {
            if (t is JArray a)
            {
                if (a.Count != 3) throw new FormatException($"{label}: 'direction' must be [dx, dy, dz].");
                var v = a.Select(x => res.Eval(x, false)).ToArray();
                double len = Math.Sqrt(v.Sum(x => x * x));
                if (len < 1e-9) throw new FormatException($"{label}: 'direction' must not be [0, 0, 0].");
                return v.Select(x => Math.Abs(x / len) < 1e-12 ? 0 : x / len).ToArray();
            }
            string d = (string)t ?? "-z";
            int axis = "xyz".IndexOf(d.Length > 1 ? d[1] : 'z');
            if (axis < 0) throw new FormatException($"{label}: 'direction' must be one of {string.Join(", ", Directions)}, or [dx, dy, dz].");
            double sign = d[0] == '-' ? -1 : 1;
            return new[] { axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0 };
        }

        public static ResolvedConnector Resolve(ConnectorSpec c, SpecResolver res, string label)
        {
            if (c.At == null || c.At.Count != 3) throw new FormatException($"{label}: 'at' must be [x, y, z].");
            var o = new ResolvedConnector
            {
                Id = c.Id, Domain = c.Domain, System = c.System, Shape = c.Shape, Flow = c.Flow, Label = c.Label,
                At = c.At.Select(t => res.Bound(t)).ToArray(),
                Dir = Direction(c.Direction, res, label),
            };
            o.Axis = Enumerable.Range(0, 3).OrderByDescending(i => Math.Abs(o.Dir[i])).First();
            double Size(JToken t, string what, out string param)
            {
                param = t?.Type == JTokenType.String && res.Lookup(((string)t).Trim()) != null ? ((string)t).Trim() : null;
                if (t == null) throw new FormatException($"{label}: '{what}' is required for a {(c.Shape == "rect" ? "rectangular" : "round")} {c.Domain} connector.");
                double v = res.Eval(t, false);
                if (v < 1) throw new FormatException($"{label}: '{what}' must be at least 1 mm.");
                return v;
            }
            if (c.Angle != null)
            {
                o.Angle = res.Eval(c.Angle, false);
                o.AngleParam = c.Angle.Type == JTokenType.String && res.Lookup(((string)c.Angle).Trim()) != null ? ((string)c.Angle).Trim() : null;
            }
            if (c.Domain == "electrical") return o;
            if (c.Shape == "rect")
            {
                o.Width = Size(c.Width, "width", out o.WidthParam);
                o.Height = Size(c.Height, "height", out o.HeightParam);
            }
            else o.Diameter = Size(c.Diameter, "diameter", out o.DiameterParam);
            return o;
        }
    }
}

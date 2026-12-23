using System;
using System.Collections.Generic;
using System.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Evaluate FamilyForge/Revit numeric formulas in millimeters and decimal degrees.</summary>
    public static class Expr
    {
        public static double Eval(string text, Func<string, double?> lookup) => Evaluate(FormulaSyntax.Parse(text), lookup);

        internal static List<string> CheckedIdentifiers(string text) => FormulaSyntax.Identifiers(FormulaSyntax.Parse(text)).ToList();

        /// <summary>All references, including those in branches of a conditional that are not currently selected.</summary>
        public static List<string> Identifiers(string text)
        {
            try { return CheckedIdentifiers(text); }
            catch (FormatException) { return new List<string>(); }
        }

        internal static double Evaluate(FormulaNode node, Func<string, double?> lookup)
        {
            double Value(FormulaNode child) => Evaluate(child, lookup);
            double result;
            switch (node.Op)
            {
                case "number": case "boolean": result = node.Number; break;
                case "pi": result = Math.PI; break;
                case "name": result = lookup(node.Text) ?? throw new FormatException($"Unknown parameter '{node.Text}'"); break;
                case "neg": result = -Value(node.A); break;
                case "+": result = Value(node.A) + Value(node.B); break;
                case "-": result = Value(node.A) - Value(node.B); break;
                case "*": result = Value(node.A) * Value(node.B); break;
                case "/":
                    double denominator = Value(node.B);
                    if (Math.Abs(denominator) < 1e-12) throw new FormatException("Division by zero");
                    result = Value(node.A) / denominator;
                    break;
                case "^": result = Math.Pow(Value(node.A), Value(node.B)); break;
                case "<": result = Value(node.A) < Value(node.B) ? 1 : 0; break;
                case ">": result = Value(node.A) > Value(node.B) ? 1 : 0; break;
                case "=": result = Value(node.A) == Value(node.B) ? 1 : 0; break;
                case "<=": result = Value(node.A) <= Value(node.B) ? 1 : 0; break;
                case ">=": result = Value(node.A) >= Value(node.B) ? 1 : 0; break;
                case "!=": result = Value(node.A) != Value(node.B) ? 1 : 0; break;
                case "function": result = Function(node, Value); break;
                default: throw new FormatException($"Unknown operation '{node.Op}'");
            }
            if (double.IsNaN(result) || double.IsInfinity(result)) throw new FormatException("Formula result is not a finite number");
            return result;
        }

        private static double Function(FormulaNode node, Func<FormulaNode, double> value)
        {
            // IF and logical functions evaluate only the selected branch.
            switch (node.Text)
            {
                case "if": return value(node.A) != 0 ? value(node.B) : value(node.Args[2]);
                case "and": return node.Args.All(a => value(a) != 0) ? 1 : 0;
                case "or": return node.Args.Any(a => value(a) != 0) ? 1 : 0;
                case "not": return value(node.A) == 0 ? 1 : 0;
                case "min": return node.Args.Min(value);
                case "max": return node.Args.Max(value);
                case "clamp": return Math.Max(value(node.B), Math.Min(value(node.A), value(node.Args[2])));
            }
            double x = value(node.A);
            switch (node.Text)
            {
                case "abs": return Math.Abs(x);
                case "sqrt": return Math.Sqrt(x);
                case "sin": return Math.Sin(x * Math.PI / 180);
                case "cos": return Math.Cos(x * Math.PI / 180);
                case "tan": return Math.Tan(x * Math.PI / 180);
                case "asin": return Math.Asin(x) * 180 / Math.PI;
                case "acos": return Math.Acos(x) * 180 / Math.PI;
                case "atan": return Math.Atan(x) * 180 / Math.PI;
                case "log": return Math.Log10(x);
                case "ln": return Math.Log(x);
                case "exp": return Math.Exp(x);
                case "round":
                    double factor = node.Args.Count == 2 ? Math.Pow(10, value(node.B)) : 1;
                    return Math.Round(x * factor, MidpointRounding.AwayFromZero) / factor;
                case "rounddown": return Math.Floor(x + 1e-9);
                case "roundup": return Math.Ceiling(x - 1e-9);
                default: throw new FormatException($"Unknown function '{node.Text}'");
            }
        }
    }
}

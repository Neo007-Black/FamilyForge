using System;
using System.Collections.Generic;
using System.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>Convert the shared numeric syntax to Revit formulas with explicit units and native conditional syntax.</summary>
    public static class FormulaUnits
    {
        public const int Angle = FormulaSyntax.Angle;
        public const int Boolean = FormulaSyntax.Boolean;

        /// <param name="lengthDims">Length exponent, 0 for scalar, Angle for an angle, or Boolean for Yes/No.</param>
        public static string ToRevit(string expr, Func<string, int> lengthDims, int target, Func<string, string> canonicalName = null)
        {
            var node = FormulaSyntax.Parse(expr);
            var writer = new Writer(lengthDims, canonicalName ?? (name => name));
            if (target == Boolean)
            {
                writer.AssignCondition(node);
                return writer.Condition(node);
            }
            writer.Assign(node, target);
            return writer.Emit(node, 0);
        }

        private sealed class Writer
        {
            private readonly Func<string, int> _dimensions;
            private readonly Func<string, string> _names;

            public Writer(Func<string, int> dimensions, Func<string, string> names) { _dimensions = dimensions; _names = names; }

            private int? Dim(FormulaNode n, bool assigned = false)
            {
                switch (n.Op)
                {
                    case "number": return n.ExplicitUnit ?? (assigned ? (int?)n.Unit : null);
                    case "boolean": return Boolean;
                    case "pi": return 0;
                    case "name": return _dimensions(n.Text);
                    case "neg": return Dim(n.A, assigned);
                    case "+": case "-": return Dim(n.A, assigned) ?? Dim(n.B, assigned);
                    case "*": case "/":
                        var a = Dim(n.A, assigned); var b = Dim(n.B, assigned);
                        return a == null && b == null ? (int?)null : (a ?? 0) + (n.Op == "*" ? (b ?? 0) : -(b ?? 0));
                    case "^":
                        var basis = Dim(n.A, assigned);
                        return basis.HasValue && n.B.Op == "number" ? (int)Math.Round(basis.Value * n.B.Number) : (int?)null;
                    case "function":
                        switch (n.Text)
                        {
                            case "if": return Dim(n.B, assigned) ?? Dim(n.Args[2], assigned);
                            case "and": case "or": case "not": return Boolean;
                            case "sin": case "cos": case "tan": case "log": case "ln": case "exp": return 0;
                            case "asin": case "acos": case "atan": return Angle;
                            case "sqrt": var root = Dim(n.A, assigned); return root.HasValue ? root.Value / 2 : (int?)null;
                            case "round": case "roundup": case "rounddown": return assigned ? n.Unit : Dim(n.A);
                            default: return n.Args.Select(x => Dim(x, assigned)).FirstOrDefault(x => x.HasValue);
                        }
                    default: return FormulaSyntax.IsComparison(n.Op) ? Boolean : (int?)null;
                }
            }

            public void AssignCondition(FormulaNode node) => Assign(node, Dim(node) ?? 0);

            public void Assign(FormulaNode n, int target)
            {
                n.Unit = target;
                switch (n.Op)
                {
                    case "number": n.Unit = n.ExplicitUnit ?? (target == Boolean ? 0 : target); break;
                    case "neg": Assign(n.A, target); break;
                    case "+": case "-": Assign(n.A, target); Assign(n.B, target); break;
                    case "*": case "/":
                    {
                        var a = Dim(n.A); var b = Dim(n.B);
                        bool multiply = n.Op == "*";
                        if (a == null && b != null) { Assign(n.A, multiply ? target - b.Value : target + b.Value); Assign(n.B, b.Value); }
                        else if (b == null && a != null) { Assign(n.A, a.Value); Assign(n.B, multiply ? target - a.Value : a.Value - target); }
                        else if (a == null) { Assign(n.A, target); Assign(n.B, 0); }
                        else { Assign(n.A, a.Value); Assign(n.B, b.Value); }
                        break;
                    }
                    case "^":
                        int basis = Dim(n.A) ?? (n.B.Op == "number" && Math.Abs(n.B.Number) > 1e-9 ? (int)Math.Round(target / n.B.Number) : 0);
                        Assign(n.A, basis); Assign(n.B, 0);
                        break;
                    case "function":
                        switch (n.Text)
                        {
                            case "if": AssignCondition(n.A); Assign(n.B, target); Assign(n.Args[2], target); break;
                            case "and": case "or": case "not": foreach (var x in n.Args) AssignCondition(x); break;
                            case "sin": case "cos": case "tan": Assign(n.A, Angle); break;
                            case "asin": case "acos": case "atan": case "log": case "ln": case "exp": Assign(n.A, 0); break;
                            case "sqrt": Assign(n.A, target * 2); break;
                            case "round": case "roundup": case "rounddown":
                                Assign(n.A, target);
                                if (n.Args.Count == 2) Assign(n.B, 0);
                                break;
                            default: foreach (var x in n.Args) Assign(x, target); break;
                        }
                        break;
                    default:
                        if (FormulaSyntax.IsComparison(n.Op))
                        {
                            int unit = Dim(n.A) ?? Dim(n.B) ?? 0;
                            Assign(n.A, unit); Assign(n.B, unit);
                        }
                        break;
                }
            }

            private static int Prec(string op) => FormulaSyntax.IsComparison(op) ? 0 : op == "+" || op == "-" ? 1 :
                op == "*" || op == "/" ? 2 : op == "neg" ? 3 : op == "^" ? 4 : 5;

            private static string Unit(int dimension)
            {
                switch (dimension)
                {
                    case 1: return " mm";
                    case 2: return " mm²";
                    case 3: return " mm³";
                    case Angle: return "°";
                    default: return "";
                }
            }

            public string Condition(FormulaNode n)
            {
                if (Dim(n, true) == Boolean) return Emit(n, 0);
                int unit = Dim(n, true) ?? 0;
                return $"not({Emit(n, 1)} = 0{Unit(unit)})";
            }

            public string Emit(FormulaNode n, int outer)
            {
                string text;
                int prec = Prec(n.Op);
                switch (n.Op)
                {
                    case "number": text = n.Text + Unit(n.Unit); break;
                    case "boolean": return n.Number != 0 ? "1 = 1" : "1 = 0";
                    case "name": text = _names(n.Text); break;
                    case "pi": text = "pi"; break;
                    case "neg": text = "-" + Emit(n.A, prec); break;
                    case "function":
                        text = EmitFunction(n, out int functionPrec); prec = functionPrec; break;
                    case "<=": case ">=": case "!=":
                        return $"not({Emit(n.A, 1)} {(n.Op == "<=" ? ">" : n.Op == ">=" ? "<" : "=")} {Emit(n.B, 1)})";
                    default:
                        int left = n.Op == "^" ? prec + 1 : prec;
                        int right = n.Op == "-" || n.Op == "/" || FormulaSyntax.IsComparison(n.Op) ? prec + 1 : prec;
                        text = Emit(n.A, left) + " " + n.Op + " " + Emit(n.B, right);
                        break;
                }
                return prec < outer ? "(" + text + ")" : text;
            }

            private string EmitFunction(FormulaNode node, out int prec)
            {
                prec = 5;
                switch (node.Text)
                {
                    case "if": return $"if({Condition(node.A)}, {Emit(node.B, 0)}, {Emit(node.Args[2], 0)})";
                    case "and": case "or": return node.Args.Select(Condition).Aggregate((a, b) => $"{node.Text}({a}, {b})");
                    case "not": return $"not({Condition(node.A)})";
                    case "min": case "max":
                        string op = node.Text == "min" ? "<" : ">";
                        return node.Args.Select(a => Emit(a, 0)).Aggregate((a, b) => $"if({a} {op} {b}, {a}, {b})");
                    case "clamp":
                        string x = Emit(node.A, 0), low = Emit(node.B, 0), high = Emit(node.Args[2], 0);
                        string ceiling = $"if({x} < {high}, {x}, {high})";
                        return $"if({ceiling} > {low}, {ceiling}, {low})";
                    case "round": case "roundup": case "rounddown":
                    {
                        int actual = Dim(node.A, true) ?? 0;
                        string arg = actual == 0 ? Emit(node.A, 0) : $"({Emit(node.A, 0)}) / 1{Unit(actual)}";
                        string rounded;
                        if (node.Args.Count == 2)
                        {
                            string factor = $"(10 ^ ({Emit(node.B, 0)}))";
                            rounded = $"round(({arg}) * {factor}) / {factor}";
                            prec = 2;
                        }
                        else rounded = $"{node.Text}({arg})";
                        if (node.Unit != 0)
                        {
                            rounded += $" * 1{Unit(node.Unit)}";
                            prec = 2;
                        }
                        return rounded;
                    }
                    default: return node.Text + "(" + string.Join(", ", node.Args.Select(a => Emit(a, 0))) + ")";
                }
            }
        }
    }
}

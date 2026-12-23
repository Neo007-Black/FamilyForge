using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace FamilyForge.Core.Spec
{
    /// <summary>The numeric formula syntax shared by the spec evaluator and native Revit formula writer.</summary>
    internal sealed class FormulaNode
    {
        public string Op, Text;
        public double Number;
        public int? ExplicitUnit;
        public int Unit;
        public List<FormulaNode> Args = new List<FormulaNode>();
        public FormulaNode A => Args[0];
        public FormulaNode B => Args[1];

        public static FormulaNode Operation(string op, params FormulaNode[] args) => new FormulaNode { Op = op, Args = args.ToList() };
    }

    internal static class FormulaSyntax
    {
        public const int Angle = 100;
        public const int Boolean = 200;
        private static readonly Regex NumberPattern = new Regex(@"^(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant);
        private static readonly Regex UnitPattern = new Regex(@"^(mm|cm|dm|m|in|ft|deg|rad|°|'|""|%)(?:(?:\^?([23]))|([²³]))?(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static FormulaNode Parse(string text)
        {
            var parser = new Parser(text ?? "");
            parser.Space();
            parser.Take("="); // AI sometimes includes the Family Types or Excel formula prefix.
            var result = parser.Comparison();
            parser.Space();
            if (!parser.End) throw new FormatException($"Unexpected '{parser.Rest}' in \"{text}\"");
            return result;
        }

        public static string NumberText(double value) => value.ToString("G15", CultureInfo.InvariantCulture);

        public static IEnumerable<string> Identifiers(FormulaNode node)
        {
            if (node.Op == "name") yield return node.Text;
            foreach (var arg in node.Args)
                foreach (string name in Identifiers(arg)) yield return name;
        }

        public static bool IsComparison(string op) => op == "<" || op == ">" || op == "=" || op == "<=" || op == ">=" || op == "!=";

        private static FormulaNode Call(string name, List<FormulaNode> args)
        {
            string f = name.ToLowerInvariant();
            switch (f)
            {
                case "ceil": case "ceiling": f = "roundup"; break;
                case "floor": f = "rounddown"; break;
                case "log10": f = "log"; break;
            }
            bool valid;
            switch (f)
            {
                case "if": case "clamp": valid = args.Count == 3; break;
                case "and": case "or": case "min": case "max": valid = args.Count >= 2; break;
                case "pow": valid = args.Count == 2; break;
                case "round": valid = args.Count == 1 || args.Count == 2; break;
                case "pi": valid = args.Count == 0; break;
                case "not": case "abs": case "sqrt": case "sin": case "cos": case "tan":
                case "asin": case "acos": case "atan": case "log": case "ln": case "exp":
                case "rounddown": case "roundup": valid = args.Count == 1; break;
                default: throw new FormatException($"Unknown function '{name}'");
            }
            if (!valid) throw new FormatException($"Function '{name}' has an incorrect number of arguments");
            if (f == "pow") return FormulaNode.Operation("^", args[0], args[1]);
            if (f == "pi") return new FormulaNode { Op = "pi" };
            return new FormulaNode { Op = "function", Text = f, Args = args };
        }

        private sealed class Parser
        {
            private readonly string _text;
            private int _index;
            public Parser(string text) { _text = text; }
            public bool End => _index >= _text.Length;
            public string Rest => _text.Substring(_index);
            public void Space() { while (!End && char.IsWhiteSpace(_text[_index])) _index++; }
            public bool Take(string text)
            {
                Space();
                if (!_text.Substring(_index).StartsWith(text, StringComparison.Ordinal)) return false;
                _index += text.Length;
                return true;
            }

            public FormulaNode Comparison()
            {
                var a = Sum();
                foreach (var pair in new[] { ("<=", "<="), (">=", ">="), ("<>", "!="), ("!=", "!="), ("==", "="),
                    ("≤", "<="), ("≥", ">="), ("≠", "!="), ("<", "<"), (">", ">"), ("=", "=") })
                    if (Take(pair.Item1)) return FormulaNode.Operation(pair.Item2, a, Sum());
                return a;
            }

            private FormulaNode Sum()
            {
                var a = Product();
                while (true)
                {
                    if (Take("+")) a = FormulaNode.Operation("+", a, Product());
                    else if (Take("-") || Take("−")) a = FormulaNode.Operation("-", a, Product());
                    else return a;
                }
            }

            private FormulaNode Product()
            {
                var a = Unary();
                while (true)
                {
                    if (Take("*") || Take("×")) a = FormulaNode.Operation("*", a, Unary());
                    else if (Take("/") || Take("÷")) a = FormulaNode.Operation("/", a, Unary());
                    else return a;
                }
            }

            private FormulaNode Unary()
            {
                if (Take("-") || Take("−")) return FormulaNode.Operation("neg", Unary());
                if (Take("+")) return Unary();
                var a = Atom();
                return Take("^") ? FormulaNode.Operation("^", a, Unary()) : a;
            }

            private FormulaNode Atom()
            {
                Space();
                if (End) throw new FormatException("Expression ended early");
                if (Take("("))
                {
                    var value = Comparison();
                    if (!Take(")")) throw new FormatException("Missing ')'");
                    return value;
                }
                char c = _text[_index];
                if (char.IsDigit(c) || c == '.') return ReadNumber();
                if (c == '[')
                {
                    int close = _text.IndexOf(']', _index);
                    if (close < 0) throw new FormatException("Missing ']'");
                    string name = _text.Substring(_index + 1, close - _index - 1).Trim();
                    _index = close + 1;
                    return new FormulaNode { Op = "name", Text = name };
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = _index;
                    while (!End && (char.IsLetterOrDigit(_text[_index]) || _text[_index] == '_' || _text[_index] == ' ' || _text[_index] == '.')) _index++;
                    string name = _text.Substring(start, _index - start).Trim();
                    if (Take("("))
                    {
                        var args = new List<FormulaNode>();
                        if (!Take(")"))
                        {
                            do { args.Add(Comparison()); } while (Take(","));
                            if (!Take(")")) throw new FormatException("Missing ')' or ',' in function arguments");
                        }
                        return Call(name, args);
                    }
                    if (name.Equals("pi", StringComparison.OrdinalIgnoreCase) || name == "π") return new FormulaNode { Op = "pi" };
                    if (name.Equals("true", StringComparison.OrdinalIgnoreCase) || name.Equals("false", StringComparison.OrdinalIgnoreCase))
                        return new FormulaNode { Op = "boolean", Number = name.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1 : 0 };
                    return new FormulaNode { Op = "name", Text = name };
                }
                throw new FormatException($"Unexpected '{c}'");
            }

            private FormulaNode ReadNumber()
            {
                var match = NumberPattern.Match(Rest);
                if (!match.Success || !double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || double.IsInfinity(value))
                    throw new FormatException("Invalid number");
                _index += match.Length;
                var node = new FormulaNode { Op = "number", Text = match.Value, Number = value };
                Space();
                var unit = UnitPattern.Match(Rest);
                if (!unit.Success) return node;
                _index += unit.Length;
                string symbol = unit.Groups[1].Value.ToLowerInvariant();
                int power = unit.Groups[2].Success ? int.Parse(unit.Groups[2].Value, CultureInfo.InvariantCulture)
                    : unit.Groups[3].Value == "²" ? 2 : unit.Groups[3].Value == "³" ? 3 : 1;
                double factor;
                switch (symbol)
                {
                    case "°": case "deg": case "rad":
                        if (power != 1) throw new FormatException("An angle unit cannot have an area or volume exponent");
                        node.ExplicitUnit = Angle;
                        factor = symbol == "rad" ? 180 / Math.PI : 1;
                        break;
                    case "%": node.ExplicitUnit = 0; factor = 0.01; break;
                    default:
                        node.ExplicitUnit = power;
                        factor = Math.Pow(symbol == "mm" ? 1 : symbol == "cm" ? 10 : symbol == "dm" ? 100 : symbol == "m" ? 1000 :
                            symbol == "in" || symbol == "\"" ? 25.4 : 304.8, power);
                        break;
                }
                node.Number *= factor;
                node.Text = NumberText(node.Number);
                return node;
            }
        }
    }
}

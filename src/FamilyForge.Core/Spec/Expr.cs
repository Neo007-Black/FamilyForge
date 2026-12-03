using System;
using System.Collections.Generic;
using System.Globalization;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// Tiny evaluator for Revit-style formulas: + - * / parentheses, unary minus, numbers,
    /// parameter names (spaces allowed, e.g. "Base Height"), and min/max/abs/sqrt, sin/cos/tan (degrees) and Revit's round/rounddown/roundup.
    /// </summary>
    public static class Expr
    {
        public static double Eval(string text, Func<string, double?> lookup)
        {
            var p = new Parser(text ?? "", lookup);
            double v = p.ParseExpr();
            p.SkipWs();
            if (!p.End) throw new FormatException($"Unexpected '{p.Rest}' in \"{text}\"");
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException($"\"{text}\" is not a finite number");
            return v;
        }

        /// <summary>Parameter names referenced by an expression (used for dependency checks).</summary>
        public static List<string> Identifiers(string text)
        {
            var names = new List<string>();
            try { Eval(text, n => { names.Add(n); return 1.0; }); } catch (FormatException) { }
            return names;
        }

        private sealed class Parser
        {
            private readonly string _s;
            private readonly Func<string, double?> _lookup;
            private int _i;
            public Parser(string s, Func<string, double?> lookup) { _s = s; _lookup = lookup; }
            public bool End => _i >= _s.Length;
            public string Rest => _s.Substring(_i);
            public void SkipWs() { while (!End && char.IsWhiteSpace(_s[_i])) _i++; }

            public double ParseExpr()
            {
                double v = ParseTerm();
                while (true)
                {
                    SkipWs();
                    if (End) return v;
                    char c = _s[_i];
                    if (c == '+') { _i++; v += ParseTerm(); }
                    else if (c == '-') { _i++; v -= ParseTerm(); }
                    else return v;
                }
            }

            private double ParseTerm()
            {
                double v = ParseUnary();
                while (true)
                {
                    SkipWs();
                    if (End) return v;
                    char c = _s[_i];
                    if (c == '*') { _i++; v *= ParseUnary(); }
                    else if (c == '/')
                    {
                        _i++;
                        double d = ParseUnary();
                        if (Math.Abs(d) < 1e-12) throw new FormatException("Division by zero");
                        v /= d;
                    }
                    else return v;
                }
            }

            private double ParseUnary()
            {
                SkipWs();
                if (!End && _s[_i] == '-') { _i++; return -ParseUnary(); }
                if (!End && _s[_i] == '+') { _i++; return ParseUnary(); }
                return ParsePrimary();
            }

            private double ParsePrimary()
            {
                SkipWs();
                if (End) throw new FormatException("Expression ended early");
                char c = _s[_i];
                if (c == '(')
                {
                    _i++;
                    double v = ParseExpr();
                    SkipWs();
                    if (End || _s[_i] != ')') throw new FormatException("Missing ')'");
                    _i++;
                    return v;
                }
                if (char.IsDigit(c) || c == '.')
                {
                    int start = _i;
                    while (!End && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                    if (!End && (_s[_i] == 'e' || _s[_i] == 'E'))
                    {
                        _i++;
                        if (!End && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                        while (!End && char.IsDigit(_s[_i])) _i++;
                    }
                    return double.Parse(_s.Substring(start, _i - start), CultureInfo.InvariantCulture);
                }
                if (char.IsLetter(c) || c == '_' || c == '[')
                {
                    string name;
                    if (c == '[')
                    {
                        int close = _s.IndexOf(']', _i);
                        if (close < 0) throw new FormatException("Missing ']'");
                        name = _s.Substring(_i + 1, close - _i - 1).Trim();
                        _i = close + 1;
                    }
                    else
                    {
                        int start = _i;
                        while (!End && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_' || _s[_i] == ' ')) _i++;
                        name = _s.Substring(start, _i - start).Trim();
                    }
                    SkipWs();
                    if (!End && _s[_i] == '(') return ParseCall(name);
                    var val = _lookup(name);
                    if (val == null) throw new FormatException($"Unknown parameter '{name}'");
                    return val.Value;
                }
                throw new FormatException($"Unexpected '{c}'");
            }

            private double ParseCall(string name)
            {
                _i++; // (
                var args = new List<double>();
                SkipWs();
                if (!End && _s[_i] == ')') { _i++; }
                else
                {
                    while (true)
                    {
                        args.Add(ParseExpr());
                        SkipWs();
                        if (End) throw new FormatException("Missing ')'");
                        if (_s[_i] == ',') { _i++; continue; }
                        if (_s[_i] == ')') { _i++; break; }
                        throw new FormatException($"Unexpected '{_s[_i]}'");
                    }
                }
                switch (name.ToLowerInvariant())
                {
                    case "min" when args.Count == 2: return Math.Min(args[0], args[1]);
                    case "max" when args.Count == 2: return Math.Max(args[0], args[1]);
                    case "abs" when args.Count == 1: return Math.Abs(args[0]);
                    case "sqrt" when args.Count == 1: return Math.Sqrt(args[0]);
                    case "sin" when args.Count == 1: return Math.Sin(args[0] * Math.PI / 180);   // angles in degrees, as Revit's sin(Angle)
                    case "cos" when args.Count == 1: return Math.Cos(args[0] * Math.PI / 180);
                    case "tan" when args.Count == 1: return Math.Tan(args[0] * Math.PI / 180);
                    case "round" when args.Count == 1: return Math.Round(args[0], MidpointRounding.AwayFromZero);
                    case "rounddown" when args.Count == 1: return Math.Floor(args[0] + 1e-9);
                    case "roundup" when args.Count == 1: return Math.Ceiling(args[0] - 1e-9);
                    default: throw new FormatException($"Unknown function '{name}'");
                }
            }
        }
    }
}

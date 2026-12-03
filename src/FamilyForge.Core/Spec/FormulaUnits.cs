using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// Writes a FamilyForge expression as a Revit formula whose units add up. FamilyForge treats every number as mm or
    /// a plain number; Revit needs "50 mm" where a number stands for a length, e.g. a count
    /// "rounddown((Width - 50) / 42)" becomes "rounddown((Width - 50 mm) / 42 mm)".
    /// </summary>
    public static class FormulaUnits
    {
        /// <param name="lengthDims">Returns 1 for length parameters, 0 otherwise (angles and numbers).</param>
        /// <param name="target">Units of the result: 0 = plain number (count, integer), 1 = length.</param>
        public static string ToRevit(string expr, Func<string, int> lengthDims, int target)
        {
            var p = new P(expr ?? "");
            var n = p.Expr();
            p.Ws();
            if (!p.End) throw new FormatException($"Unexpected '{p.Rest}' in \"{expr}\"");
            Assign(n, target, lengthDims);
            return Emit(n, 0);
        }

        private sealed class N
        {
            public char Op;            // 'n' number, 'v' name, '~' negate, + - * /, 'f' function
            public string Text;        // number text, name or function name
            public N A, B;
            public List<N> Args;
            public int Units;          // numbers: 0 plain, 1 mm
        }

        private static int? Dim(N n, Func<string, int> d)
        {
            switch (n.Op)
            {
                case 'n': return null;
                case 'v': return d(n.Text);
                case '~': return Dim(n.A, d);
                case '+': case '-': return Dim(n.A, d) ?? Dim(n.B, d);
                case '*': { var a = Dim(n.A, d); var b = Dim(n.B, d); return a == null && b == null ? (int?)null : (a ?? 0) + (b ?? 0); }
                case '/': { var a = Dim(n.A, d); var b = Dim(n.B, d); return a == null && b == null ? (int?)null : (a ?? 0) - (b ?? 0); }
                case 'f':
                    if (n.Args.Count == 0 || Trig(n)) return 0;
                    var x = Dim(n.Args[0], d);
                    return n.Text.ToLowerInvariant() == "sqrt" ? (x == null ? (int?)null : x / 2) : x;
            }
            return 0;
        }

        private static void Assign(N n, int target, Func<string, int> d)
        {
            switch (n.Op)
            {
                case 'n': n.Units = target; break;
                case '~': Assign(n.A, target, d); break;
                case '+': case '-': Assign(n.A, target, d); Assign(n.B, target, d); break;
                case '*':
                {
                    var a = Dim(n.A, d); var b = Dim(n.B, d);
                    if (a == null && b != null) { Assign(n.A, target - b.Value, d); Assign(n.B, b.Value, d); }
                    else if (b == null && a != null) { Assign(n.B, target - a.Value, d); Assign(n.A, a.Value, d); }
                    else if (a == null) { Assign(n.A, target, d); Assign(n.B, 0, d); }
                    else { Assign(n.A, a.Value, d); Assign(n.B, b.Value, d); }
                    break;
                }
                case '/':
                {
                    var a = Dim(n.A, d); var b = Dim(n.B, d);
                    if (b == null && a != null) { Assign(n.B, a.Value - target, d); Assign(n.A, a.Value, d); }
                    else if (a == null && b != null) { Assign(n.A, target + b.Value, d); Assign(n.B, b.Value, d); }
                    else if (a == null) { Assign(n.A, target, d); Assign(n.B, 0, d); }
                    else { Assign(n.A, a.Value, d); Assign(n.B, b.Value, d); }
                    break;
                }
                case 'f':
                    foreach (var x in n.Args) Assign(x, Trig(n) ? 0 : n.Text.ToLowerInvariant() == "sqrt" ? target * 2 : target, d);
                    break;
            }
        }

        private static bool Trig(N n) { var f = n.Text.ToLowerInvariant(); return f == "sin" || f == "cos" || f == "tan"; }

        private static int Prec(N n) => n.Op == '+' || n.Op == '-' ? 1 : n.Op == '*' || n.Op == '/' ? 2 : 3;

        private static string Emit(N n, int outer)
        {
            string s;
            switch (n.Op)
            {
                case 'n': s = n.Text + (n.Units == 1 ? " mm" : n.Units == 2 ? " mm²" : ""); break;
                case 'v': s = n.Text; break;
                case '~': s = "-" + Emit(n.A, 3); break;
                case 'f':
                    var parts = new List<string>();
                    foreach (var x in n.Args) parts.Add(Emit(x, 0));
                    s = n.Text + "(" + string.Join(", ", parts) + ")";
                    break;
                default:
                    int pr = Prec(n);
                    // Right side of - and / needs brackets at equal precedence.
                    s = Emit(n.A, pr) + " " + n.Op + " " + Emit(n.B, n.Op == '-' || n.Op == '/' ? pr + 1 : pr);
                    if (pr < outer) s = "(" + s + ")";
                    return s;
            }
            return s;
        }

        private sealed class P
        {
            private readonly string _s; private int _i;
            public P(string s) { _s = s; }
            public bool End => _i >= _s.Length;
            public string Rest => _s.Substring(_i);
            public void Ws() { while (!End && char.IsWhiteSpace(_s[_i])) _i++; }

            public N Expr()
            {
                var a = Term();
                while (true)
                {
                    Ws();
                    if (End || (_s[_i] != '+' && _s[_i] != '-')) return a;
                    char op = _s[_i++];
                    a = new N { Op = op, A = a, B = Term() };
                }
            }

            private N Term()
            {
                var a = Unary();
                while (true)
                {
                    Ws();
                    if (End || (_s[_i] != '*' && _s[_i] != '/')) return a;
                    char op = _s[_i++];
                    a = new N { Op = op, A = a, B = Unary() };
                }
            }

            private N Unary()
            {
                Ws();
                if (End) throw new FormatException("Expression ended early");
                if (_s[_i] == '-') { _i++; return new N { Op = '~', A = Unary() }; }
                if (_s[_i] == '+') { _i++; return Unary(); }
                return Atom();
            }

            private N Atom()
            {
                Ws();
                char c = _s[_i];
                if (c == '(')
                {
                    _i++; var e = Expr(); Ws();
                    if (End || _s[_i] != ')') throw new FormatException("Missing ')'");
                    _i++; return e;
                }
                if (char.IsDigit(c) || c == '.')
                {
                    int st = _i;
                    while (!End && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                    if (!End && (_s[_i] == 'e' || _s[_i] == 'E') && _i + 1 < _s.Length && (char.IsDigit(_s[_i + 1]) || _s[_i + 1] == '-' || _s[_i + 1] == '+'))
                    { _i += 2; while (!End && char.IsDigit(_s[_i])) _i++; }
                    var text = _s.Substring(st, _i - st);
                    double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                    return new N { Op = 'n', Text = text };
                }
                if (c == '[')
                {
                    int close = _s.IndexOf(']', _i);
                    if (close < 0) throw new FormatException("Missing ']'");
                    var name = _s.Substring(_i + 1, close - _i - 1).Trim();
                    _i = close + 1;
                    return new N { Op = 'v', Text = name };
                }
                if (char.IsLetter(c) || c == '_')
                {
                    var sb = new StringBuilder();
                    while (!End && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_' || _s[_i] == ' ' || _s[_i] == '.')) sb.Append(_s[_i++]);
                    var name = sb.ToString().Trim();
                    Ws();
                    if (!End && _s[_i] == '(')
                    {
                        _i++;
                        var args = new List<N>();
                        Ws();
                        if (!End && _s[_i] == ')') _i++;
                        else
                            while (true)
                            {
                                args.Add(Expr()); Ws();
                                if (End) throw new FormatException("Missing ')'");
                                if (_s[_i] == ',') { _i++; continue; }
                                if (_s[_i] == ')') { _i++; break; }
                                throw new FormatException($"Unexpected '{_s[_i]}'");
                            }
                        return new N { Op = 'f', Text = name, Args = args };
                    }
                    return new N { Op = 'v', Text = name };
                }
                throw new FormatException($"Unexpected '{c}'");
            }
        }
    }
}

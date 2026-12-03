using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ThemeEditor.Rendering
{
    /// <summary>
    /// Result of a preview evaluation. <see cref="IsSample"/> marks values
    /// that come from live data (exec, proc_stat, meminfo, ...) and are
    /// replaced by the editor's sample level.
    /// </summary>
    public readonly record struct PreviewValue(double? Number, string? Text, bool IsSample)
    {
        public static PreviewValue Num(double n, bool sample = false) => new(n, null, sample);
        public static PreviewValue Str(string s) => new(null, s, false);
        public static readonly PreviewValue Empty = Str(string.Empty);

        public double AsNumber()
        {
            if (Number.HasValue) return Number.Value;
            return ParseLeadingNumber(Text ?? string.Empty);
        }

        public string AsString() => Text ?? FormatNumber(Number ?? 0);

        /// <summary>Same as printf("%g").</summary>
        public static string FormatNumber(double n)
        {
            if (double.IsNaN(n)) return "nan";
            if (double.IsInfinity(n)) return n > 0 ? "inf" : "-inf";
            var s = n.ToString("G6", CultureInfo.InvariantCulture);
            return s.Replace("E+", "e+").Replace("E-", "e-");
        }

        /// <summary>Same as strtod(): parses the leading number of a string, 0 if none.</summary>
        public static double ParseLeadingNumber(string s)
        {
            s = s.TrimStart();
            int i = 0;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            if (i < s.Length && s[i] == '.') { i++; while (i < s.Length && char.IsDigit(s[i])) i++; }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                int j = i + 1;
                if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
                if (j < s.Length && char.IsDigit(s[j])) { i = j; while (i < s.Length && char.IsDigit(s[i])) i++; }
            }
            return double.TryParse(s[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        }
    }

    /// <summary>
    /// A small re-implementation of the lcd4linux expression language
    /// (evaluator.c) used to show realistic text and values in the editor.
    /// Pure functions are computed; anything that reads the system returns
    /// the sample level so a whole theme can be previewed at, say, 65%.
    /// Arithmetic between a sample and a constant keeps the sample value, so
    /// <c>exec('cat temp') / 1000</c> still previews as the sample level.
    /// </summary>
    public sealed class PreviewEvaluator
    {
        private readonly Func<string, string?> _lookupVariable;
        private readonly Dictionary<string, PreviewValue> _assigned = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _resolving = new(StringComparer.OrdinalIgnoreCase);

        public PreviewEvaluator(Func<string, string?> lookupVariable, double sampleLevel, DateTime now)
        {
            _lookupVariable = lookupVariable;
            SampleLevel = sampleLevel;
            Now = now;
        }

        public double SampleLevel { get; }
        public DateTime Now { get; }

        /// <summary>Evaluates a config value. Returns <see cref="PreviewValue.Empty"/> when it can't be parsed.</summary>
        public PreviewValue Evaluate(string? expression)
        {
            if (string.IsNullOrWhiteSpace(expression)) return PreviewValue.Empty;
            var expr = expression.Trim();
            // cfg_read() strips one pair of double quotes around a value.
            if (expr.Length >= 2 && expr[0] == '"' && expr[^1] == '"') expr = expr[1..^1];
            try
            {
                var parser = new Parser(Tokenize(expr), this);
                var value = parser.ParseList();
                return value;
            }
            // The preview runs on the UI thread while the user types, so any
            // evaluation failure must degrade to an empty preview, never crash.
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return PreviewValue.Empty;
            }
        }

        private PreviewValue ResolveVariable(string name)
        {
            if (_assigned.TryGetValue(name, out var v)) return v;
            if (name.Equals("Pi", StringComparison.OrdinalIgnoreCase)) return PreviewValue.Num(Math.PI);
            if (name == "e") return PreviewValue.Num(Math.E);
            if (_resolving.Contains(name)) return PreviewValue.Empty;
            var raw = _lookupVariable(name);
            if (raw == null) return PreviewValue.Empty;
            _resolving.Add(name);
            try { return Evaluate(raw); }
            finally { _resolving.Remove(name); }
        }

        // ------------------------------------------------------------------
        // Tokenizer
        // ------------------------------------------------------------------

        private enum TokenKind { Number, String, Name, Op, End }

        private readonly record struct Token(TokenKind Kind, string Text, double Number = 0);

        private static readonly string[] TwoCharOps = { "==", "!=", "<=", ">=" };
        private const string OneCharOps = ";=?:|&<>+-.*/%^!(),";
        private static readonly HashSet<string> WordOps = new(StringComparer.Ordinal) { "eq", "ne", "lt", "le", "gt", "ge" };

        private static List<Token> Tokenize(string s)
        {
            var tokens = new List<Token>();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }

                if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1]) &&
                                        (tokens.Count == 0 || tokens[^1].Kind == TokenKind.Op && tokens[^1].Text != ")")))
                {
                    int start = i;
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.'))
                    {
                        // "1.'x'" is number 1 concatenated with a string.
                        if (s[i] == '.' && (i + 1 >= s.Length || !char.IsDigit(s[i + 1]))) break;
                        i++;
                    }
                    var text = s[start..i];
                    tokens.Add(new Token(TokenKind.Number, text,
                        double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)));
                    continue;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == ':')) i++;
                    var word = s[start..i];
                    tokens.Add(new Token(WordOps.Contains(word) ? TokenKind.Op : TokenKind.Name, word));
                    continue;
                }

                if (c == '\'' || c == '"')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (i < s.Length && s[i] != c)
                    {
                        if (s[i] == '\\' && i + 1 < s.Length)
                        {
                            i++;
                            sb.Append(s[i] switch
                            {
                                'n' => '\n', 't' => '\t', 'r' => '\r', 'a' => '\a',
                                'b' => '\b', 'f' => '\f', 'v' => '\v', _ => s[i],
                            });
                        }
                        else
                        {
                            sb.Append(s[i]);
                        }
                        i++;
                    }
                    if (i >= s.Length) throw new FormatException("unterminated string");
                    i++;
                    tokens.Add(new Token(TokenKind.String, sb.ToString()));
                    continue;
                }

                if (i + 1 < s.Length && Array.IndexOf(TwoCharOps, s.Substring(i, 2)) >= 0)
                {
                    tokens.Add(new Token(TokenKind.Op, s.Substring(i, 2)));
                    i += 2;
                    continue;
                }

                if (OneCharOps.IndexOf(c) >= 0)
                {
                    tokens.Add(new Token(TokenKind.Op, c.ToString()));
                    i++;
                    continue;
                }

                throw new FormatException($"unexpected character '{c}'");
            }
            tokens.Add(new Token(TokenKind.End, string.Empty));
            return tokens;
        }

        // ------------------------------------------------------------------
        // Parser and evaluator (precedence follows Level01..Level12 in evaluator.c)
        // ------------------------------------------------------------------

        private sealed class Parser
        {
            private readonly List<Token> _tokens;
            private readonly PreviewEvaluator _ev;
            private int _pos;

            public Parser(List<Token> tokens, PreviewEvaluator ev) { _tokens = tokens; _ev = ev; }

            private Token Peek => _tokens[_pos];
            private bool IsOp(string op) => Peek.Kind == TokenKind.Op && Peek.Text == op;
            private void Expect(string op)
            {
                if (!IsOp(op)) throw new FormatException($"expected '{op}'");
                _pos++;
            }

            public PreviewValue ParseList()
            {
                var v = ParseAssign();
                while (IsOp(";"))
                {
                    _pos++;
                    if (Peek.Kind == TokenKind.End) break;
                    v = ParseAssign();
                }
                if (Peek.Kind != TokenKind.End) throw new FormatException("trailing tokens");
                return v;
            }

            private PreviewValue ParseAssign()
            {
                if (Peek.Kind == TokenKind.Name && _tokens[_pos + 1].Kind == TokenKind.Op && _tokens[_pos + 1].Text == "=")
                {
                    var name = Peek.Text;
                    _pos += 2;
                    var v = ParseConditional();
                    _ev._assigned[name] = v;
                    return v;
                }
                return ParseConditional();
            }

            private PreviewValue ParseConditional()
            {
                var cond = ParseOr();
                if (!IsOp("?")) return cond;
                _pos++;
                var a = ParseConditional();
                Expect(":");
                var b = ParseConditional();
                return cond.AsNumber() != 0 ? a : b;
            }

            private PreviewValue ParseOr()
            {
                var l = ParseAnd();
                while (IsOp("|"))
                {
                    _pos++;
                    var r = ParseAnd();
                    l = PreviewValue.Num(l.AsNumber() != 0 || r.AsNumber() != 0 ? 1 : 0);
                }
                return l;
            }

            private PreviewValue ParseAnd()
            {
                var l = ParseEquality();
                while (IsOp("&"))
                {
                    _pos++;
                    var r = ParseEquality();
                    l = PreviewValue.Num(l.AsNumber() != 0 && r.AsNumber() != 0 ? 1 : 0);
                }
                return l;
            }

            private PreviewValue ParseEquality()
            {
                var l = ParseRelational();
                while (IsOp("==") || IsOp("!=") || IsOp("eq") || IsOp("ne"))
                {
                    var op = _tokens[_pos++].Text;
                    var r = ParseRelational();
                    bool result = op switch
                    {
                        "==" => l.AsNumber() == r.AsNumber(),
                        "!=" => l.AsNumber() != r.AsNumber(),
                        "eq" => l.AsString() == r.AsString(),
                        _ => l.AsString() != r.AsString(),
                    };
                    l = PreviewValue.Num(result ? 1 : 0);
                }
                return l;
            }

            private PreviewValue ParseRelational()
            {
                var l = ParseAdditive();
                while (IsOp("<") || IsOp("<=") || IsOp(">") || IsOp(">=") ||
                       IsOp("lt") || IsOp("le") || IsOp("gt") || IsOp("ge"))
                {
                    var op = _tokens[_pos++].Text;
                    var r = ParseAdditive();
                    int cmp = string.CompareOrdinal(l.AsString(), r.AsString());
                    bool result = op switch
                    {
                        "<" => l.AsNumber() < r.AsNumber(),
                        "<=" => l.AsNumber() <= r.AsNumber(),
                        ">" => l.AsNumber() > r.AsNumber(),
                        ">=" => l.AsNumber() >= r.AsNumber(),
                        "lt" => cmp < 0,
                        "le" => cmp <= 0,
                        "gt" => cmp > 0,
                        _ => cmp >= 0,
                    };
                    l = PreviewValue.Num(result ? 1 : 0);
                }
                return l;
            }

            private PreviewValue ParseAdditive()
            {
                var l = ParseMultiplicative();
                while (IsOp("+") || IsOp("-") || IsOp("."))
                {
                    var op = _tokens[_pos++].Text;
                    var r = ParseMultiplicative();
                    l = op == "."
                        ? PreviewValue.Str(l.AsString() + r.AsString())
                        : Arithmetic(l, r, op == "+" ? (a, b) => a + b : (a, b) => a - b);
                }
                return l;
            }

            private PreviewValue ParseMultiplicative()
            {
                var l = ParsePower();
                while (IsOp("*") || IsOp("/") || IsOp("%"))
                {
                    var op = _tokens[_pos++].Text;
                    var r = ParsePower();
                    l = Arithmetic(l, r, op switch
                    {
                        "*" => (a, b) => a * b,
                        "/" => (a, b) => b == 0 ? 0 : a / b,
                        // evaluator.c uses fmod(); C#'s double % has the same semantics.
                        _ => (a, b) => b == 0 ? 0 : a % b,
                    });
                }
                return l;
            }

            private PreviewValue ParsePower()
            {
                var l = ParseUnary();
                while (IsOp("^"))
                {
                    _pos++;
                    var r = ParseUnary();
                    l = Arithmetic(l, r, Math.Pow);
                }
                return l;
            }

            private PreviewValue ParseUnary()
            {
                if (IsOp("-")) { _pos++; var v = ParseUnary(); return PreviewValue.Num(v.IsSample ? v.AsNumber() : -v.AsNumber(), v.IsSample); }
                if (IsOp("+")) { _pos++; return ParseUnary(); }
                if (IsOp("!")) { _pos++; var v = ParseUnary(); return PreviewValue.Num(v.AsNumber() == 0 ? 1 : 0); }
                return ParsePrimary();
            }

            private PreviewValue ParsePrimary()
            {
                var t = Peek;
                switch (t.Kind)
                {
                    case TokenKind.Number:
                        _pos++;
                        return PreviewValue.Num(t.Number);
                    case TokenKind.String:
                        _pos++;
                        return PreviewValue.Str(t.Text);
                    case TokenKind.Name:
                        _pos++;
                        if (IsOp("("))
                        {
                            _pos++;
                            var args = new List<PreviewValue>();
                            if (!IsOp(")"))
                            {
                                args.Add(ParseAssign());
                                while (IsOp(",")) { _pos++; args.Add(ParseAssign()); }
                            }
                            Expect(")");
                            return _ev.CallFunction(t.Text, args);
                        }
                        return _ev.ResolveVariable(t.Text);
                    case TokenKind.Op when t.Text == "(":
                        _pos++;
                        var inner = ParseAssign();
                        Expect(")");
                        return inner;
                    default:
                        throw new FormatException("unexpected token");
                }
            }

            /// <summary>Sample values survive arithmetic with constants so scaled readings still preview as the sample level.</summary>
            private static PreviewValue Arithmetic(PreviewValue l, PreviewValue r, Func<double, double, double> op)
            {
                if (l.IsSample && !r.IsSample) return l;
                if (r.IsSample && !l.IsSample) return r;
                if (l.IsSample && r.IsSample) return l;
                return PreviewValue.Num(op(l.AsNumber(), r.AsNumber()));
            }
        }

        // ------------------------------------------------------------------
        // Functions
        // ------------------------------------------------------------------

        private PreviewValue Sample => PreviewValue.Num(SampleLevel, sample: true);

        private PreviewValue CallFunction(string name, List<PreviewValue> args)
        {
            PreviewValue Arg(int i) => i < args.Count ? args[i] : PreviewValue.Empty;

            switch (name.ToLowerInvariant())
            {
                case "precision":
                    {
                        int digits = Math.Clamp((int)Arg(1).AsNumber(), 0, 15);
                        return PreviewValue.Str(Arg(0).AsNumber().ToString("F" + digits, CultureInfo.InvariantCulture));
                    }
                case "time":
                    return PreviewValue.Num(new DateTimeOffset(Now).ToUnixTimeSeconds());
                case "strftime":
                case "strftime_tz":
                    return PreviewValue.Str(StrFTime(Arg(0).AsString(), Now));
                case "uname":
                    return PreviewValue.Str(Arg(0).AsString().ToLowerInvariant() switch
                    {
                        "sysname" => "Linux",
                        "nodename" => "lcd4linux",
                        "release" => "6.12.0",
                        "version" => "#1 SMP",
                        "machine" => "x86_64",
                        _ => "Linux",
                    });
                case "strlen":
                    return PreviewValue.Num(Arg(0).AsString().Length);
                case "strupper":
                    return PreviewValue.Str(Arg(0).AsString().ToUpperInvariant());
                case "strlower":
                    return PreviewValue.Str(Arg(0).AsString().ToLowerInvariant());
                case "strstr":
                    return PreviewValue.Num(Arg(0).AsString().IndexOf(Arg(1).AsString(), StringComparison.Ordinal));
                case "substr":
                    {
                        var s = Arg(0).AsString();
                        int start = Math.Clamp((int)Arg(1).AsNumber(), 0, s.Length);
                        int len = args.Count > 2 ? Math.Clamp((int)Arg(2).AsNumber(), 0, s.Length - start) : s.Length - start;
                        return PreviewValue.Str(s.Substring(start, len));
                    }
                case "abs": return Unary(Arg(0), Math.Abs);
                case "sqrt": return Unary(Arg(0), Math.Sqrt);
                case "exp": return Unary(Arg(0), Math.Exp);
                case "ln": return Unary(Arg(0), Math.Log);
                case "log": return Unary(Arg(0), Math.Log10);
                case "sin": return Unary(Arg(0), Math.Sin);
                case "cos": return Unary(Arg(0), Math.Cos);
                case "tan": return Unary(Arg(0), Math.Tan);
                case "floor": return Unary(Arg(0), Math.Floor);
                case "ceil": return Unary(Arg(0), Math.Ceiling);
                case "min":
                    return Arg(0).IsSample || Arg(1).IsSample ? Sample : PreviewValue.Num(Math.Min(Arg(0).AsNumber(), Arg(1).AsNumber()));
                case "max":
                    return Arg(0).IsSample || Arg(1).IsSample ? Sample : PreviewValue.Num(Math.Max(Arg(0).AsNumber(), Arg(1).AsNumber()));
                case "decode":
                    {
                        if (args.Count < 2) return PreviewValue.Empty;
                        int index = (int)Arg(0).AsNumber();
                        if (Arg(0).IsSample) index = (int)Math.Round(SampleLevel / 100.0 * (args.Count - 2));
                        index = Math.Clamp(index, 0, args.Count - 2);
                        return args[index + 1];
                    }
                default:
                    // exec, file, proc_stat::*, meminfo, netdev, statfs, cpuinfo, ...
                    return Sample;
            }
        }

        private static PreviewValue Unary(PreviewValue v, Func<double, double> f) =>
            v.IsSample ? v : PreviewValue.Num(f(v.AsNumber()));

        /// <summary>Formats a time like C strftime() for the common conversions.</summary>
        public static string StrFTime(string format, DateTime t)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            for (int i = 0; i < format.Length; i++)
            {
                if (format[i] != '%' || i + 1 >= format.Length) { sb.Append(format[i]); continue; }
                char c = format[++i];
                if ((c == '-' || c == 'E' || c == 'O') && i + 1 < format.Length) c = format[++i];
                sb.Append(c switch
                {
                    'a' => t.ToString("ddd", ci),
                    'A' => t.ToString("dddd", ci),
                    'b' or 'h' => t.ToString("MMM", ci),
                    'B' => t.ToString("MMMM", ci),
                    'c' => t.ToString("ddd MMM d HH:mm:ss yyyy", ci),
                    'C' => (t.Year / 100).ToString("00", ci),
                    'd' => t.ToString("dd", ci),
                    'D' => t.ToString("MM/dd/yy", ci),
                    'e' => t.Day.ToString(ci).PadLeft(2),
                    'F' => t.ToString("yyyy-MM-dd", ci),
                    'H' => t.ToString("HH", ci),
                    'I' => t.ToString("hh", ci),
                    'j' => t.DayOfYear.ToString("000", ci),
                    'k' => t.Hour.ToString(ci).PadLeft(2),
                    'l' => (t.Hour % 12 == 0 ? 12 : t.Hour % 12).ToString(ci).PadLeft(2),
                    'm' => t.ToString("MM", ci),
                    'M' => t.ToString("mm", ci),
                    'n' => "\n",
                    'p' => t.Hour < 12 ? "AM" : "PM",
                    'P' => t.Hour < 12 ? "am" : "pm",
                    'R' => t.ToString("HH:mm", ci),
                    's' => new DateTimeOffset(t).ToUnixTimeSeconds().ToString(ci),
                    'S' => t.ToString("ss", ci),
                    't' => "\t",
                    'T' => t.ToString("HH:mm:ss", ci),
                    'u' => (t.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)t.DayOfWeek).ToString(ci),
                    'w' => ((int)t.DayOfWeek).ToString(ci),
                    'x' => t.ToString("MM/dd/yy", ci),
                    'X' => t.ToString("HH:mm:ss", ci),
                    'y' => t.ToString("yy", ci),
                    'Y' => t.ToString("yyyy", ci),
                    'Z' => "UTC",
                    '%' => "%",
                    _ => "%" + c,
                });
            }
            return sb.ToString();
        }
    }
}

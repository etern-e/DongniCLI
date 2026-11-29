using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using M = DocumentFormat.OpenXml.Math;

namespace Dongnipp.CLI;

/// <summary>
/// 把题目里的 LaTeX 片段转成 Word 原生公式（OMML），避免公式在 DOCX 里丢成乱码。
/// 覆盖高中试卷常见写法：分式、根式、上下标、括号、希腊字母与常用符号。
/// </summary>
internal static class LatexOmml
{
    public static M.OfficeMath Build(string latex, int halfPoints = 21)
    {
        M.OfficeMath math = new();
        foreach (OpenXmlElement element in new Parser(latex, halfPoints).Parse())
        {
            math.Append(element);
        }

        // 兜底：任何没被识别的 LaTeX 源码都不能原样留在公式文本里。
        foreach (M.Text text in math.Descendants<M.Text>())
        {
            text.Text = CleanMathText(text.Text);
        }
        return math;
    }

    private static readonly Dictionary<string, string> PlainSymbols = new(StringComparer.Ordinal)
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["Delta"] = "Δ",
        ["epsilon"] = "ε", ["varepsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ",
        ["Theta"] = "Θ", ["iota"] = "ι", ["kappa"] = "κ", ["lambda"] = "λ", ["Lambda"] = "Λ",
        ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["Pi"] = "Π", ["rho"] = "ρ",
        ["sigma"] = "σ", ["Sigma"] = "Σ", ["tau"] = "τ", ["phi"] = "φ", ["Phi"] = "Φ",
        ["chi"] = "χ", ["psi"] = "ψ", ["Psi"] = "Ψ", ["omega"] = "ω", ["Omega"] = "Ω",
        ["times"] = "×", ["cdot"] = "·", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓",
        ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠",
        ["lt"] = "<", ["gt"] = ">", ["approx"] = "≈", ["equiv"] = "≡", ["sim"] = "∽", ["propto"] = "∝",
        ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["angle"] = "∠",
        ["triangle"] = "△", ["perp"] = "⊥", ["parallel"] = "∥", ["circ"] = "°", ["degree"] = "°",
        ["odot"] = "⊙", ["sum"] = "∑", ["prod"] = "∏", ["int"] = "∫",
        ["rightarrow"] = "→", ["to"] = "→", ["leftarrow"] = "←", ["Rightarrow"] = "⇒",
        ["Leftarrow"] = "⇐", ["leftrightarrow"] = "↔", ["Leftrightarrow"] = "⇔",
        ["in"] = "∈", ["notin"] = "∉", ["subset"] = "⊂", ["subseteq"] = "⊆",
        ["supset"] = "⊃", ["supseteq"] = "⊇", ["cup"] = "∪", ["cap"] = "∩",
        ["emptyset"] = "∅", ["varnothing"] = "∅", ["forall"] = "∀", ["exists"] = "∃",
        ["mid"] = "|", ["vert"] = "|", ["Vert"] = "‖", ["because"] = "∵", ["therefore"] = "∴",
        ["ldots"] = "…", ["cdots"] = "…", ["dots"] = "…", ["prime"] = "′"
    };

    private static readonly Dictionary<char, char> Superscripts = new()
    {
        ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴', ['5'] = '⁵', ['6'] = '⁶',
        ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹', ['+'] = '⁺', ['-'] = '⁻', ['='] = '⁼', ['('] = '⁽',
        [')'] = '⁾', ['n'] = 'ⁿ', ['i'] = 'ⁱ', ['x'] = 'ˣ', ['y'] = 'ʸ', ['a'] = 'ᵃ', ['b'] = 'ᵇ',
        ['c'] = 'ᶜ', ['d'] = 'ᵈ', ['e'] = 'ᵉ', ['f'] = 'ᶠ', ['g'] = 'ᵍ', ['h'] = 'ʰ', ['j'] = 'ʲ',
        ['k'] = 'ᵏ', ['l'] = 'ˡ', ['m'] = 'ᵐ', ['o'] = 'ᵒ', ['p'] = 'ᵖ', ['r'] = 'ʳ', ['s'] = 'ˢ',
        ['t'] = 'ᵗ', ['u'] = 'ᵘ', ['v'] = 'ᵛ', ['w'] = 'ʷ', ['z'] = 'ᶻ'
    };

    private static readonly Dictionary<char, char> Subscripts = new()
    {
        ['0'] = '₀', ['1'] = '₁', ['2'] = '₂', ['3'] = '₃', ['4'] = '₄', ['5'] = '₅', ['6'] = '₆',
        ['7'] = '₇', ['8'] = '₈', ['9'] = '₉', ['+'] = '₊', ['-'] = '₋', ['='] = '₌', ['('] = '₍',
        [')'] = '₎', ['a'] = 'ₐ', ['e'] = 'ₑ', ['h'] = 'ₕ', ['i'] = 'ᵢ', ['j'] = 'ⱼ', ['k'] = 'ₖ',
        ['l'] = 'ₗ', ['m'] = 'ₘ', ['n'] = 'ₙ', ['o'] = 'ₒ', ['p'] = 'ₚ', ['r'] = 'ᵣ', ['s'] = 'ₛ',
        ['t'] = 'ₜ', ['u'] = 'ᵤ', ['v'] = 'ᵥ', ['x'] = 'ₓ'
    };

    /// <summary>
    /// 不含分式/根式的简单公式转成普通 Unicode 文本，保证任何 Word/WPS 都能显示；
    /// 复杂公式仍走 OMML。
    /// </summary>
    public static bool TryPlain(string latex, out string text)
    {
        text = StripDelimiters(latex ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return true;
        }

        string[] complex =
        {
            "\\frac", "\\dfrac", "\\tfrac", "\\sqrt", "\\overline", "\\bar", "\\vec", "\\hat",
            "\\binom", "\\begin", "\\end", "\\fbox", "\\stackrel", "\\substack", "\\overset", "\\underset"
        };
        if (complex.Any(text.Contains))
        {
            text = string.Empty;
            return false;
        }

        text = text.Replace("\\left", string.Empty).Replace("\\right", string.Empty);
        text = text.Replace("\\{", "{").Replace("\\}", "}").Replace("\\%", "%").Replace("\\&", "&").Replace("\\#", "#");
        text = text.Replace("\\quad", "  ").Replace("\\qquad", "    ");
        text = text.Replace("\\,", " ").Replace("\\;", " ").Replace("\\:", " ").Replace("\\!", string.Empty);
        text = text.Replace("\\ ", " ");

        text = Regex.Replace(text, @"\\(?:text|mathrm|operatorname|mathbf|mathit|mathsf|mathcal|mathbb)\{([^{}]*)\}", "$1");
        text = ConvertScript(text, '^', Superscripts);
        text = ConvertScript(text, '_', Subscripts);

        bool unknown = false;
        text = Regex.Replace(text, @"\\([A-Za-z]+)", match =>
        {
            string name = match.Groups[1].Value;
            if (PlainSymbols.TryGetValue(name, out string? symbol))
            {
                return symbol;
            }
            unknown = true;
            return match.Value;
        });

        if (unknown || text.Contains('\\'))
        {
            text = string.Empty;
            return false;
        }

        text = text.Replace('-', '−').Replace("  ", " ").Trim();
        text = Regex.Replace(text, @"\s*([=+−<>≤≥×÷])\s*", "\u2060$1\u2060");
        if (text.Length <= 26)
        {
            text = string.Join("\u2060", text.ToCharArray());
        }
        return true;
    }

    /// <summary>把公式文本里残留的 LaTeX 源码转成可读符号，绝不让反斜杠命令出现在 Word 里。</summary>
    private static string CleanMathText(string input)
    {
        string text = input ?? string.Empty;
        text = text.Replace("\\\\", "；").Replace("\\,", " ").Replace("\\;", " ")
                   .Replace("\\:", " ").Replace("\\!", string.Empty).Replace("\\ ", " ");

        text = Regex.Replace(text, @"\\(?:d|t)?frac\s*\{([^{}]*)\}\s*\{([^{}]*)\}", "($1)/($2)");
        text = Regex.Replace(text, @"\\(?:d|t)?frac\s*([0-9A-Za-z])\s*\{([^{}]*)\}", "$1/($2)");
        text = Regex.Replace(text, @"\\(?:d|t)?frac\s*([0-9]+)\s*([0-9]+)", "$1/$2");
        text = Regex.Replace(text, @"\\sqrt\s*\{([^{}]*)\}", "√($1)");
        text = Regex.Replace(text, @"\\sqrt\s*([0-9A-Za-z])", "√$1");
        text = Regex.Replace(text, @"\\(?:text|mathrm|operatorname|mathbf|mathit|mathsf|mathcal|mathbb|mathscr|mbox|textnormal)\s*", string.Empty);
        text = Regex.Replace(text, @"\\(?:left|right|big|Big|bigg|Bigg|displaystyle|textstyle|scriptstyle|rm|bf|it|sf|tt|cal|limits|nolimits|underline|uline|emph|textbf)\s*", string.Empty);
        text = Regex.Replace(text, @"\\(begin|end)\s*\{[^{}]*\}", "；");
        text = Regex.Replace(text, @"\\([A-Za-z]+)", match =>
        {
            string name = match.Groups[1].Value;
            return Parser.Symbols.TryGetValue(name, out string? symbol) ? symbol : string.Empty;
        });
        text = text.Replace("\\{", "{").Replace("\\}", "}").Replace("\\%", "%")
                   .Replace("\\&", "&").Replace("\\#", "#").Replace("\\$", "$");
        text = text.Replace("{", string.Empty).Replace("}", string.Empty)
                   .Replace("$", string.Empty).Replace("&", " ");
        return Regex.Replace(text, @"[ \t]{2,}", " ").Trim();
    }

    private static string ConvertScript(string input, char mark, Dictionary<char, char> map)
    {
        string markPattern = "[" + Regex.Escape(mark.ToString()) + "]";
        string result = Regex.Replace(input, markPattern + @"\{([^{}]*)\}", match =>
        {
            string body = match.Groups[1].Value;
            string converted = string.Concat(body.Select(c => map.TryGetValue(c, out char v) ? v : c));
            return converted.Length == body.Length && body.All(map.ContainsKey)
                ? converted
                : mark + "(" + body + ")";
        });

        return Regex.Replace(result, markPattern + "([0-9A-Za-z+\\-=()])", match =>
        {
            char c = match.Groups[1].Value[0];
            return map.TryGetValue(c, out char v) ? v.ToString() : mark + c.ToString();
        });
    }

    private static string StripDelimiters(string value)
    {
        string text = value.Trim();
        if (text.StartsWith("\\(", StringComparison.Ordinal) && text.EndsWith("\\)", StringComparison.Ordinal))
        {
            return text[2..^2];
        }
        if (text.StartsWith("\\[", StringComparison.Ordinal) && text.EndsWith("\\]", StringComparison.Ordinal))
        {
            return text[2..^2];
        }
        if (text.StartsWith('$') && text.EndsWith('$') && text.Length > 1)
        {
            return text[1..^1];
        }
        return text;
    }

    private sealed class Parser
    {
        internal static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
        {
            ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["Delta"] = "Δ",
            ["epsilon"] = "ε", ["varepsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ",
            ["Theta"] = "Θ", ["iota"] = "ι", ["kappa"] = "κ", ["lambda"] = "λ", ["Lambda"] = "Λ",
            ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["Pi"] = "Π", ["rho"] = "ρ",
            ["sigma"] = "σ", ["Sigma"] = "Σ", ["tau"] = "τ", ["phi"] = "φ", ["Phi"] = "Φ",
            ["chi"] = "χ", ["psi"] = "ψ", ["Psi"] = "Ψ", ["omega"] = "ω", ["Omega"] = "Ω",
            ["times"] = "×", ["cdot"] = "·", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓",
            ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠",
            ["approx"] = "≈", ["equiv"] = "≡", ["sim"] = "∽", ["propto"] = "∝",
            ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["angle"] = "∠",
            ["triangle"] = "△", ["perp"] = "⊥", ["parallel"] = "∥", ["circ"] = "°",
            ["odot"] = "⊙", ["sum"] = "∑", ["prod"] = "∏", ["int"] = "∫",
            ["rightarrow"] = "→", ["to"] = "→", ["leftarrow"] = "←", ["Rightarrow"] = "⇒",
            ["Leftarrow"] = "⇐", ["leftrightarrow"] = "↔", ["Leftrightarrow"] = "⇔",
            ["in"] = "∈", ["notin"] = "∉", ["subset"] = "⊂", ["subseteq"] = "⊆",
            ["supset"] = "⊃", ["supseteq"] = "⊇", ["cup"] = "∪", ["cap"] = "∩",
            ["emptyset"] = "∅", ["varnothing"] = "∅", ["forall"] = "∀", ["exists"] = "∃",
            ["mid"] = "∣", ["vert"] = "∣", ["Vert"] = "‖", ["because"] = "∵", ["therefore"] = "∴",
            ["complement"] = "∁", ["nsubseteq"] = "⊈", ["subsetneqq"] = "⊊", ["supsetneqq"] = "⊋",
            ["lvert"] = "|", ["rvert"] = "|", ["langle"] = "⟨", ["rangle"] = "⟩",
            ["not"] = "¬", ["prime"] = "′", ["ast"] = "*", ["star"] = "⋆",
            ["uparrow"] = "↑", ["downarrow"] = "↓", ["longleftarrow"] = "←", ["longrightarrow"] = "→",
            ["Longrightarrow"] = "⇒", ["Longleftarrow"] = "⇐", ["rightleftharpoons"] = "⇌",
            ["nearrow"] = "↗", ["searrow"] = "↘", ["hookrightarrow"] = "→", ["mapsto"] = "↦",
            ["prime"] = "′", ["degree"] = "°", ["leqslant"] = "≤", ["geqslant"] = "≥",
            ["sin"] = "sin", ["cos"] = "cos", ["tan"] = "tan", ["cot"] = "cot",
            ["sec"] = "sec", ["csc"] = "csc", ["log"] = "log", ["ln"] = "ln", ["lg"] = "lg",
            ["lim"] = "lim", ["max"] = "max", ["min"] = "min"
        };

        private readonly string _text;
        private readonly int _size;
        private int _index;

        public Parser(string text, int size)
        {
            _text = text ?? string.Empty;
            _size = size;
        }

        public List<OpenXmlElement> Parse() => ParseSequence();

        private List<OpenXmlElement> ParseSequence(char? stopChar = null, string? stopCommand = null)
        {
            List<OpenXmlElement> result = [];

            while (_index < _text.Length)
            {
                char current = _text[_index];

                if (stopChar is not null && current == stopChar.Value)
                {
                    _index++;
                    break;
                }

                if (current == '}')
                {
                    _index++;
                    break;
                }

                if (current == '\\')
                {
                    string command = ReadCommand();

                    if (stopCommand is not null && command == stopCommand)
                    {
                        break;
                    }

                    result.AddRange(Command(command));
                    continue;
                }

                if (current is '^' or '_')
                {
                    ApplyScript(result);
                    continue;
                }

                if (current == '{')
                {
                    _index++;
                    result.AddRange(ParseSequence('}'));
                    continue;
                }

                if (current == '$' || current == '&')
                {
                    _index++;
                    if (current == '&') result.Add(Run(" "));
                    continue;
                }

                if (char.IsWhiteSpace(current))
                {
                    _index++;
                    continue;
                }

                int start = _index;
                while (_index < _text.Length && !"\\^_{}$&".Contains(_text[_index]))
                {
                    _index++;
                }

                string plain = _text[start.._index];

                if (plain.Length > 0)
                {
                    result.Add(Run(plain));
                }
            }

            return result;
        }

        private List<OpenXmlElement> Command(string command)
        {
            switch (command)
            {
                case "frac":
                case "dfrac":
                case "tfrac":
                    return [Fraction(ParseArgument(), ParseArgument(numberRun: true))];

                case "sqrt":
                {
                    List<OpenXmlElement>? degree = null;
                    SkipSpaces();
                    if (_index < _text.Length && _text[_index] == '[')
                    {
                        _index++;
                        degree = ParseSequence(']');
                    }
                    return [Radical(degree, ParseArgument())];
                }

                case "text":
                case "mathrm":
                case "mathbf":
                case "mathit":
                case "operatorname":
                case "mbox":
                    return [Run(ReadRawGroup())];

                case "left":
                {
                    string open = ReadDelimiter();
                    List<OpenXmlElement> body = ParseSequence(stopCommand: "right");
                    string close = ReadDelimiter();
                    return [Delimited(open, close, body)];
                }

                case "right":
                    return [];

                case "stackrel":
                case "overset":
                case "underset":
                {
                    // 上方标注（点燃、Δ 等）在 Word 行内公式里不保留，只保留主体关系符。
                    SkipSpaces();
                    if (_index < _text.Length && _text[_index] == '{')
                    {
                        ReadRawGroup();
                        string body = ReadRawGroup();
                        return ParseFragment(body);
                    }

                    return [];
                }

                case "xrightarrow":
                case "xleftarrow":
                {
                    SkipSpaces();
                    if (_index < _text.Length && _text[_index] == '[')
                    {
                        _index++;
                        ParseSequence(']');
                    }

                    ParseArgument();
                    return [Run(command == "xleftarrow" ? "←" : "→")];
                }

                case "overline":
                case "bar":
                    return [Bar(ParseArgument())];

                case "vec":
                    return [Accent("\u20D7", ParseArgument())];

                case "hat":
                    return [Accent("\u0302", ParseArgument())];

                case "dot":
                    return [Accent("\u0307", ParseArgument())];

                case "begin":
                    return ReadEnvironment();

                case "underline":
                case "uline":
                case "emph":
                case "textbf":
                    SkipSpaces();
                    return _index < _text.Length && _text[_index] == '{' ? ParseArgument() : [];

                case "end":
                    return [];

                case "limits":
                case "nolimits":
                case "displaystyle":
                case "textstyle":
                case "rm":
                case "bf":
                case "it":
                case "sf":
                case "fbox":
                    return [];

                case "quad":
                case "qquad":
                    return [Run("  ")];

                case ",":
                case ";":
                case ":":
                case "!":
                case " ":
                    return [Run(" ")];

                case "%":
                case "{":
                case "}":
                case "_":
                case "&":
                    return [Run(command)];
            }

            if (Symbols.TryGetValue(command, out string? symbol))
            {
                return [Run(symbol)];
            }

            return [Run(command)];
        }

        private void ApplyScript(List<OpenXmlElement> list)
        {
            OpenXmlElement? baseElement = null;

            if (list.Count > 0)
            {
                baseElement = list[^1];
                list.RemoveAt(list.Count - 1);


            }

            baseElement ??= Run(string.Empty);
            List<OpenXmlElement>? superscript = null;
            List<OpenXmlElement>? subscript = null;

            while (_index < _text.Length && (_text[_index] == '^' || _text[_index] == '_'))
            {
                char kind = _text[_index++];
                List<OpenXmlElement> argument = ParseArgument();

                if (kind == '^') superscript = argument;
                else subscript = argument;
            }

            if (superscript is not null && subscript is not null)
            {
                M.SubSuperscript script = new();
                script.Append(new M.Base(baseElement));
                script.Append(new M.SubArgument(subscript.ToArray()));
                script.Append(new M.SuperArgument(superscript.ToArray()));
                list.Add(script);
            }
            else if (superscript is not null)
            {
                M.Superscript script = new();
                script.Append(new M.Base(baseElement));
                script.Append(new M.SuperArgument(superscript.ToArray()));
                list.Add(script);
            }
            else if (subscript is not null)
            {
                M.Subscript script = new();
                script.Append(new M.Base(baseElement));
                script.Append(new M.SubArgument(subscript.ToArray()));
                list.Add(script);
            }
            else
            {
                list.Add(baseElement);
            }
        }

        private List<OpenXmlElement> ParseArgument(bool numberRun = false)
        {
            SkipSpaces();

            if (_index >= _text.Length)
            {
                return [];
            }

            if (_text[_index] == '{')
            {
                _index++;
                return ParseSequence('}');
            }

            if (_text[_index] == '\\')
            {
                return Command(ReadCommand());
            }

            if (numberRun && char.IsDigit(_text[_index]))
            {
                int start = _index;
                while (_index < _text.Length && char.IsDigit(_text[_index]))
                {
                    _index++;
                }

                return [Run(_text[start.._index])];
            }

            char single = _text[_index++];
            return [Run(single.ToString())];
        }

        private string ReadCommand()
        {
            if (_index >= _text.Length || _text[_index] != '\\')
            {
                return string.Empty;
            }

            _index++;

            if (_index >= _text.Length)
            {
                return string.Empty;
            }

            if (char.IsLetter(_text[_index]))
            {
                int start = _index;
                while (_index < _text.Length && char.IsLetter(_text[_index])) _index++;
                return _text[start.._index];
            }

            return _text[_index++].ToString();
        }

        private void SkipSpaces()
        {
            while (_index < _text.Length && char.IsWhiteSpace(_text[_index])) _index++;
        }

        private string ReadRawGroup()
        {
            SkipSpaces();

            if (_index >= _text.Length || _text[_index] != '{')
            {
                return _text[_index..Math.Min(_text.Length, _index + 1)];
            }

            int depth = 1;
            int start = ++_index;

            while (_index < _text.Length)
            {
                if (_text[_index] == '{')
                {
                    depth++;
                }
                else if (_text[_index] == '}')
                {
                    depth--;

                    if (depth == 0)
                    {
                        string raw = _text[start.._index];
                        _index++;
                        return CleanRaw(raw);
                    }
                }

                _index++;
            }

            return CleanRaw(_text[start..]);
        }

        private string ReadDelimiter()
        {
            SkipSpaces();

            if (_index >= _text.Length)
            {
                return string.Empty;
            }

            if (_text[_index] == '\\')
            {
                string command = ReadCommand();
                return command switch
                {
                    "{" => "{",
                    "}" => "}",
                    "langle" => "⟨",
                    "rangle" => "⟩",
                    "." => string.Empty,
                    _ => command
                };
            }

            char delimiter = _text[_index++];
            return delimiter == '.' ? string.Empty : delimiter.ToString();
        }

        private List<OpenXmlElement> ReadEnvironment()
        {
            string name = ReadRawGroup();

            // array/matrix 的列格式说明（{*20c}、[c]）不属于正文。
            SkipSpaces();
            while (_index < _text.Length && (_text[_index] == '{' || _text[_index] == '['))
            {
                ReadBalancedRaw();
                SkipSpaces();
            }

            string end = "\\end{" + name + "}";
            int endIndex = _text.IndexOf(end, _index, StringComparison.Ordinal);

            if (endIndex < 0)
            {
                string rest = _text[_index..];
                _index = _text.Length;
                return ParseFragment(rest);
            }

            string body = _text[_index..endIndex];
            _index = endIndex + end.Length;

            // 化学方程式常把“反应条件”塞进 array 里当箭头上标注，此时压成一行注记。
            string[] rawRows = body.Replace("&", " ").Split(["\\\\"], StringSplitOptions.None);
            if ((name == "array" || name == "matrix") && rawRows.Length >= 2 &&
                rawRows.All(r => r.Trim().Length > 0 && r.Trim().Length <= 14))
            {
                string note = string.Join(",", rawRows.Select(CleanMathText));
                return [Run("（" + note + "）")];
            }

            return ParseFragment(body);
        }

        /// <summary>把环境体当普通公式再解析一遍，避免分式、根式被当纯文本打印；行与行之间插入公式换行。</summary>
        private List<OpenXmlElement> ParseFragment(string body)
        {
            string text = body.Replace("&", " ");
            string[] rows = text.Split(["\\\\"], StringSplitOptions.None);
            List<List<OpenXmlElement>> parsed = [];

            foreach (string raw in rows)
            {
                string row = raw.Trim();
                if (row.Length == 0) continue;
                parsed.Add(new Parser(row, _size).Parse());
            }

            if (parsed.Count == 0)
            {
                return [];
            }

            if (parsed.Count == 1)
            {
                return parsed[0];
            }

            // 方程组/分段函数用 Word 原生公式数组，保证多行在 Word/WPS 里真正换行。
            M.EquationArray array = new();
            foreach (List<OpenXmlElement> row in parsed)
            {
                array.Append(new M.Base(row.ToArray()));
            }

            return [array];
        }

        private void ReadBalancedRaw()
        {
            char open = _text[_index];
            char close = open == '{' ? '}' : ']';
            int depth = 0;

            while (_index < _text.Length)
            {
                char c = _text[_index++];
                if (c == open) depth++;
                else if (c == close)
                {
                    depth--;
                    if (depth == 0) return;
                }
            }
        }

        private static string CleanRaw(string raw)
        {
            string value = raw.Replace("\\\\", "；")
                               .Replace("\\,", " ")
                               .Replace("\\;", " ")
                               .Replace("\\ ", " ")
                               .Replace("\\{", "{")
                               .Replace("\\}", "}")
                               .Replace("\\%", "%")
                               .Replace("$", string.Empty)
                               .Replace("&", "  ");

            value = Regex.Replace(value, @"\\([A-Za-z]+)", match =>
                Symbols.TryGetValue(match.Groups[1].Value, out string? symbol) ? symbol : string.Empty);

            return value.Replace("{", string.Empty).Replace("}", string.Empty);
        }

        private M.Run Run(string text)
        {
            return new M.Run(
                new M.RunProperties(
                    new DocumentFormat.OpenXml.Wordprocessing.RunFonts
                    {
                        Ascii = "Times New Roman",
                        HighAnsi = "Times New Roman",
                        EastAsia = "宋体"
                    },
                    new DocumentFormat.OpenXml.Wordprocessing.FontSize { Val = _size.ToString() }),
                new M.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        }

        private static M.Fraction Fraction(List<OpenXmlElement> numerator, List<OpenXmlElement> denominator)
        {
            M.Fraction fraction = new();
            fraction.Append(new M.Numerator(numerator.ToArray()));
            fraction.Append(new M.Denominator(denominator.ToArray()));
            return fraction;
        }

        private static M.Radical Radical(List<OpenXmlElement>? degree, List<OpenXmlElement> body)
        {
            M.Radical radical = new();
            radical.Append(new M.Degree(degree is null ? [] : degree.ToArray()));
            radical.Append(new M.Base(body.ToArray()));
            return radical;
        }

        private static M.Delimiter Delimited(string open, string close, List<OpenXmlElement> body)
        {
            M.DelimiterProperties properties = new(
                new M.BeginChar { Val = open },
                new M.SeparatorChar { Val = "|" },
                new M.EndChar { Val = close });

            M.Delimiter delimiter = new();
            delimiter.Append(properties);
            delimiter.Append(new M.Base(body.ToArray()));
            return delimiter;
        }

        private static M.Bar Bar(List<OpenXmlElement> body)
        {
            M.Bar bar = new();
            bar.Append(new M.BarProperties(new M.Position { Val = M.VerticalJustificationValues.Top }));
            bar.Append(new M.Base(body.ToArray()));
            return bar;
        }

        private static M.Accent Accent(string mark, List<OpenXmlElement> body)
        {
            M.Accent accent = new();
            accent.Append(new M.AccentProperties(new M.AccentChar { Val = mark }));
            accent.Append(new M.Base(body.ToArray()));
            return accent;
        }
    }
}

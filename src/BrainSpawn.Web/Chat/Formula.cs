using System.Net;
using System.Text;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// Turns a formula in TeX, as models write them, into MathML, which browsers draw themselves. What it does not know it does not guess at: then there is no result, and the formula is
/// shown as it was written.
/// </summary>
public sealed class Formula
{
    const int Deepest = 40, Longest = 8_000; // a model can write anything, also a thousand brackets inside each other

    enum Kind { Plain, Operator, Open, Close, Function }

    /// <param name="Limits">What is written below and above it stands there, and not beside it: the sum sign.</param>
    readonly record struct Node(string Xml, Kind Kind = Kind.Plain, bool Limits = false);

    sealed class NotKnown : Exception;

    readonly string _tex;
    int _at, _depth;
    string _font = "";

    Formula(string tex) => _tex = tex;

    /// <summary>The formula as MathML, or null when something in it is not known.</summary>
    public static string? ToMathMl(string tex, bool display)
    {
        if (tex.Length > Longest || string.IsNullOrWhiteSpace(tex)) return null;
        try
        {
            var formula = new Formula(tex);
            var rows = formula.Rows(null);
            var all = rows is [[var only]] ? only : Table(rows, "", rows.Any(r => r.Count > 1) ? "aligned" : "gathered");
            return $"<math{(display ? " display=\"block\"" : "")}>{all}</math>";
        }
        catch (NotKnown) { return null; }
    }

    // Reading

    bool AtEnd { get { while (_at < _tex.Length && char.IsWhiteSpace(_tex[_at])) _at++; return _at >= _tex.Length; } }

    bool Take(string text)
    {
        if (AtEnd || string.CompareOrdinal(_tex, _at, text, 0, text.Length) != 0) return false;
        if (text.Length > 1 && char.IsAsciiLetter(text[^1]) && _at + text.Length < _tex.Length && char.IsAsciiLetter(_tex[_at + text.Length])) return false; // \in is not the start of \int
        _at += text.Length;
        return true;
    }

    /// <summary>The name after a backslash: letters, or one other character.</summary>
    string Command()
    {
        var from = ++_at;
        if (from >= _tex.Length) throw new NotKnown();
        while (_at < _tex.Length && char.IsAsciiLetter(_tex[_at])) _at++;
        if (_at == from) _at++;
        return _tex[from.._at];
    }

    /// <summary>What stands between braces, as it is written.</summary>
    string Raw()
    {
        if (!Take("{")) throw new NotKnown();
        var (from, open) = (_at, 1);
        for (; _at < _tex.Length; _at++)
        {
            if (_tex[_at] == '\\') { _at++; continue; }
            if (_tex[_at] == '{') open++;
            else if (_tex[_at] == '}' && --open == 0) return _tex[from.._at++];
        }
        throw new NotKnown();
    }

    /// <summary>Rows and columns up to <c>\end</c> of the environment, or to the end of the formula.</summary>
    List<List<string>> Rows(string? environment)
    {
        List<List<string>> rows = [[]];
        while (true)
        {
            rows[^1].Add(Row());
            if (Take("&")) { if (environment is null) throw new NotKnown(); continue; }
            if (Take("\\\\"))
            {
                if (_at < _tex.Length && _tex[_at] == '[') { var end = _tex.IndexOf(']', _at); if (end < 0) throw new NotKnown(); _at = end + 1; } // \\[4pt]
                rows.Add([]);
                continue;
            }
            if (environment is null ? !AtEnd : !Take("\\end") || Raw() != environment) throw new NotKnown();
            if (rows.Count > 1 && rows[^1] is [""]) rows.RemoveAt(rows.Count - 1); // a \\ after the last row
            return rows;
        }
    }

    /// <summary>Everything up to something that ends a row, which stays.</summary>
    string Row()
    {
        if (++_depth > Deepest) throw new NotKnown();
        var nodes = new List<Node>();
        while (!AtEnd && _tex[_at] is not ('}' or '&') && !Ends()) if (Scripted(nodes.Count > 0 ? nodes[^1].Kind : Kind.Open) is { } node) nodes.Add(node);
        _depth--;
        var row = new StringBuilder();
        for (var i = 0; i < nodes.Count; i++)
        {
            // "2 sin x": TeX keeps the name of a function apart from what stands beside it, but not from a bracket
            if (i > 0 && (nodes[i].Kind == Kind.Function && nodes[i - 1].Kind is Kind.Plain or Kind.Close || nodes[i - 1].Kind == Kind.Function && nodes[i].Kind is Kind.Plain or Kind.Function)) row.Append(Space(3));
            row.Append(nodes[i].Xml);
        }
        return row.ToString();

        bool Ends() => _tex[_at] == '\\' && (Next("\\\\") || Next("\\end") || Next("\\right") || Next("\\middle"));
        bool Next(string name) { var at = _at; var next = Take(name); _at = at; return next; }
    }

    /// <summary>An argument: a group in braces, or the one thing that follows.</summary>
    string Argument()
    {
        if (AtEnd) throw new NotKnown();
        if (!Take("{")) { if (_tex[_at] is '}' or '&' or '^' or '_') throw new NotKnown(); return char.IsAsciiDigit(_tex[_at]) ? $"<mn>{_tex[_at++]}</mn>" : (Atom(Kind.Open) ?? throw new NotKnown()).Xml; }
        var inside = Row();
        if (!Take("}")) throw new NotKnown();
        return $"<mrow>{inside}</mrow>";
    }

    /// <summary>One thing with what is written below and above it.</summary>
    Node? Scripted(Kind before)
    {
        if (++_depth > Deepest) throw new NotKnown();
        var made = _tex[_at] is '^' or '_' ? new Node("<mrow></mrow>") : Atom(before);
        _depth--;
        if (made is not { } node) return null;
        string? below = null, above = null;
        while (!AtEnd)
        {
            if (Take("\\limits")) node = node with { Limits = true };
            else if (Take("\\nolimits")) node = node with { Limits = false };
            else if (_tex[_at] == '\'')
            {
                var primes = 0;
                while (Take("'")) primes++;
                above = $"<mrow><mo>{new string('′', primes)}</mo>{above}{(above is null && Take("^") ? Argument() : "")}</mrow>";
            }
            else if (below is null && Take("_")) below = Argument();
            else if (above is null && Take("^")) above = Argument();
            else break;
        }
        var (both, low, high) = node.Limits ? ("munderover", "munder", "mover") : ("msubsup", "msub", "msup");
        return node with
        {
            Xml = (below, above) switch
            {
                (null, null) => node.Xml,
                (_, null) => $"<{low}>{node.Xml}{below}</{low}>",
                (null, _) => $"<{high}>{node.Xml}{above}</{high}>",
                _ => $"<{both}>{node.Xml}{below}{above}</{both}>",
            },
        };
    }

    Node? Atom(Kind before)
    {
        var c = _tex[_at];
        if (c == '{') return new(Argument());
        if (c == '\\') return Named(Command(), before);
        if (char.IsAsciiDigit(c) || c == '.' && _at + 1 < _tex.Length && char.IsAsciiDigit(_tex[_at + 1])) return Number();
        if (char.IsAsciiLetter(c) && _font == "rm")
        {
            var from = _at;
            while (_at < _tex.Length && char.IsAsciiLetter(_tex[_at])) _at++;
            return new(Upright(_tex[from.._at]));
        }
        var text = char.IsHighSurrogate(c) && _at + 1 < _tex.Length ? _tex.Substring(_at, 2) : c.ToString();
        _at += text.Length;
        if (char.IsLetter(text, 0)) return new(Letter(text));
        return c switch
        {
            '(' or '[' => new($"<mo stretchy=\"false\">{c}</mo>", Kind.Open),
            ')' or ']' => new($"<mo stretchy=\"false\">{c}</mo>", Kind.Close),
            '|' => new(Bar("|"), before is Kind.Plain or Kind.Close ? Kind.Close : Kind.Open),
            '!' => new("<mo lspace=\"0\" rspace=\"0\">!</mo>", Kind.Close),
            '~' => new("<mtext>\u00A0</mtext>", Kind.Open),
            '-' => Sign("−", before),
            '+' or '±' or '−' => Sign(c.ToString(), before),
            '*' => Operator("∗"),
            ':' => new("<mo lspace=\"0.2222em\" rspace=\"0.2222em\">:</mo>", Kind.Operator),
            '/' => new("<mo lspace=\"0\" rspace=\"0\">/</mo>", Kind.Operator),
            '%' or '°' or '…' or '?' or '"' or '@' or '€' or '£' => new($"<mtext>{WebUtility.HtmlEncode(text)}</mtext>"),
            ',' or ';' or '.' or '=' or '<' or '>' => Operator(text),
            _ when char.IsSymbol(text, 0) || char.IsPunctuation(text, 0) && c is not ('$' or '#' or '\\') => Operator(text),
            _ => throw new NotKnown(),
        };
    }

    Node Number()
    {
        var from = _at;
        while (_at < _tex.Length && (char.IsAsciiDigit(_tex[_at]) || _tex[_at] is '.' && Digits(1) || _tex[_at] is ',' && Digits(3) && !Digits(4))) _at++;
        var number = _tex[from.._at];
        return new($"<mn>{(_font is "" or "rm" ? number : string.Concat(number.Select(d => Styled(d.ToString()))))}</mn>");
        bool Digits(int count) => _at + count < _tex.Length && _tex.AsSpan(_at + 1, count).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    // Commands

    Node? Named(string name, Kind before)
    {
        if (Symbols.TryGetValue(name, out var symbol)) return new(name.Length > 1 && char.IsUpper(name[0]) && char.IsLetter(symbol, 0) ? Upright(symbol) : Letter(symbol));
        if (Operators.TryGetValue(name, out var sign)) return name is "pm" or "mp" ? Sign(sign, before) : Operator(sign);
        if (Large.TryGetValue(name, out var large)) return new($"<mo>{large}</mo>", Kind.Operator, Limits: !name.Contains("int"));
        if (Functions.Contains(name)) return new($"<mi>{name}</mi>", Kind.Function);
        if (Below.TryGetValue(name, out var word)) return new($"<mo movablelimits=\"true\" lspace=\"0\" rspace=\"0\">{word}</mo>", Kind.Function, Limits: true);
        if (Spaces.TryGetValue(name, out var width)) return new(Space(width), Kind.Open);
        if (Fonts.TryGetValue(name, out var font)) return In(font);
        if (Accents.TryGetValue(name, out var accent)) return new($"<mover accent=\"true\">{Argument()}<mo stretchy=\"{(name.StartsWith("wide") || name.StartsWith("over") ? "true" : "false")}\">{accent}</mo></mover>");
        switch (name)
        {
            case "{" or "lbrace": return new("<mo stretchy=\"false\">{</mo>", Kind.Open);
            case "}" or "rbrace": return new("<mo stretchy=\"false\">}</mo>", Kind.Close);
            case "|" or "Vert" or "lVert" or "rVert": return new(Bar("‖"), name == "rVert" || name != "lVert" && before is Kind.Plain or Kind.Close ? Kind.Close : Kind.Open);
            case "vert" or "lvert" or "rvert": return new(Bar("|"), name == "rvert" || name != "lvert" && before is Kind.Plain or Kind.Close ? Kind.Close : Kind.Open);
            case "langle" or "lfloor" or "lceil": return new($"<mo stretchy=\"false\">{Fences[name]}</mo>", Kind.Open);
            case "rangle" or "rfloor" or "rceil": return new($"<mo stretchy=\"false\">{Fences[name]}</mo>", Kind.Close);
            case "%" or "$" or "#" or "_" or "&": return new($"<mtext>{WebUtility.HtmlEncode(name)}</mtext>");
            case "frac" or "dfrac" or "tfrac" or "cfrac": return new($"<mfrac>{Argument()}{Argument()}</mfrac>");
            case "binom" or "dbinom" or "tbinom": return new($"<mrow><mo>(</mo><mfrac linethickness=\"0\">{Argument()}{Argument()}</mfrac><mo>)</mo></mrow>");
            case "sqrt": return Root();
            case "text" or "mbox" or "textrm" or "textnormal" or "textsf" or "texttt": return Words("");
            case "textbf": return Words(" style=\"font-weight:bold\"");
            case "textit" or "emph": return Words(" style=\"font-style:italic\"");
            case "operatorname": var limits = Take("*"); return new($"<mi>{WebUtility.HtmlEncode(Plain(Raw()))}</mi>", Kind.Function, limits);
            case "overset" or "stackrel": var over = Argument(); return new($"<mover>{Argument()}{over}</mover>", name == "stackrel" ? Kind.Operator : Kind.Plain);
            case "underset": var under = Argument(); return new($"<munder>{Argument()}{under}</munder>", Limits: true);
            case "underline": return new($"<munder>{Argument()}<mo stretchy=\"true\">_</mo></munder>");
            case "overbrace": return new($"<mover>{Argument()}<mo stretchy=\"true\">⏞</mo></mover>", Limits: true);
            case "underbrace": return new($"<munder>{Argument()}<mo stretchy=\"true\">⏟</mo></munder>", Limits: true);
            case "boxed" or "fbox": return new($"<mrow class=\"boxed\">{Argument()}</mrow>");
            case "phantom": return new($"<mphantom>{Argument()}</mphantom>");
            case "textcolor": Raw(); return new(Argument());
            case "color": Raw(); return null;
            case "pmod": return new($"<mrow>{Space(18)}<mo stretchy=\"false\">(</mo><mi>mod</mi>{Space(6)}{Argument()}<mo stretchy=\"false\">)</mo></mrow>");
            case "bmod" or "mod": return new($"<mo lspace=\"0.2222em\" rspace=\"0.2222em\">mod</mo>", Kind.Operator);
            case "tag": return new($"<mrow>{Space(36)}<mtext>({WebUtility.HtmlEncode(Plain(Raw()))})</mtext></mrow>");
            case "not": return AtEnd ? throw new NotKnown() : Not();
            case "left": return Fenced();
            case "begin": return new(Environment());
            case "displaystyle" or "textstyle" or "scriptstyle" or "nonumber" or "notag" or "hline": return null;
        }
        var big = name.TrimEnd('l', 'r', 'm');
        if (Sizes.TryGetValue(big, out var size) || Sizes.TryGetValue(big = name, out size))
        {
            var fence = Fence();
            var kind = name.EndsWith('l') ? Kind.Open : name.EndsWith('r') ? Kind.Close : name.EndsWith('m') ? Kind.Operator : fence is "(" or "[" or "{" or "⟨" ? Kind.Open : Kind.Close;
            return new($"<mo stretchy=\"true\" symmetric=\"true\" minsize=\"{size}\" maxsize=\"{size}\">{fence}</mo>", kind);
        }
        throw new NotKnown();
    }

    Node In(string font)
    {
        var before = _font;
        _font = font;
        var inside = Argument();
        _font = before;
        return new(inside);
    }

    Node Not()
    {
        var node = Atom(Kind.Plain);
        if (node is not { Xml: { } xml } || xml.LastIndexOf("</", StringComparison.Ordinal) is var end && (end < 1 || !xml.StartsWith("<mo") || xml.IndexOf("</", StringComparison.Ordinal) != end)) throw new NotKnown();
        return new(xml.Insert(end, "\u0338"), Kind.Operator);
    }

    Node Root()
    {
        if (!Take("[")) return new($"<msqrt>{Argument()}</msqrt>");
        var (from, end) = (_at, _tex.IndexOf(']', _at));
        if (end < 0) throw new NotKnown();
        var degree = new Formula(_tex[from..end]) { _depth = _depth };
        var root = degree.Row();
        if (!degree.AtEnd) throw new NotKnown();
        _at = end + 1;
        return new($"<mroot>{Argument()}<mrow>{root}</mrow></mroot>");
    }

    /// <summary>Text inside a formula. It may have small formulas of its own between dollar signs.</summary>
    Node Words(string style)
    {
        var parts = Raw().Replace("\\$", "\uE000").Split('$');
        if (parts.Length % 2 == 0) throw new NotKnown();
        var words = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            if (i % 2 == 0) { words.Append($"<mtext{style}>{WebUtility.HtmlEncode(Plain(parts[i]).Replace('\uE000', '$').Replace(' ', '\u00A0'))}</mtext>"); continue; }
            var inside = new Formula(parts[i].Replace("\uE000", "\\$")) { _depth = _depth };
            words.Append(inside.Row());
            if (!inside.AtEnd) throw new NotKnown();
        }
        return new($"<mrow>{words}</mrow>");
    }

    /// <summary>Text without the backslashes that TeX wants before some characters.</summary>
    static string Plain(string text)
    {
        var plain = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '{' or '}') continue;
            if (text[i] == '\\' && (++i >= text.Length || text[i] is not ('%' or '&' or '#' or '_' or '{' or '}' or ' ' or ','))) throw new NotKnown();
            plain.Append(text[i] == ',' && i > 0 && text[i - 1] == '\\' ? ' ' : text[i]);
        }
        return plain.ToString();
    }

    Node Fenced()
    {
        var inside = new StringBuilder("<mrow>").Append(Side(Fence(), "prefix"));
        while (true)
        {
            inside.Append(Row());
            if (Take("\\middle")) { inside.Append(Side(Fence(), "infix")); continue; }
            if (!Take("\\right")) throw new NotKnown();
            return new(inside.Append(Side(Fence(), "postfix")).Append("</mrow>").ToString(), Kind.Close);
        }
        static string Side(string fence, string form) => fence == "" ? "" : $"<mo form=\"{form}\" fence=\"true\" stretchy=\"true\" symmetric=\"true\" lspace=\"0\" rspace=\"0\">{fence}</mo>";
    }

    /// <summary>The bracket after \left, \right and \big. A dot means none.</summary>
    string Fence()
    {
        if (AtEnd) throw new NotKnown();
        if (_tex[_at] == '\\') return Fences.TryGetValue(Command(), out var named) ? named : throw new NotKnown();
        return _tex[_at++] switch { '.' => "", '<' => "⟨", '>' => "⟩", '(' => "(", ')' => ")", '[' => "[", ']' => "]", '|' => "|", '/' => "/", _ => throw new NotKnown() };
    }

    string Environment()
    {
        var name = Raw();
        if (++_depth > Deepest) throw new NotKnown();
        var columns = name is "array" or "tabular" ? Raw() : "";
        if (!Environments.TryGetValue(name.TrimEnd('*'), out var fences)) throw new NotKnown();
        var rows = Rows(name);
        _depth--;
        var table = Table(rows, columns, name.TrimEnd('*'));
        return fences == "" ? table : $"<mrow><mo form=\"prefix\" fence=\"true\" stretchy=\"true\" symmetric=\"true\">{fences[0]}</mo>{table}{(fences.Length > 1 ? $"<mo form=\"postfix\" fence=\"true\" stretchy=\"true\" symmetric=\"true\">{fences[1]}</mo>" : "")}</mrow>";
    }

    static string Table(List<List<string>> rows, string columns, string environment)
    {
        var sides = columns.Where(c => c is 'l' or 'c' or 'r').ToArray();
        var equations = environment is "aligned" or "align" or "split" or "alignedat" or "eqnarray" or "gathered" or "gather" or "equation" or "multline";
        var table = new StringBuilder(equations ? "<mtable displaystyle=\"true\" class=\"equations\">" : "<mtable>");
        foreach (var row in rows)
        {
            table.Append("<mtr>");
            for (var i = 0; i < row.Count; i++)
            {
                var side = i < sides.Length ? sides[i] : environment is "cases" ? 'l' : environment is "aligned" or "align" or "split" or "alignedat" or "eqnarray" ? i % 2 == 0 ? 'r' : 'l' : 'c';
                table.Append(side switch { 'l' => "<mtd class=\"left\">", 'r' => "<mtd class=\"right\">", _ => "<mtd>" }).Append(row[i]).Append("</mtd>");
            }
            table.Append("</mtr>");
        }
        return table.Append("</mtable>").ToString();
    }

    // Writing

    static string Space(int eighteenths) => FormattableString.Invariant($"<mspace width=\"{eighteenths / 18.0:0.####}em\"></mspace>");
    static string Bar(string bar) => $"<mo stretchy=\"false\" lspace=\"0\" rspace=\"0\">{bar}</mo>";
    static string Upright(string text) => text.Length == 1 ? $"<mi mathvariant=\"normal\">{text}</mi>" : $"<mi>{text}</mi>";
    static Node Operator(string sign) => new($"<mo>{WebUtility.HtmlEncode(sign)}</mo>", Kind.Operator);

    /// <summary>The minus of "-5", which stands close to its number, or that of "7 - 5".</summary>
    static Node Sign(string sign, Kind before) => new(before is Kind.Plain or Kind.Close ? $"<mo form=\"infix\">{sign}</mo>" : $"<mo form=\"prefix\" lspace=\"0\" rspace=\"0\">{sign}</mo>", Kind.Operator);

    string Letter(string letter) => _font switch
    {
        "" when letter is "∞" or "∅" or "∂" or "∇" or "ℏ" or "ℓ" or "∀" or "∃" or "∠" or "△" or "°" => $"<mi mathvariant=\"normal\">{letter}</mi>",
        "" or "it" => $"<mi>{letter}</mi>",
        "rm" => Upright(letter),
        _ => Styled(letter) is var styled ? $"<mi mathvariant=\"normal\">{styled}</mi>" : "",
    };

    /// <summary>Bold, script and the other alphabets of mathematics are letters of their own in Unicode. A few of them were there before the others and have another place.</summary>
    string Styled(string letter)
    {
        if (letter.Length != 1) return letter;
        var (c, (upper, lower, digit)) = (letter[0], Alphabets[_font]);
        var early = _font switch { "bb" => "CℂHℍNℕPℙQℚRℝZℤ", "cal" => "BℬEℰFℱHℋIℐLℒMℳRℛeℯgℊoℴ", "frak" => "CℭHℌIℑRℜZℨ", _ => "" };
        for (var i = 0; i < early.Length; i += 2) if (early[i] == c) return early[i + 1].ToString();
        return c switch
        {
            >= 'A' and <= 'Z' => char.ConvertFromUtf32(upper + c - 'A'),
            >= 'a' and <= 'z' when lower > 0 => char.ConvertFromUtf32(lower + c - 'a'),
            >= '0' and <= '9' when digit > 0 => char.ConvertFromUtf32(digit + c - '0'),
            >= 'α' and <= 'ω' when _font is "bf" or "bi" => char.ConvertFromUtf32((_font == "bf" ? 0x1D6C2 : 0x1D736) + c - 'α'),
            >= 'Α' and <= 'Ω' when _font is "bf" or "bi" => char.ConvertFromUtf32((_font == "bf" ? 0x1D6A8 : 0x1D71C) + c - 'Α'),
            _ => letter,
        };
    }

    static readonly Dictionary<string, (int Upper, int Lower, int Digit)> Alphabets = new()
    {
        ["bf"] = (0x1D400, 0x1D41A, 0x1D7CE), ["bi"] = (0x1D468, 0x1D482, 0x1D7CE), ["bb"] = (0x1D538, 0x1D552, 0x1D7D8), ["cal"] = (0x1D49C, 0x1D4B6, 0), ["frak"] = (0x1D504, 0x1D51E, 0),
        ["sf"] = (0x1D5A0, 0x1D5BA, 0x1D7E2), ["tt"] = (0x1D670, 0x1D68A, 0x1D7F6),
    };

    static readonly Dictionary<string, string> Fonts = new()
    {
        ["mathrm"] = "rm", ["mathnormal"] = "", ["mathit"] = "it", ["mathbf"] = "bf", ["boldsymbol"] = "bi", ["bm"] = "bi", ["mathbb"] = "bb", ["mathcal"] = "cal", ["mathscr"] = "cal", ["mathfrak"] = "frak",
        ["mathsf"] = "sf", ["mathtt"] = "tt",
    };

    static readonly Dictionary<string, string> Accents = new()
    {
        ["hat"] = "^", ["widehat"] = "^", ["bar"] = "‾", ["overline"] = "‾", ["vec"] = "→", ["overrightarrow"] = "→", ["overleftarrow"] = "←", ["dot"] = "˙", ["ddot"] = "¨", ["tilde"] = "~", ["widetilde"] = "~",
        ["check"] = "ˇ", ["breve"] = "˘", ["acute"] = "´", ["grave"] = "`", ["mathring"] = "˚",
    };

    static readonly Dictionary<string, string> Fences = new()
    {
        ["{"] = "{", ["}"] = "}", ["lbrace"] = "{", ["rbrace"] = "}", ["|"] = "‖", ["Vert"] = "‖", ["lVert"] = "‖", ["rVert"] = "‖", ["vert"] = "|", ["lvert"] = "|", ["rvert"] = "|", ["langle"] = "⟨", ["rangle"] = "⟩",
        ["lfloor"] = "⌊", ["rfloor"] = "⌋", ["lceil"] = "⌈", ["rceil"] = "⌉", ["lbrack"] = "[", ["rbrack"] = "]", ["uparrow"] = "↑", ["downarrow"] = "↓", ["backslash"] = "\\",
    };

    static readonly Dictionary<string, string> Environments = new()
    {
        ["matrix"] = "", ["smallmatrix"] = "", ["pmatrix"] = "()", ["bmatrix"] = "[]", ["Bmatrix"] = "{}", ["vmatrix"] = "||", ["Vmatrix"] = "‖‖", ["cases"] = "{", ["array"] = "", ["aligned"] = "", ["align"] = "",
        ["split"] = "", ["eqnarray"] = "", ["gathered"] = "", ["gather"] = "", ["equation"] = "", ["multline"] = "",
    };

    static readonly Dictionary<string, string> Sizes = new() { ["big"] = "1.2em", ["Big"] = "1.8em", ["bigg"] = "2.4em", ["Bigg"] = "3em" };

    static readonly Dictionary<string, int> Spaces = new() { [","] = 3, [":"] = 4, [">"] = 4, [";"] = 5, [" "] = 6, ["!"] = -3, ["quad"] = 18, ["qquad"] = 36, ["enspace"] = 9, ["thinspace"] = 3 };

    static readonly HashSet<string> Functions =
    [
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth", "log", "ln", "lg", "exp", "arg", "deg", "dim", "hom", "ker",
    ];

    static readonly Dictionary<string, string> Below = new()
    {
        ["lim"] = "lim", ["max"] = "max", ["min"] = "min", ["sup"] = "sup", ["inf"] = "inf", ["det"] = "det", ["gcd"] = "gcd", ["Pr"] = "Pr", ["limsup"] = "lim sup", ["liminf"] = "lim inf",
    };

    static readonly Dictionary<string, string> Large = new()
    {
        ["sum"] = "∑", ["prod"] = "∏", ["coprod"] = "∐", ["int"] = "∫", ["iint"] = "∬", ["iiint"] = "∭", ["oint"] = "∮", ["bigcup"] = "⋃", ["bigcap"] = "⋂", ["bigvee"] = "⋁", ["bigwedge"] = "⋀", ["bigoplus"] = "⨁",
        ["bigotimes"] = "⨂",
    };

    static readonly Dictionary<string, string> Symbols = new()
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ϵ", ["varepsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["omicron"] = "ο", ["pi"] = "π", ["varpi"] = "ϖ", ["rho"] = "ρ", ["varrho"] = "ϱ", ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ",
        ["upsilon"] = "υ", ["phi"] = "ϕ", ["varphi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω", ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ", ["Pi"] = "Π",
        ["Sigma"] = "Σ", ["Upsilon"] = "Υ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω", ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["hbar"] = "ℏ", ["ell"] = "ℓ", ["Re"] = "ℜ", ["Im"] = "ℑ", ["aleph"] = "ℵ",
        ["emptyset"] = "∅", ["varnothing"] = "∅", ["forall"] = "∀", ["exists"] = "∃", ["nexists"] = "∄", ["angle"] = "∠", ["triangle"] = "△", ["imath"] = "ı", ["jmath"] = "ȷ", ["degree"] = "°", ["top"] = "⊤", ["bot"] = "⊥",
        ["ldots"] = "…", ["dots"] = "…", ["cdots"] = "⋯", ["dotsb"] = "⋯", ["dotsc"] = "…", ["vdots"] = "⋮", ["ddots"] = "⋱", ["prime"] = "′", ["checkmark"] = "✓", ["square"] = "□", ["blacksquare"] = "■", ["Box"] = "□",
        ["star"] = "⋆", ["pounds"] = "£", ["dag"] = "†", ["dagger"] = "†",
    };

    static readonly Dictionary<string, string> Operators = new()
    {
        ["times"] = "×", ["cdot"] = "⋅", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓", ["ast"] = "∗", ["circ"] = "∘", ["bullet"] = "•", ["oplus"] = "⊕", ["ominus"] = "⊖", ["otimes"] = "⊗", ["odot"] = "⊙", ["wedge"] = "∧",
        ["land"] = "∧", ["vee"] = "∨", ["lor"] = "∨", ["neg"] = "¬", ["lnot"] = "¬", ["cap"] = "∩", ["cup"] = "∪", ["setminus"] = "∖", ["leq"] = "≤", ["le"] = "≤", ["geq"] = "≥", ["ge"] = "≥", ["leqslant"] = "⩽",
        ["geqslant"] = "⩾", ["lt"] = "<", ["gt"] = ">", ["neq"] = "≠", ["ne"] = "≠", ["equiv"] = "≡", ["approx"] = "≈", ["sim"] = "∼", ["simeq"] = "≃", ["cong"] = "≅", ["propto"] = "∝", ["ll"] = "≪", ["gg"] = "≫",
        ["in"] = "∈", ["notin"] = "∉", ["ni"] = "∋", ["subset"] = "⊂", ["subseteq"] = "⊆", ["subsetneq"] = "⊊", ["supset"] = "⊃", ["supseteq"] = "⊇", ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["gets"] = "←",
        ["leftrightarrow"] = "↔", ["Rightarrow"] = "⇒", ["Leftarrow"] = "⇐", ["Leftrightarrow"] = "⇔", ["implies"] = "⟹", ["impliedby"] = "⟸", ["iff"] = "⟺", ["longrightarrow"] = "⟶", ["longleftarrow"] = "⟵", ["mapsto"] = "↦",
        ["uparrow"] = "↑", ["downarrow"] = "↓", ["nearrow"] = "↗", ["searrow"] = "↘", ["rightleftharpoons"] = "⇌", ["hookrightarrow"] = "↪", ["mid"] = "∣", ["nmid"] = "∤", ["parallel"] = "∥", ["perp"] = "⊥", ["vdash"] = "⊢",
        ["models"] = "⊨", ["therefore"] = "∴", ["because"] = "∵", ["colon"] = ":", ["coloneqq"] = "≔", ["doteq"] = "≐", ["prec"] = "≺", ["succ"] = "≻", ["preceq"] = "⪯", ["succeq"] = "⪰", ["triangleq"] = "≜",
    };
}

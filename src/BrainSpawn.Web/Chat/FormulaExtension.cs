using System.Net;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Parsers.Inlines;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace BrainSpawn.Web.Chat;

/// <summary>Formulas in Markdown: \( \) and $ $ in a line, \[ \] and $$ $$ on their own. Without this, Markdown takes the backslashes and the underscores out of them.</summary>
sealed class FormulaExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        pipeline.BlockParsers.Insert(0, new FormulaBlockParser());
        pipeline.InlineParsers.InsertBefore<EscapeInlineParser>(new FormulaInlineParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
        renderer.ObjectRenderers.Add(new InlineRenderer());
        renderer.ObjectRenderers.Add(new BlockRenderer());
    }

    internal static (string Open, string Close)? MarksAt(StringSlice text) => (text.CurrentChar, text.PeekChar()) switch
    {
        ('\\', '[') => ("\\[", "\\]"),
        ('\\', '(') => ("\\(", "\\)"),
        ('$', '$') => ("$$", "$$"),
        ('$', _) => ("$", "$"),
        _ => null,
    };

    static string Html(string tex, bool display, string written) => Formula.ToMathMl(tex, display) is { } math ? display ? $"<div class=\"formula\">{math}</div>" : math : $"<code>{WebUtility.HtmlEncode(written)}</code>";

    sealed class InlineRenderer : HtmlObjectRenderer<FormulaInline>
    {
        protected override void Write(HtmlRenderer renderer, FormulaInline formula) =>
            renderer.Write(formula.Display ? Html(formula.Tex, true, formula.Written).Replace("<div ", "<span ").Replace("</div>", "</span>") : Html(formula.Tex, false, formula.Written));
    }

    sealed class BlockRenderer : HtmlObjectRenderer<FormulaBlock>
    {
        protected override void Write(HtmlRenderer renderer, FormulaBlock block)
        {
            var written = block.Lines.ToString();
            // One that has no end, or none yet, is shown as it is written.
            renderer.Write(block.Tex is { } tex ? Html(tex, true, written) : $"<p>{WebUtility.HtmlEncode(written)}</p>");
            if (block.Rest is { Length: > 0 } rest) renderer.Write($"<p>{WebUtility.HtmlEncode(rest)}</p>");
        }
    }
}

sealed class FormulaInline(string tex, bool display, string written) : LeafInline
{
    public string Tex => tex;
    public bool Display => display;
    public string Written => written;
}

sealed partial class FormulaInlineParser : InlineParser
{
    public FormulaInlineParser() => OpeningCharacters = ['\\', '$'];

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (FormulaExtension.MarksAt(slice) is not var (open, close)) return false;
        var (text, from) = (slice.Text, slice.Start + open.Length);
        var end = from;
        while (true)
        {
            end = end <= slice.End ? text.IndexOf(close, end, slice.End - end + 1, StringComparison.Ordinal) : -1;
            if (end < 0) return false;
            if (close[0] == '$' && text[end - 1] == '\\') { end++; continue; } // \$ is a dollar sign
            break;
        }
        // "It costs $5, not $10" has no formula: as in Pandoc, there is no digit behind the dollar signs, and no space inside them, unless there is one on both sides and no word between
        if (open == "$" && (end == from || end < slice.End && char.IsAsciiDigit(text[end + 1]) || slice.PeekCharExtra(-1) is var before && char.IsAsciiLetterOrDigit(before))) return false;
        if (open == "$" && (char.IsWhiteSpace(text[from]), char.IsWhiteSpace(text[end - 1])) is not (false, false) and var spaces && (spaces is not (true, true) || !IsSpacedFormula(text[from..end], text[(end + 1)..(slice.End + 1)]))) return false;
        var written = text[slice.Start..(end + close.Length)];
        processor.Inline = new FormulaInline(text[from..end], open is "\\[" or "$$", written) { Span = new(processor.GetSourcePosition(slice.Start, out var line, out var column), processor.GetSourcePosition(end + close.Length - 1)), Line = line, Column = column };
        slice.Start = end + close.Length;
        return true;
    }

    /// <summary>Models write "$ x $" too. "$ 5 and $ 10" looks the same, but has a word between, or an amount behind it.</summary>
    static bool IsSpacedFormula(string tex, string behind) => tex.Trim() is { Length: > 0 } inside && !Amount().IsMatch(behind) && (Points().IsMatch(inside) || !Word().IsMatch(Commands().Replace(inside, "")));

    [GeneratedRegex(@"^\s+\d")]
    private static partial Regex Amount();

    /// <summary>A line or a triangle: AB, ABC.</summary>
    [GeneratedRegex("^[A-Z]{2,3}$")]
    private static partial Regex Points();

    [GeneratedRegex(@"\\[A-Za-z]+(\{[^{}]*\})?")]
    private static partial Regex Commands();

    [GeneratedRegex(@"(?<!\S)\p{L}{2,}(?![^\s,.;:!?])")]
    private static partial Regex Word();
}

sealed class FormulaBlock(BlockParser parser, string close) : LeafBlock(parser)
{
    public string Close => close;

    /// <summary>The formula, once its end has been read.</summary>
    public string? Tex { get; set; }

    /// <summary>What stands behind it in the same line.</summary>
    public string? Rest { get; set; }
}

sealed class FormulaBlockParser : BlockParser
{
    public FormulaBlockParser() => OpeningCharacters = ['\\', '$'];

    public override BlockState TryOpen(BlockProcessor processor)
    {
        if (processor.IsCodeIndent || FormulaExtension.MarksAt(processor.Line) is not var (open, close) || open is "$" or "\\(") return BlockState.None;
        var line = processor.Line.ToString();
        var end = line.IndexOf(close, open.Length, StringComparison.Ordinal);
        if (end >= 0 && line[(end + close.Length)..].Trim().Length > 0) return BlockState.None; // more than a formula: an ordinary line
        var block = new FormulaBlock(this, close) { Column = processor.Column, Span = new(processor.Start, processor.Line.End) };
        processor.NewBlocks.Push(block);
        if (end < 0) return BlockState.Continue;
        block.Tex = line[open.Length..end];
        return BlockState.Break;
    }

    public override BlockState TryContinue(BlockProcessor processor, Block block)
    {
        var formula = (FormulaBlock)block;
        if (processor.IsBlankLine) return BlockState.Break; // the end was forgotten. What follows is text again.
        var line = processor.Line.ToString();
        formula.UpdateSpanEnd(processor.Line.End);
        if (line.IndexOf(formula.Close, StringComparison.Ordinal) is not (>= 0 and var end)) return BlockState.Continue;
        formula.Tex = $"{formula.Lines.ToString()[2..]}\n{line[..end]}";
        var rest = line[(end + formula.Close.Length)..].Trim();
        if (rest is "." or "," or ";") formula.Tex += $"\\text{{{rest}}}"; else formula.Rest = rest;
        return BlockState.Break;
    }
}

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.SmartyPants;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Olymp.Statements;

public sealed record StatementDiagnostic(int Line, string Code, int? Column = null, string? QuotedText = null);

public sealed class StatementSizeException() : Exception("Statement Markdown exceeds 10 MiB.");

public enum StatementSection { Description, Input, Output, Explanation, Note }

public sealed partial class StatementDocument
{
    public const int MaxSourceBytes = 10 * 1024 * 1024;
    public const string InputHeading = "Формат входных данных";
    public const string OutputHeading = "Формат выходных данных";
    public const string NoteHeading = "Примечание";
    public const string ExplanationHeading = "Пояснения к примерам";
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseMathematics()
        .UsePipeTables(new PipeTableOptions { UseGfmRules = true }).UseSmartyPants().UsePreciseSourceLocation().Build();
    private readonly MarkdownDocument _document;
    private readonly List<StatementDiagnostic> _diagnostics = [];
    private readonly List<StatementSection> _sections = [StatementSection.Description];
    private HeadingBlock? _title;
    private HeadingBlock? _afterExamples;

    private StatementDocument(string source)
    {
        Source = source;
        if (Encoding.UTF8.GetByteCount(source) > MaxSourceBytes)
        {
            _document = [];
            _diagnostics.Add(new(1, "Size"));
            return;
        }
        _document = Markdown.Parse(source, Pipeline);
        Validate();
    }

    public string Source { get; }
    public string? Title { get; private set; }
    public IReadOnlyList<StatementDiagnostic> Diagnostics => _diagnostics;
    public bool IsValid => _diagnostics.Count == 0;
    public IReadOnlyList<StatementSection> Sections => _sections;
    public static StatementDocument Parse(string source) => new(source);

    private void Error(MarkdownObject node, string code) => _diagnostics.Add(new(node.Line + 1, code));

    private void Validate()
    {
        if (_document.FirstOrDefault() is HeadingBlock { Level: 1 } title
            && PlainText(title.Inline) is { } name && !string.IsNullOrWhiteSpace(name))
        {
            _title = title;
            Title = name.Trim();
        }
        else _diagnostics.Add(new(1, "Title"));
        int section = 0;
        foreach (var block in _document)
        {
            if (block == _title)
            {
                ValidateInline(_title.Inline!);
                continue;
            }
            if (block is HeadingBlock heading)
            {
                string text = PlainText(heading.Inline) ?? "";
                string? expected = section switch { 0 => InputHeading, 1 => OutputHeading, 2 or 3 => NoteHeading, _ => null };
                if (heading.Level != 2 || (text != expected && !(section == 2 && text == ExplanationHeading))) Error(heading, "Section");
                else
                {
                    _sections.Add(GetSection(text));
                    if (section == 2) _afterExamples = heading;
                    section = text == NoteHeading ? 4 : section + 1;
                }
            }
            ValidateBlock(block);
        }
        if (section < 2) _diagnostics.Add(new(1, "Sections"));
    }

    private void ValidateBlock(Block block)
    {
        switch (block)
        {
            case Table table:
                ValidateTable(table);
                return;
            case LinkReferenceDefinitionGroup:
                return;
            case MathBlock math:
                if (math.ClosingFencedCharCount == 0 || !StatementMath.IsSupported(math.Lines.ToString())) Error(math, "Math");
                break;
            case HeadingBlock:
            case ParagraphBlock:
                break;
            case FencedCodeBlock code:
                if (code.ClosingFencedCharCount == 0) Error(code, "Construct");
                return;
            case ListBlock:
            case ListItemBlock:
                break;
            default:
                Error(block, "Construct");
                return;
        }
        if (block is LeafBlock { Inline: { } inline }) ValidateInline(inline);
        if (block is ContainerBlock container)
            foreach (var child in container)
            {
                if (child is HeadingBlock) Error(child, "Section");
                ValidateBlock(child);
            }
    }

    private void ValidateInline(ContainerInline container, bool inTable = false, bool checkQuotes = true)
    {
        foreach (var inline in container)
            switch (inline)
            {
                case MathInline math:
                    if (!StatementMath.IsSupported(math.Content.ToString())) Error(math, "Math");
                    break;
                case EmphasisInline emphasis when emphasis.DelimiterCount is 1 or 2:
                    ValidateInline(emphasis, inTable, checkQuotes: false);
                    break;
                case LiteralInline literal:
                    if (literal.Content.ToString().Contains('$')) Error(literal, "Math");
                    break;
                case LineBreakInline { IsHard: true } when inTable:
                    Error(inline, "Construct");
                    break;
                case CodeInline:
                case LineBreakInline:
                case SmartyPant:
                    break;
                case LinkInline { IsImage: true } image when !inTable:
                    if (!AddImage(image)) Error(image, "Image");
                    break;
                default:
                    Error(inline, "Construct");
                    break;
            }
        if (checkQuotes) ValidateQuotes(container);
    }

    private readonly record struct QuoteMark(int Position, int Length, char Kind, bool Recognized, int Line);

    private void ValidateQuotes(ContainerInline container)
    {
        var marks = new List<QuoteMark>();
        CollectQuoteMarks(container, marks);
        var opening = new Dictionary<char, QuoteMark>();
        foreach (var mark in marks)
        {
            if (!opening.Remove(mark.Kind, out var first))
            {
                opening.Add(mark.Kind, mark);
                continue;
            }
            if (first.Recognized && mark.Recognized) continue;
            int end = mark.Position, escapes = 0;
            for (int index = end - 1; index >= 0 && Source[index] == '\\'; index--) escapes++;
            if (escapes % 2 != 0) end--;
            AddQuoteDiagnostic(first.Recognized ? mark : first, Source[(first.Position + first.Length)..end]);
        }
        foreach (var mark in opening.Values.Where(mark => !mark.Recognized)) AddQuoteDiagnostic(mark, null);
    }

    private void AddQuoteDiagnostic(QuoteMark mark, string? quotedText)
    {
        int lineStart = Source.LastIndexOf('\n', mark.Position) + 1;
        _diagnostics.Add(new(mark.Line + 1, "Quote", mark.Position - lineStart + 1, quotedText));
    }

    private void CollectQuoteMarks(ContainerInline container, List<QuoteMark> marks)
    {
        foreach (var inline in container)
        {
            if (inline is EmphasisInline emphasis)
            {
                CollectQuoteMarks(emphasis, marks);
                continue;
            }
            if (inline is SmartyPant smart && smart.Type is SmartyPantType.LeftQuote or SmartyPantType.RightQuote
                or SmartyPantType.LeftDoubleQuote or SmartyPantType.RightDoubleQuote or SmartyPantType.LeftAngleQuote or SmartyPantType.RightAngleQuote)
            {
                char character = Source[smart.Span.Start];
                if (character is '\'' or '"' or '<' or '>')
                    marks.Add(new(smart.Span.Start, smart.Span.Length, character == '>' ? '<' : character, true, smart.Line));
                continue;
            }
            if (inline is not LiteralInline literal) continue;
            var text = literal.Content.AsSpan();
            for (int index = 0; index < text.Length; index++)
            {
                char before = index > 0 ? text[index - 1]
                    : literal.PreviousSibling is LiteralInline previous && !previous.Content.IsEmpty ? previous.Content.AsSpan()[^1] : '\0';
                char after = index + 1 < text.Length ? text[index + 1]
                    : literal.NextSibling is LiteralInline next && !next.Content.IsEmpty ? next.Content.AsSpan()[0] : '\0';
                if (text[index] == '"' || (text[index] == '<' && after == '<' && before != '<') || (text[index] == '>' && after == '>' && before != '>')
                    || (text[index] == '\'' && !(char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after))))
                {
                    var original = Source.AsSpan(literal.Span.Start, literal.Span.Length);
                    int position = literal.Span.Start + Math.Max(0, original.IndexOf(text)) + index;
                    bool angle = text[index] is '<' or '>';
                    int length = angle ? Source.IndexOf(text[index], position + 1) - position + 1 : 1;
                    marks.Add(new(position, length, angle ? '<' : text[index], false, literal.Line));
                    if (angle && index + 1 < text.Length) index++;
                }
            }
        }
    }

    public string Html(StatementSection section)
    {
        if (!IsValid) throw new InvalidOperationException("Invalid statement.");
        var result = new StringBuilder();
        var current = StatementSection.Description;
        foreach (var block in _document)
        {
            if (block == _title) continue;
            if (block is HeadingBlock heading) current = GetSection(PlainText(heading.Inline)!);
            else if (current == section) RenderBlock(result, block, false);
        }
        return result.ToString();
    }

    private static StatementSection GetSection(string heading) => heading switch
    {
        InputHeading => StatementSection.Input,
        OutputHeading => StatementSection.Output,
        ExplanationHeading => StatementSection.Explanation,
        _ => StatementSection.Note
    };

    public string Latex(bool notesOnly = false, string imagePrefix = "", int exampleCount = 0)
    {
        if (!IsValid) throw new InvalidOperationException("Invalid statement.");
        var result = new StringBuilder();
        bool inNotes = false;
        foreach (var block in _document)
        {
            if (block == _title) continue;
            if (block == _afterExamples) inNotes = true;
            if (notesOnly != inNotes) continue;
            RenderBlock(result, block, true, imagePrefix: imagePrefix, exampleCount: exampleCount);
        }
        return result.ToString();
    }

    private void RenderBlock(StringBuilder result, Block block, bool latex, int orderedDepth = 0, string imagePrefix = "", int exampleCount = 0)
    {
        switch (block)
        {
            case Table table:
                RenderTable(result, table, latex);
                break;
            case MathBlock math:
                RenderMath(result, math.Lines.ToString(), true, latex);
                break;
            case HeadingBlock heading:
                string text = PlainText(heading.Inline)!;
                result.Append(text switch
                {
                    InputHeading => "\\InputFile\n",
                    OutputHeading => "\\OutputFile\n",
                    ExplanationHeading => exampleCount == 1 ? "\\Explanation\n" : "\\Explanations\n",
                    _ => "\\Note\n"
                });
                break;
            case ParagraphBlock paragraph:
                if (!latex) result.Append(paragraph.Parent is ListItemBlock
                    ? paragraph == paragraph.Parent.FirstOrDefault() ? "<p class=\"mb-0\">" : "<p class=\"mt-2 mb-0\">"
                    : "<p class=\"mb-2\">");
                RenderInline(result, paragraph.Inline!, latex, imagePrefix);
                result.Append(latex ? "\n\n" : "</p>");
                break;
            case FencedCodeBlock code:
                string literal = code.Lines.ToString();
                if (latex)
                {
                    result.Append("\\begin{flushleft}\\ttfamily\n");
                    foreach (string line in literal.Split('\n'))
                        result.Append("\\mbox{").Append(EscapeCode(line.TrimEnd('\r'))).Append("}\\\\\n");
                    result.Append("\\end{flushleft}\n\n");
                }
                else result.Append("<pre class=\"fs-6 mb-2\"><code>").Append(Escape(ExpandTabs(literal), false)).Append("</code></pre>");
                break;
            case ListBlock list:
                string tag = list.IsOrdered ? "ol" : "ul", environment = list.IsOrdered ? "shortnums" : "shortitems";
                result.Append(latex ? $"\\begin{{{environment}}}\n" : list.IsOrdered ? $"<ol start=\"{list.OrderedStart}\"" : "<ul");
                if (!latex) result.Append(list.Parent is ListItemBlock ? " class=\"mb-0\">" : " class=\"mb-2\">");
                if (latex && list.IsOrdered && int.TryParse(list.OrderedStart, out int start) && start != 1)
                    result.Append("\\setcounter{enum").Append('i', orderedDepth + 1).Append("}{").Append(start - 1).Append("}\n");
                foreach (var child in list) RenderBlock(result, child, latex, orderedDepth + (list.IsOrdered ? 1 : 0), imagePrefix);
                result.Append(latex ? $"\\end{{{environment}}}\n\n" : $"</{tag}>");
                break;
            case ListItemBlock item:
                result.Append(latex ? "\\item " : "<li>");
                foreach (var child in item) RenderBlock(result, child, latex, orderedDepth, imagePrefix);
                if (latex)
                {
                    while (result[^1] == '\n') result.Length--;
                    result.Append('\n');
                }
                else result.Append("</li>");
                break;
        }
    }

    private void RenderInline(StringBuilder result, ContainerInline container, bool latex, string imagePrefix)
    {
        foreach (var inline in container)
            switch (inline)
            {
                case LiteralInline literal:
                    string text = literal.Content.ToString();
                    text = DashSpacePattern.Replace(text, "\u00a0");
                    result.Append(Escape(text, latex));
                    break;
                case SmartyPant quote:
                    if (quote.Type is SmartyPantType.Dash2 or SmartyPantType.Dash3) TieTrailingSpace(result, latex);
                    result.Append(Escape(SmartText(quote), latex));
                    break;
                case CodeInline code:
                    bool single = StringInfo.ParseCombiningCharacters(code.Content).Length == 1;
                    result.Append(latex ? single ? "`" : "<<" : single ? "‘" : "«")
                        .Append(latex ? "\\t{" : "<code class=\"text-body fs-6\">")
                        .Append(latex ? EscapeCode(code.Content) : Escape(code.Content, false))
                        .Append(latex ? single ? "}'" : "}>>" : single ? "</code>’" : "</code>»");
                    break;
                case MathInline math:
                    if (StartsWithSingleSymbol(math)) TieTrailingSpace(result, latex);
                    RenderMath(result, math.Content.ToString(), false, latex);
                    break;
                case EmphasisInline emphasis:
                    if (StartsWithSingleSymbol(emphasis)) TieTrailingSpace(result, latex);
                    string tag = emphasis.DelimiterCount == 2 ? "strong" : "em";
                    result.Append(latex ? emphasis.DelimiterCount == 2 ? "\\textbf{" : "\\emph{" : $"<{tag}>");
                    RenderInline(result, emphasis, latex, imagePrefix);
                    result.Append(latex ? "}" : $"</{tag}>");
                    break;
                case LinkInline { IsImage: true } image:
                    var file = _images[image.Url!];
                    if (latex) result.Append("\\statementimage{").Append(imagePrefix).Append(file.Filename).Append('}');
                    else
                    {
                        result.Append("<img class=\"img-fluid\" src=\"").Append(Escape(file.DataUrl, false))
                            .Append("\" alt=\"").Append(Escape(ImageDescription(image), false)).Append('"');
                        if (image.Title is { } title) result.Append(" title=\"").Append(Escape(title, false)).Append('"');
                        result.Append('>');
                    }
                    break;
                case LineBreakInline line:
                    bool tie = !line.IsHard && (StartsWithSingleSymbol(line.NextSibling)
                        || StartsWithDash(line.NextSibling));
                    result.Append(line.IsHard ? latex ? "\\\\\n" : "<br>" : tie ? Escape("\u00a0", latex) : "\n");
                    break;
            }
    }

    private static bool StartsWithSingleSymbol(Inline? inline) => inline switch
    {
        MathInline math => math.Content.AsSpan() is [var symbol] && char.IsLetterOrDigit(symbol),
        EmphasisInline emphasis => StartsWithSingleSymbol(emphasis.FirstChild),
        _ => false
    };

    private static string? PlainText(ContainerInline? inline) => inline is not null && inline.All(i => i is LiteralInline or SmartyPant)
        ? string.Concat(inline.Select(i => i is SmartyPant quote ? SmartText(quote) : ((LiteralInline)i).Content.ToString()))
        : null;

    private static string SmartText(SmartyPant quote) => quote.Type switch
    {
        SmartyPantType.LeftQuote => "‘",
        SmartyPantType.RightQuote => "’",
        SmartyPantType.LeftDoubleQuote => "“",
        SmartyPantType.RightDoubleQuote => "”",
        SmartyPantType.LeftAngleQuote => "«",
        SmartyPantType.RightAngleQuote => "»",
        SmartyPantType.Ellipsis => "…",
        SmartyPantType.Dash2 => "–",
        SmartyPantType.Dash3 => "\u2014",
        _ => quote.ToString()
    };

    private static bool StartsWithDash(Inline? inline) => inline switch
    {
        SmartyPant { Type: SmartyPantType.Dash2 or SmartyPantType.Dash3 } => true,
        LiteralInline literal when literal.Content.IsEmpty => StartsWithDash(literal.NextSibling),
        LiteralInline literal => DashStartPattern.IsMatch(literal.Content.ToString()),
        _ => false
    };

    private static void TieTrailingSpace(StringBuilder result, bool latex)
    {
        int start = result.Length;
        while (start > 0 && result[start - 1] is ' ' or '\t') start--;
        if (start < result.Length && start > 0 && !char.IsWhiteSpace(result[start - 1]))
        {
            result.Length = start;
            result.Append(Escape("\u00a0", latex));
        }
    }

    [GeneratedRegex(@"[ \t]+(?=(?:-{2,3}|\u2013|\u2014)(?:\s|$))")]
    private static partial Regex DashSpacePattern { get; }

    [GeneratedRegex(@"^(?:-{2,3}|\u2013|\u2014)(?:\s|$)")]
    private static partial Regex DashStartPattern { get; }

    private static void RenderMath(StringBuilder result, string expression, bool display, bool latex)
    {
        string normalized = StatementMath.Normalize(expression);
        if (latex) result.Append(display ? "\\[\n" : "$").Append(normalized).Append(display ? "\n\\]\n" : "$");
        else result.Append(display ? "<div class=\"statement-math\" data-display=\"true\">" : "<span class=\"statement-math\">")
            .Append(WebUtility.HtmlEncode(normalized)).Append(display ? "</div>" : "</span>");
    }

    private static string ExpandTabs(string value)
    {
        var expanded = new StringBuilder();
        int column = 0;
        foreach (char character in value)
        {
            if (character == '\t')
            {
                int spaces = 4 - (column % 4);
                expanded.Append(' ', spaces);
                column += spaces;
            }
            else
            {
                expanded.Append(character);
                column = character == '\n' ? 0 : column + 1;
            }
        }
        return expanded.ToString();
    }

    private static string EscapeCode(string value)
    {
        var result = new StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(ExpandTabs(value).Normalize(NormalizationForm.FormC));
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            string escaped = element == "\u00a0" ? element : Escape(element, true);
            result.Append(element switch
            {
                "-" or "`" or "'" => "{" + escaped + "}",
                " " => "\\ ",
                _ => escaped
            });
        }
        return result.ToString();
    }

    public static string Escape(string value, bool latex)
    {
        if (!latex) return WebUtility.HtmlEncode(value);
        var result = new StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(value.Normalize(NormalizationForm.FormC));
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (element.Length == 2 && element[1] == '\u0301')
            {
                result.Append("\\'{").Append(element[0]).Append('}');
                continue;
            }
            foreach (char character in element)
                result.Append(character switch
                {
                    '\\' => "\\textbackslash{}",
                    '{' => "\\{",
                    '}' => "\\}",
                    '$' => "\\$",
                    '&' => "\\&",
                    '#' => "\\#",
                    '%' => "\\%",
                    '_' => "\\_",
                    '~' => "\\textasciitilde{}",
                    '^' => "\\textasciicircum{}",
                    '\u00a0' => "~",
                    '<' => "\\textless{}",
                    '>' => "\\textgreater{}",
                    _ => character.ToString()
                });
        }
        return result.ToString();
    }
}

public static partial class StatementMath
{
    private static readonly HashSet<string> Commands = new(("frac dfrac tfrac sqrt sum prod min max gcd log ln exp sin cos tan bmod pmod mod "
        + "alpha beta gamma delta epsilon varepsilon zeta eta theta vartheta iota kappa lambda mu nu xi pi varpi rho varrho sigma varsigma tau upsilon phi varphi chi psi omega "
        + "Gamma Delta Theta Lambda Xi Pi Sigma Upsilon Phi Psi Omega "
        + "le leq leqslant ge geq geqslant ne neq lt gt approx sim equiv in notin subset subseteq supset supseteq cup cap emptyset varnothing forall exists "
        + "times cdot circ div pm mp dots ldots cdots vdots ddots infty to rightarrow leftarrow leftrightarrow Rightarrow Leftarrow Leftrightarrow "
        + "left right big Big bigg Bigg lvert rvert lVert rVert langle rangle lceil rceil lfloor rfloor "
        + "limits nolimits overline underline binom dbinom tbinom mathrm mathbf mathit mathbb mathcal text quad qquad begin end").Split(' '), StringComparer.Ordinal);

    [GeneratedRegex(@"\\([a-zA-Z]+|.)", RegexOptions.Singleline)]
    private static partial Regex CommandPattern { get; }

    [GeneratedRegex(@"\\(begin|end)\{([^{}]*)\}")]
    private static partial Regex EnvironmentPattern { get; }

    [GeneratedRegex(@"\\text\{([^{}]*)\}")]
    private static partial Regex TextPattern { get; }

    private static readonly string[] DelimiterCommands = [@"\{", @"\}", @"\langle", @"\rangle", @"\lceil", @"\rceil", @"\lfloor", @"\rfloor", @"\lvert", @"\rvert", @"\lVert", @"\rVert", @"\|"];

    public static string Normalize(string value)
    {
        var groups = TextPattern.Matches(value);
        if (groups.Count == 0) return NormalizePart(value);
        var result = new StringBuilder();
        int position = 0;
        foreach (Match group in groups)
        {
            result.Append(NormalizePart(value[position..group.Index]));
            result.Append(NormalizePart(group.Value, inText: true));
            position = group.Index + group.Length;
        }
        return result.Append(NormalizePart(value[position..])).ToString();
    }

    private static string NormalizePart(string value, bool inText = false) => CommandPattern.Replace(value.Replace("≤", @"\le ", StringComparison.Ordinal)
        .Replace("≥", @"\ge ", StringComparison.Ordinal).Replace("≠", @"\ne ", StringComparison.Ordinal)
        .Replace("×", @"\times ", StringComparison.Ordinal).Replace("…", inText ? "…" : @"\ldots ", StringComparison.Ordinal)
        .Replace("−", "-", StringComparison.Ordinal), match => match.Groups[1].Value switch
        {
            "lt" => "<",
            "gt" => ">",
            _ => match.Value
        });

    public static bool IsSupported(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 16000) return false;
        value = Normalize(value);
        foreach (Match match in CommandPattern.Matches(value))
        {
            string command = match.Groups[1].Value;
            if (!Commands.Contains(command) && !(command.Length == 1 && ",;:! {}_%#$&|\\".Contains(command, StringComparison.Ordinal))) return false;
        }
        int delimiters = 0;
        foreach (Match match in CommandPattern.Matches(value))
        {
            if (match.Groups[1].Value is not ("left" or "right")) continue;
            if (match.Groups[1].Value == "left") delimiters++;
            else if (--delimiters < 0) return false;
            string next = value[(match.Index + match.Length)..].TrimStart();
            if (next.Length == 0 || (!".()[]|/".Contains(next[0]) && !DelimiterCommands.Any(next.StartsWith))) return false;
        }
        if (delimiters != 0) return false;
        var textGroups = TextPattern.Matches(value);
        if (CommandPattern.Matches(value).Count(m => m.Groups[1].Value == "text") != textGroups.Count
            || textGroups.Any(m => m.Groups[1].Value.Any(c => "_$&^#%\\".Contains(c)))) return false;
        if (TextPattern.Replace(value, "").Any(c => c is >= '\u0400' and <= '\u052f')) return false;
        var environments = new Stack<string>();
        int environmentCount = 0;
        foreach (Match match in EnvironmentPattern.Matches(value))
        {
            environmentCount++;
            string environment = match.Groups[2].Value;
            if (environment is not ("cases" or "aligned")) return false;
            if (match.Groups[1].Value == "begin") environments.Push(environment);
            else if (!environments.TryPop(out string? opening) || opening != environment) return false;
        }
        if (environments.Count != 0) return false;
        if (CommandPattern.Matches(value).Count(m => m.Groups[1].Value is "begin" or "end") != environmentCount) return false;
        if (environmentCount == 0 && value.Contains('&')) return false;
        string remaining = CommandPattern.Replace(value, "");
        int braces = 0;
        foreach (char character in remaining)
        {
            if (character == '{' && ++braces > 32) return false;
            if (character == '}' && --braces < 0) return false;
            if (character is '%' or '#' or '$' or '\\' || (char.IsControl(character) && !char.IsWhiteSpace(character))) return false;
        }
        int position = 0;
        return braces == 0 && ReadSequence(value, ref position, '\0', 0);
    }

    private static bool ReadSequence(string value, ref int position, char closing, int depth)
    {
        if (depth > 32) return false;
        while (position < value.Length)
        {
            if (value[position] == closing) { position++; return true; }
            if (char.IsWhiteSpace(value[position])) { position++; continue; }
            if (value[position] is '^' or '_')
            {
                position++;
                if (!ReadAtom(value, ref position, depth + 1)) return false;
            }
            else if (!ReadAtom(value, ref position, depth + 1)) return false;
        }
        return closing == '\0';
    }

    private static bool ReadAtom(string value, ref int position, int depth)
    {
        if (depth > 32) return false;
        while (position < value.Length && char.IsWhiteSpace(value[position])) position++;
        if (position == value.Length || value[position] is '}' or '^' or '_') return false;
        char next = value[position++];
        if (next == '{') return ReadSequence(value, ref position, '}', depth + 1);
        if (next != '\\') return true;
        int start = position;
        while (position < value.Length && char.IsAsciiLetter(value[position])) position++;
        if (start == position) { position++; return position <= value.Length; }
        string command = value[start..position];
        if (command is "sqrt")
        {
            while (position < value.Length && char.IsWhiteSpace(value[position])) position++;
            if (position < value.Length && value[position] == '[')
            {
                position++;
                if (!ReadSequence(value, ref position, ']', depth + 1)) return false;
            }
        }
        int arguments = command switch
        {
            "frac" or "dfrac" or "tfrac" or "binom" or "dbinom" or "tbinom" => 2,
            "sqrt" or "overline" or "underline" or "mathrm" or "mathbf" or "mathit" or "mathbb" or "mathcal" or "text" or "begin" or "end" or "pmod" or "mod" => 1,
            _ => 0
        };
        for (int i = 0; i < arguments; i++)
            if (!ReadAtom(value, ref position, depth + 1)) return false;
        return true;
    }
}

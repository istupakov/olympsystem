using System.Net;

using Olymp.Statements;

using Xunit;

namespace Olymp.Tests.Statements;

public class StatementQuoteTests
{
    [Theory]
    [InlineData("\"text\" 'single' don't", "“text” ‘single’ don't")]
    [InlineData("\"слово\", 'буква'", "“слово”, ‘буква’")]
    [InlineData("He said: \"'yes'.\"", "He said: “‘yes’.”")]
    [InlineData("\"don't\" and \"can't\"", "“don't” and “can't”")]
    [InlineData("‘single’ “double” «русские»", "‘single’ “double” «русские»")]
    [InlineData("word... -- next --- last <<text>>", "word…\u00a0– next\u00a0\u2014 last «text»")]
    [InlineData("don't O'Brien a'1 1'a 1'2 д'Артаньян", "don't O'Brien a'1 1'a 1'2 д'Артаньян")]
    [InlineData("«А давайте составлять уравнения!» и “этого уже достаточно.”", "«А давайте составлять уравнения!» и “этого уже достаточно.”")]
    public async Task QuotesRenderConsistentlyWithoutChangingMarkdown(string content, string expected)
    {
        string source = StatementImageTests.Source(content);
        var document = StatementDocument.Parse(source);
        Assert.Empty(document.Diagnostics);
        Assert.Contains(expected, WebUtility.HtmlDecode(document.Html(StatementSection.Input)));
        Assert.Contains(StatementDocument.Escape(expected, true).Replace(" – ", "~– ", StringComparison.Ordinal).Replace(" \u2014 ", "~\u2014 ", StringComparison.Ordinal), document.Latex());
        Assert.Equal(source, document.Source);
        Assert.Equal(source, document.MarkdownWithImageFiles());
        Assert.Equal(source, await StatementDocument.EmbedImagesAsync(source,
            (_, _) => throw new InvalidOperationException("No images to load."), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void QuotesWorkAcrossEmphasisMathAndLineBreaks()
    {
        var document = StatementDocument.Parse(StatementImageTests.Source("\"**bold**\" and \"$x$\" here.\n\n'first\nlast'"));
        Assert.Empty(document.Diagnostics);
        string html = WebUtility.HtmlDecode(document.Html(StatementSection.Input));
        Assert.Contains("“<strong>bold</strong>”", html);
        Assert.Contains("“<span class=\"statement-math\">x</span>”", html);
        Assert.Contains("‘first\nlast’", html);
        Assert.Contains("“\\textbf{bold}”", document.Latex());
        Assert.Contains("“$x$”", document.Latex());
    }

    [Theory]
    [InlineData("\"$x$\".")]
    [InlineData("<<$-1$>>.")]
    [InlineData("<<Дай поспать!>>, и будильник перестанет звонить.")]
    [InlineData("\"А давайте составлять уравнения!\".")]
    [InlineData("\"этого уже достаточно.\".")]
    [InlineData("\"$A$ мартышек + $B$ попугаев = $C$ желудей \"отрицательные значения")]
    [InlineData("'first")]
    [InlineData("last'")]
    [InlineData("'$x$'.")]
    [InlineData("<<first")]
    [InlineData("last>>")]
    [InlineData("**\"$x$\".**")]
    [InlineData("\\\"text\\\"")]
    [InlineData("\\<\\<$x$\\>\\>")]
    public void UnrecognizedQuotesPreventRendering(string content)
    {
        string source = StatementImageTests.Source(content);
        var document = StatementDocument.Parse(source);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "Quote");
        Assert.All(document.Diagnostics.Where(diagnostic => diagnostic.Code == "Quote"), diagnostic =>
        {
            Assert.NotNull(diagnostic.Column);
            Assert.Contains(source.Split('\n')[diagnostic.Line - 1][diagnostic.Column.Value - 1], "\"<>'");
        });
        Assert.Throws<InvalidOperationException>(() => document.Html(StatementSection.Input));
        Assert.Throws<InvalidOperationException>(() => document.Latex());
    }

    [Theory]
    [InlineData("# \"Title!\".\n\nText", 1, 3)]
    [InlineData("# Title\n\nText\n\"$x$\".", 4, 1)]
    [InlineData("# Title\n\n| Column |\n| --- |\n| \"$x$\". |", 5, 3)]
    public void QuoteDiagnosticsIncludeTheSourcePositionInTitlesTextAndTables(string content, int line, int column)
    {
        var document = StatementDocument.Parse(content + "\n\n## Формат входных данных\n\nText\n\n## Формат выходных данных\n\nText");
        Assert.NotEmpty(document.Diagnostics);
        Assert.All(document.Diagnostics, diagnostic =>
        {
            Assert.Equal(line, diagnostic.Line);
            Assert.Equal("Quote", diagnostic.Code);
        });
        Assert.Equal(column, document.Diagnostics[0].Column);
    }

    [Fact]
    public void QuoteDiagnosticsShowTheWholeQuotedTextWithoutSurroundingProse()
    {
        string quoted = new string('x', 200) + "!";
        string content = new string('a', 100) + " \"" + quoted + "\"." + new string('b', 100);
        var document = StatementDocument.Parse(StatementImageTests.Source(content));
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal(102, diagnostic.Column);
        Assert.Equal(quoted, diagnostic.QuotedText);
    }

    [Theory]
    [InlineData("\"Valid\" and \"bad!\".", "bad!")]
    [InlineData("\"$x$\" and <<$-1$>>.", "$-1$")]
    [InlineData("\"`code with a \" quote`!\".", "`code with a \" quote`!")]
    [InlineData("<<**$x$**>>.", "**$x$**")]
    [InlineData("'**$x$**'.", "**$x$**")]
    [InlineData("\"first\nlast!\".", "first\nlast!")]
    [InlineData("\"$f'(x)$\".", "$f'(x)$")]
    [InlineData("\\\"literal\\\"", "literal")]
    [InlineData("\\<\\<$x$\\>\\>", "$x$")]
    public void QuoteContentsAreTakenFromTheMatchingPair(string content, string expected)
    {
        var document = StatementDocument.Parse(StatementImageTests.Source(content));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.QuotedText == expected);
    }

    [Theory]
    [InlineData("'first")]
    [InlineData("last'")]
    [InlineData("<<first")]
    [InlineData("last>>")]
    public void UnpairedQuotesHaveAPositionWithoutInventingQuotedText(string content)
    {
        var document = StatementDocument.Parse(StatementImageTests.Source(content));
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal("Quote", diagnostic.Code);
        Assert.NotNull(diagnostic.Column);
        Assert.Null(diagnostic.QuotedText);
    }

    [Fact]
    public void CodeAndMathKeepStraightQuotesAndApostrophes()
    {
        const string math = "f'(x) + \\text{\"don't\" ... -- --- <<text>>}";
        var document = StatementDocument.Parse(StatementImageTests.Source("`\"code\" can't ... -- --- <<text>>`\n\n```\n\"code\" 'single' can't ... -- --- <<text>>\n```\n\n$" + math + "$"));
        Assert.Empty(document.Diagnostics);
        string html = WebUtility.HtmlDecode(document.Html(StatementSection.Input)), tex = document.Latex();
        Assert.Contains("<code class=\"text-body fs-6\">\"code\" can't ... -- --- <<text>></code>", html);
        Assert.Contains("<code>\"code\" 'single' can't", html);
        Assert.Contains(math, html);
        Assert.Contains("$" + math + "$", tex);
        Assert.Contains("can{'}t", tex);
        Assert.DoesNotContain("“code”", html);
        Assert.DoesNotContain("can’t", tex);
    }

    [Fact]
    public void TitlesAndTablesSupportQuotesWithoutAllowingFormattedTitles()
    {
        string source = StatementImageTests.Source("| \"Column\" | 'Value' |\n| --- | --- |\n| don't | <<**bold**>> here... -- next --- last |")
            .Replace("# Двоичная строка", "# \"Title\" and 'B' don't... <<text>>", StringComparison.Ordinal);
        var document = StatementDocument.Parse(source);
        Assert.Empty(document.Diagnostics);
        Assert.Equal("“Title” and ‘B’ don't… «text»", document.Title);
        Assert.Contains("“Column”", WebUtility.HtmlDecode(document.Html(StatementSection.Input)));
        Assert.Contains("‘Value’", document.Latex());
        Assert.Contains("don't", document.Latex());
        Assert.Contains("«\\textbf{bold}» here…~– next~\u2014 last", document.Latex());
        var formatted = StatementDocument.Parse(source.Replace("# \"Title\"", "# **Title**", StringComparison.Ordinal));
        Assert.Contains(formatted.Diagnostics, d => d.Code == "Title");
    }
}

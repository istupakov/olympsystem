using System.Xml.Linq;

using Olymp.Statements;

using Xunit;

namespace Olymp.Tests.Statements;

public class StatementTableTests
{
    public const string Table = """
        | Символ | Значение | Число |
        | :---: | :--- | ---: |
        | `#` | **стена** и *текст* & знак | $n \le 10^9$ |
        | `\|` | | 2 |
        """;

    [Fact]
    public void RendersBordersAlignmentHeaderSemanticsAndInlineContentInHtmlAndTex()
    {
        var document = StatementDocument.Parse(StatementImageTests.Source(Table));
        Assert.Empty(document.Diagnostics);
        var table = XDocument.Parse("<root>" + document.Html(StatementSection.Input) + "</root>").Descendants("table").Single();
        Assert.Contains("table-bordered", table.Attribute("class")!.Value);
        Assert.Contains("w-auto", table.Attribute("class")!.Value);
        Assert.Equal("table-responsive", table.Parent!.Attribute("class")!.Value);
        Assert.Equal(3, table.Descendants("tr").Count());
        var headers = table.Element("thead")!.Descendants("th").ToArray();
        Assert.Equal(3, headers.Length);
        Assert.All(headers, cell =>
        {
            Assert.Equal("col", cell.Attribute("scope")!.Value);
            Assert.Contains("fw-normal", cell.Attribute("class")!.Value);
        });
        Assert.Contains("text-center", headers[0].Attribute("class")!.Value);
        Assert.Contains("text-start", headers[1].Attribute("class")!.Value);
        Assert.Contains("text-end", headers[2].Attribute("class")!.Value);
        var codes = table.Element("tbody")!.Descendants("code").ToArray();
        Assert.Equal("#", codes[0].Value);
        Assert.Equal("стена", table.Descendants("strong").Single().Value);
        Assert.Equal("statement-math", table.Descendants("span").Single().Attribute("class")!.Value);
        Assert.Equal("|", codes[1].Value);
        string tex = document.Latex();
        Assert.Contains("\\noindent\\begin{tabular}{|c|l|r|}\n\\hline\nСимвол & Значение & Число \\\\ \\hline\n", tex);
        Assert.Contains("`\\t{\\#}' & \\textbf{стена} и \\emph{текст} \\& знак & $n \\le 10^9$ \\\\ \\hline", tex);
        Assert.Contains(" &  & 2 \\\\ \\hline\n\\end{tabular}\n\n", tex);
        Assert.DoesNotContain("\\textbf{Символ}", tex);
    }

    [Fact]
    public void DefaultAlignmentIsLeftAndTablesStayInNotesOrListItems()
    {
        const string table = "| A | B |\n| --- | --- |\n| 1 | 2 |";
        var notes = StatementDocument.Parse(StatementImageTests.Source("Текст.").Replace("*Пояснение*.", table, StringComparison.Ordinal));
        Assert.Empty(notes.Diagnostics);
        Assert.DoesNotContain("tabular", notes.Latex());
        Assert.Contains("\\begin{tabular}{|l|l|}", notes.Latex(notesOnly: true));
        var nested = StatementDocument.Parse(StatementImageTests.Source("- Список\n\n  " + table.Replace("\n", "\n  ", StringComparison.Ordinal)));
        Assert.Empty(nested.Diagnostics);
        Assert.Contains("\\begin{tabular}{|l|l|}", nested.Latex());
        Assert.Contains("<li><p class=\"mb-0\">Список</p><div class=\"table-responsive\">", nested.Html(StatementSection.Input));
    }

    [Theory]
    [InlineData("<img src=x onerror=alert(1)>", "Construct")]
    [InlineData("[link](https://example.test)", "Construct")]
    [InlineData("$\\input{secret}$", "Math")]
    [InlineData("![Image](image.png)", "Construct")]
    [InlineData("**![Image](image.png)**", "Construct")]
    public void UnsupportedContentInCellsRetainsSourceDiagnostics(string content, string code)
    {
        var document = StatementDocument.Parse(StatementImageTests.Source("| A |\n| --- |\n| " + content + " |"));
        Assert.False(document.IsValid);
        Assert.Contains(document.Diagnostics, error => error.Code == code && error.Line > 1);
    }
}

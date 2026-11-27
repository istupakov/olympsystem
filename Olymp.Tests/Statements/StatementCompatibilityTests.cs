using System.IO.Compression;
using System.Net;

using Olymp.Statements;

using Xunit;

namespace Olymp.Tests.Statements;

public class StatementCompatibilityTests
{
    public const string CardsFormula = @"r_1, r_2 \in \{ \text{`1',…, `5', `E', `D'}\}";

    [Theory]
    [InlineData(0, "Explanations")]
    [InlineData(1, "Explanation")]
    [InlineData(2, "Explanations")]
    public async Task ExplanationsFollowExamplesAndSelectHeadingByExampleCount(int count, string command)
    {
        var document = StatementDocument.Parse(StatementTests.Source.Replace(StatementDocument.NoteHeading, StatementDocument.ExplanationHeading, StringComparison.Ordinal));
        Assert.Empty(document.Diagnostics);
        Assert.Contains("Пояснения к примерам", document.Html(notesOnly: true));
        Assert.DoesNotContain("Пояснения к примерам", document.Html());
        Assert.StartsWith("\\" + command + "\n", document.Latex(notesOnly: true, exampleCount: count));
        using var stream = new MemoryStream();
        var token = TestContext.Current.CancellationToken;
        var examples = Enumerable.Range(0, count).Select(_ => new StatementExample("1\n"u8.ToArray(), "2\n"u8.ToArray())).ToArray();
        await StatementTexArchive.WriteAsync(stream, "Contest", "test", DateTimeOffset.UnixEpoch,
            [new(1, "Problem", 1, 256, document, examples)], "Missing", token);
        stream.Position = 0;
        using var archive = new ZipArchive(stream);
        using var reader = new StreamReader(archive.GetEntry("problem01.tex")!.Open());
        string tex = await reader.ReadToEndAsync(token);
        Assert.Contains("\\" + command + "\n", tex);
        Assert.DoesNotContain("\\Note", tex);
        if (count > 0) Assert.True(tex.IndexOf("\\end{autoexample}", StringComparison.Ordinal) < tex.IndexOf("\\" + command + "\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("## Пояснения к примерам\n\n## Формат входных данных\n\n## Формат выходных данных")]
    [InlineData("## Формат входных данных\n\n## Формат выходных данных\n\n## Пояснения к примерам\n\n## Пояснения к примерам")]
    public void RejectsEarlyOrRepeatedExplanations(string sections)
    {
        var document = StatementDocument.Parse("# Title\n\n" + sections);
        Assert.Contains(document.Diagnostics, d => d.Code == "Section");
    }

    [Fact]
    public void ExplanationsAndNoteAreSeparateSectionsAfterExamples()
    {
        string source = StatementTests.Source.Replace(StatementDocument.NoteHeading, StatementDocument.ExplanationHeading, StringComparison.Ordinal)
            + "\n\n## Примечание\n\nОтдельное примечание.";
        var document = StatementDocument.Parse(source);
        Assert.Empty(document.Diagnostics);
        string html = document.Html(notesOnly: true), tex = document.Latex(notesOnly: true, exampleCount: 1);
        Assert.Contains("Пояснения к примерам", html);
        Assert.Contains("Примечание", html);
        Assert.Contains("Отдельное примечание.", html);
        Assert.True(tex.IndexOf("\\Explanation\n", StringComparison.Ordinal) < tex.IndexOf("\\Note\n", StringComparison.Ordinal));
        Assert.Contains("Отдельное примечание.", tex);
        var reversed = StatementDocument.Parse(StatementTests.Source + "\n\n## Пояснения к примерам\n\nПояснение.");
        Assert.Contains(reversed.Diagnostics, d => d.Code == "Section");
    }

    [Fact]
    public void EllipsisInTextStaysTextAndMathEllipsisStillNormalizes()
    {
        Assert.True(StatementMath.IsSupported(CardsFormula));
        Assert.Equal(CardsFormula, StatementMath.Normalize(CardsFormula));
        Assert.Equal(@"\text{первый…последний} + x_1,\ldots ,x_n", StatementMath.Normalize(@"\text{первый…последний} + x_1,…,x_n"));
        var document = StatementDocument.Parse(StatementImageTests.Source("$" + CardsFormula + "$"));
        Assert.Empty(document.Diagnostics);
        Assert.Contains(WebUtility.HtmlEncode(CardsFormula), document.Html());
        Assert.Contains(CardsFormula, document.Latex());
        Assert.False(StatementMath.IsSupported(@"\text{\input{file}}"));
        Assert.False(StatementMath.IsSupported(@"\text{a_b}"));
    }

    [Theory]
    [InlineData("К", false)]
    [InlineData("1 \\le М \\le 10", false)]
    [InlineData("X_{Х}", false)]
    [InlineData("Ё", false)]
    [InlineData(@"\text{К, М, Х…} + K + M + X", true)]
    [InlineData(@"\begin{cases} M & \text{если } x > 0 \\ 0 & \text{иначе} \end{cases}", true)]
    public void CyrillicRequiresTextInMath(string formula, bool supported)
    {
        Assert.Equal(supported, StatementMath.IsSupported(formula));
        var document = StatementDocument.Parse(StatementImageTests.Source("$" + formula + "$"));
        Assert.Equal(supported, document.IsValid);
        if (!supported) Assert.Contains(document.Diagnostics, d => d.Code == "Math" && d.Line == 10);
    }
}

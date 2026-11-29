using System.IO.Compression;

using Olymp.Statements;

using Xunit;

namespace Olymp.Tests.Statements;

public class StatementCounterTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void OrderedListsOnlySetCountersForNonDefaultStarts(int start)
    {
        string markdown = StatementTests.Source.Replace("Строка $s$.", $"{start}. Пункт\n\nРазделитель.\n\n1. Новый список", StringComparison.Ordinal);
        var document = StatementDocument.Parse(markdown);
        Assert.Empty(document.Diagnostics);
        string tex = document.Latex();
        if (start == 1) Assert.DoesNotContain("\\setcounter{enum", tex);
        else Assert.Contains($"\\setcounter{{enumi}}{{{start - 1}}}", tex);
        Assert.Contains("\\begin{shortnums}\n\\item Новый список\n\\end{shortnums}\n\n", tex);
        Assert.Contains($"<ol start=\"{start}\" ", document.Html(StatementSection.Input));
    }

    [Fact]
    public void NestedListsSetTheirOwnCounterAndPreserveTheOuterList()
    {
        const string list = "3. Внешний\n\n   - Маркер\n\n     5. Вложенный\n\n   1. Новый вложенный\n\n4. Следующий";
        var document = StatementDocument.Parse(StatementTests.Source.Replace("Строка $s$.", list, StringComparison.Ordinal));
        Assert.Empty(document.Diagnostics);
        string tex = document.Latex();
        Assert.Contains("\\setcounter{enumi}{2}", tex);
        Assert.Contains("\\setcounter{enumii}{4}", tex);
        Assert.DoesNotContain("\\setcounter{enumii}{0}", tex);
        Assert.DoesNotContain("\\setcounter{enumiii}", tex);
        Assert.Contains("\\item Следующий", tex);
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3 }, new int[] { })]
    [InlineData(new[] { 4, 2, 3 }, new[] { 2 })]
    [InlineData(new[] { 1, 3, 4, 7 }, new[] { 3, 7 })]
    [InlineData(new[] { 0, 1, 2 }, new[] { 0 })]
    public async Task ProblemCountersOnlyChangeForNonDefaultStartsOrGaps(int[] numbers, int[] adjusted)
    {
        using var stream = new MemoryStream();
        var problems = numbers.Select(number => new PrintableProblem(number, "Problem", 1, 256, null, [])).ToArray();
        await StatementTexArchive.WriteAsync(stream, "Contest", "test", DateTimeOffset.UnixEpoch, problems, "Missing", TestContext.Current.CancellationToken);
        stream.Position = 0;
        using var archive = new ZipArchive(stream);
        foreach (int number in numbers)
        {
            using var reader = new StreamReader(archive.GetEntry($"problem{number:D2}.tex")!.Open());
            string tex = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (adjusted.Contains(number)) Assert.StartsWith($"\\setcounter{{problem}}{{{number - 1}}}\n\\begin{{problem}}", tex);
            else
            {
                Assert.StartsWith("\\begin{problem}", tex);
                Assert.DoesNotContain("\\setcounter{problem}", tex);
            }
        }
    }
}

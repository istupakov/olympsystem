using System.Text;

using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.Tests.WebApp.Contests;

public class TestNormalizationTests
{
    [Theory]
    [InlineData("a\rb\nc\r\nd", "a\r\nb\r\nc\r\nd")]
    [InlineData("", "")]
    [InlineData(" a  b\t \n\n", " a  b\t \r\n\r\n")]
    public void DefaultsOnlyNormalizeLineEndings(string source, string expected) =>
        Assert.Equal(Encoding.ASCII.GetBytes(expected), TestNormalization.Apply(Encoding.ASCII.GetBytes(source), new()));

    [Theory]
    [InlineData("", "\r\n")]
    [InlineData("a", "a\r\n")]
    [InlineData("a\n\n", "a\r\n\r\n")]
    public void FinalNewlineIncludesEmptyFilesWithoutTrimming(string source, string expected) =>
        Assert.Equal(Encoding.ASCII.GetBytes(expected), TestNormalization.Apply(Encoding.ASCII.GetBytes(source), new() { FinalNewline = true }));

    [Fact]
    public void OptionsComposeInOrderAndPreserveNonAsciiBytes()
    {
        byte[] source = [255, 32, 9, 32, 32, 65, 32, 32, 13, 10, 32, 32, 10, 9, 10];
        var options = new TestNormalizationOptions
        {
            LineEndings = "lf",
            FinalNewline = true,
            TrimFinalEmptyLines = true,
            TrimTrailingSpaces = true,
            CollapseSpaces = true,
            RemoveTabs = true
        };
        byte[] expected = [255, 32, 65, 10];
        Assert.Equal(expected, TestNormalization.Apply(source, options));
        Assert.Equal(expected, TestNormalization.Apply(expected, options));
        Assert.Equal(255, source[0]);
        Assert.Equal(15, source.Length);
    }

    [Theory]
    [InlineData("crlf", "\r\n")]
    [InlineData("lf", "\n")]
    public void RemovingTabsPreservesInteriorLineBoundariesAndOnlyTrimsFinalEmptyLines(string endings, string newline)
    {
        var options = new TestNormalizationOptions
        {
            LineEndings = endings,
            FinalNewline = true,
            TrimFinalEmptyLines = true,
            TrimTrailingSpaces = true,
            CollapseSpaces = true,
            RemoveTabs = true
        };
        Assert.Equal($"a{newline}{newline}b{newline}", Text("a\r\t\nb\r\t\n", options));
        Assert.Equal($"a{newline}{newline}b{newline}", Text("a\r\t\t\nb\r\t\t\n", options));
    }

    [Fact]
    public void EachCleanupCanBeSelectedIndependently()
    {
        Assert.Equal(" a b \r\n\r\n", Text("  a  b  \n\n", new() { CollapseSpaces = true }));
        Assert.Equal("  a  b\r\n\r\n", Text("  a  b  \n\n", new() { TrimTrailingSpaces = true }));
        Assert.Equal("  a  b  \r\n", Text("  a  b  \n\n", new() { TrimFinalEmptyLines = true }));
        Assert.Equal("12\r\n", Text("1\t2\n", new() { RemoveTabs = true }));
        Assert.Equal("a\r\n \r\n", Text("a\n \n", new() { TrimFinalEmptyLines = true }));
        Assert.Equal("a\n", Text("a\r\n", new() { LineEndings = "lf" }));
    }

    [Fact]
    public void InspectionIncludesEveryNormalizationAndUnusualBytes()
    {
        var issues = TestNormalization.Inspect([255, 32, 32, 9, 10, 32, 13, 10, 32]);
        Assert.Equal(TestFormatIssue.LineEndings | TestFormatIssue.FinalNewline | TestFormatIssue.FinalEmptyLines
            | TestFormatIssue.TrailingSpaces | TestFormatIssue.MultipleSpaces | TestFormatIssue.Tabs | TestFormatIssue.UnusualBytes, issues);
        Assert.Equal(TestFormatIssue.None, TestNormalization.Inspect("!\"#$%&'()*+,-./012:;<=>?@AZ[\\]^_`az{|}~\r\n"u8.ToArray()));
        Assert.Equal(TestFormatIssue.FinalNewline, TestNormalization.Inspect([]));
    }

    [Theory]
    [InlineData("\"lf\"")]
    [InlineData("{\"lineEndings\":\"unknown\"}")]
    [InlineData("{\"finalNewline\":\"true\"}")]
    [InlineData("{\"finalNewlines\":true}")]
    public async Task BothImportsRejectInvalidNormalization(string options)
    {
        byte[] manifest = Encoding.UTF8.GetBytes("{\"id\":1,\"testNormalization\":" + options + "}");
        using var single = new MemoryStream(Shared.ProblemArchives.Zip(("A/problem.json", manifest)));
        Assert.NotNull(Assert.Single((await ProblemArchive.ReadAsync(single, new(), TestContext.Current.CancellationToken)).Problems).Error);
        using var bulk = new MemoryStream(Shared.ProblemArchives.Zip(("C/contest.json", "{\"id\":1}"u8.ToArray()), ("C/A/problem.json", manifest)));
        Assert.NotNull(Assert.Single(await MaterialArchive.ReadAsync(bulk, new(), TestContext.Current.CancellationToken)).Error);
    }

    private static string Text(string source, TestNormalizationOptions options) =>
        Encoding.ASCII.GetString(TestNormalization.Apply(Encoding.ASCII.GetBytes(source), options));
}

using System.IO.Compression;

using Olymp.Statements;

using Xunit;

namespace Olymp.Tests.Statements;

public class StatementHeaderTests
{
    [Theory]
    [InlineData("acm2017", 2017, "ACM ICPC 2017, West Siberian Subregional Contest")]
    [InlineData("acm2018", 2018, "ICPC 2018, West Siberian Subregional Contest")]
    [InlineData("acm2019", 2019, "ICPC 2019, West Siberian Regional Contest")]
    [InlineData("icpc2026", 2026, "ICPC 2026, West Siberian Regional Contest")]
    [InlineData("acm2013_test", 2013, "ACM ICPC 2013, West Siberian Subregional Contest – Practice Contest")]
    public async Task InternationalHeadersKeepSavedHistoricalNames(string abbr, int year, string name)
    {
        string tex = await HeaderAsync(abbr, name, year);
        Assert.Contains($"\\contest\n{{{name}}}%\n{{Novosibirsk, NSTU}}%\n{{November 21, {year}}}%", tex);
        Assert.DoesNotContain("\\renewcommand{\\contestname}", tex);
    }

    [Theory]
    [InlineData("nsk2026", "Новосибирская областная личная олимпиада по программированию", "Новосибирск, НГТУ", "21 ноября 2026")]
    [InlineData("NSTU2026", "Олимпиада по программированию НГТУ 2026", "Новосибирск, НГТУ", "21 ноября 2026")]
    [InlineData("school_28_10_2026", "Saved name", "Новосибирск", "21 ноября 2026")]
    [InlineData("unknown", "Saved name", "Новосибирск", "21 ноября 2026")]
    public async Task PrefixSelectsHeaderAndDateLanguage(string abbr, string title, string location, string date)
    {
        string tex = await HeaderAsync(abbr, "Saved name", 2026);
        Assert.Contains($"\\contest\n{{{title}}}%\n{{{location}}}%\n{{{date}}}%", tex);
        Assert.DoesNotContain("\\renewcommand{\\contestname}", tex);
    }

    [Fact]
    public async Task HeaderUsesLocalStartYearAndEscapesUnknownContestName()
    {
        string tex = await HeaderAsync("nstu1999", "Saved name", 2026);
        Assert.Contains("Олимпиада по программированию НГТУ 2026", tex);
        tex = await HeaderAsync("unknown", "Name #1 & \\command", 2026);
        Assert.Contains("{Name \\#1 \\& \\textbackslash{}command}%\n{Новосибирск}%\n{21 ноября 2026}%", tex);
    }

    private static async Task<string> HeaderAsync(string abbr, string name, int year)
    {
        using var stream = new MemoryStream();
        var token = TestContext.Current.CancellationToken;
        var start = new DateTimeOffset(year, 11, 21, 1, 0, 0, TimeSpan.FromHours(7));
        await StatementTexArchive.WriteAsync(stream, name, abbr, start, [], "Missing", token);
        stream.Position = 0;
        using var archive = new ZipArchive(stream);
        using var reader = new StreamReader(archive.GetEntry("statements.tex")!.Open());
        return await reader.ReadToEndAsync(token);
    }
}

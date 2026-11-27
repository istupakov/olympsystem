using System.IO.Compression;
using System.Text;

using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Tests.Shared;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Theory]
    [InlineData("acm2018", "ICPC 2018, West Siberian Subregional Contest", "ICPC 2018, West Siberian Subregional Contest", "Novosibirsk, NSTU", "November 21, 2018")]
    [InlineData("acm2013_test", "ACM ICPC 2013, West Siberian Subregional Contest – Practice Contest", "ACM ICPC 2013, West Siberian Subregional Contest – Practice Contest", "Novosibirsk, NSTU", "November 21, 2013")]
    [InlineData("icpc2026", "ICPC 2026, West Siberian Regional Contest", "ICPC 2026, West Siberian Regional Contest", "Novosibirsk, NSTU", "November 21, 2026")]
    [InlineData("nsk2026", "Saved name", "Новосибирская областная личная олимпиада по программированию", "Новосибирск, НГТУ", "21 ноября 2026")]
    [InlineData("nstu2026", "Saved name", "Олимпиада по программированию НГТУ 2026", "Новосибирск, НГТУ", "21 ноября 2026")]
    [InlineData("school2026", "Name #1 & school", "Name \\#1 \\& school", "Новосибирск", "21 ноября 2026")]
    public async Task FullAndStandaloneExportsUseContestHeadersAndCompileToPdf(string abbr, string name, string title, string location, string date)
    {
        var token = TestContext.Current.CancellationToken;
        var contest = await site.AddContestAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.Abbr = abbr + "_" + Guid.NewGuid().ToString("N");
        contest.Name = name;
        int year = abbr switch { "acm2018" => 2018, "acm2013_test" => 2013, _ => 2026 };
        contest.StartTime = new(year, 11, 21, 1, 0, 0, TimeSpan.FromHours(7));
        contest.EndTime = contest.StartTime.AddHours(5);
        var problem = TestEntities.CreateProblem(contest);
        problem.Text = StatementTests.Source;
        db.Problems.Add(problem);
        await db.SaveChangesAsync(token);
        var service = scope.ServiceProvider.GetRequiredService<ContestExportService>();
        string expected = $"\\contest\n{{{title}}}%\n{{{location}}}%\n{{{date}}}%";
        var files = await ReadAsync(service, contest.Id, new(Tex: true));
        Assert.Contains(expected, Encoding.UTF8.GetString(files[contest.Abbr + "/tex/statements.tex"]));
        var printable = await service.ExportStatementsAsync(contest.Id, token: token);
        await using var stream = printable.Stream;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            using var reader = new StreamReader(archive.GetEntry("statements.tex")!.Open());
            Assert.Contains(expected, await reader.ReadToEndAsync(token));
        }
        stream.Position = 0;
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(stream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}

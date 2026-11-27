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
    [Fact]
    public async Task TablesRetainMarkdownRoundTripAndCompileToPdf()
    {
        var token = TestContext.Current.CancellationToken;
        var contest = await site.AddContestAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        problem.Text = StatementImageTests.Source(StatementTableTests.Table);
        db.Problems.Add(problem);
        await db.SaveChangesAsync(token);
        var service = scope.ServiceProvider.GetRequiredService<ContestExportService>();
        var export = await service.ExportAsync(contest.Id, new(Markdown: true, Tex: true), token);
        await using var stream = export.Stream;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            using var tex = new StreamReader(archive.GetEntry($"{contest.Abbr}/tex/problem01.tex")!.Open(), Encoding.UTF8);
            Assert.Contains("\\begin{tabular}{|c|l|r|}", await tex.ReadToEndAsync(token));
        }
        stream.Position = 0;
        var restored = Assert.Single((await ProblemArchive.ReadAsync(stream, new(), token)).Problems);
        Assert.Null(restored.Error);
        Assert.Equal(problem.Text, restored.Statement);
        var printable = await service.ExportStatementsAsync(contest.Id, token: token);
        await using var printableStream = printable.Stream;
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(printableStream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}

using System.IO.Compression;
using System.Text;

using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Statements;
using Olymp.Tests.Shared;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Fact]
    public async Task ImageExportsShareProblemFilesRoundTripAndCompileToPdf()
    {
        var token = TestContext.Current.CancellationToken;
        var contest = await site.AddContestAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest, 1);
        problem.Text = StatementImageTests.Source($"![Первый рисунок]({StatementImageTests.PngUrl})\n\n![Повтор]({StatementImageTests.PngUrl})");
        db.Problems.Add(problem);
        await db.SaveChangesAsync(token);
        var service = scope.ServiceProvider.GetRequiredService<ContestExportService>();
        foreach (var options in new[] { new ContestExportOptions(Markdown: true, Tex: true), new(Tex: true), new(Markdown: true) })
        {
            var export = await service.ExportAsync(contest.Id, options, token);
            await using var stream = export.Stream;
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            {
                var image = Assert.Single(archive.Entries, e => e.FullName.EndsWith(".png", StringComparison.Ordinal));
                Assert.Equal($"{contest.Abbr}/problem01/image01.png", image.FullName);
                await using var bytes = image.Open();
                using var memory = new MemoryStream();
                await bytes.CopyToAsync(memory, token);
                Assert.Equal(Convert.FromBase64String(StatementImageTests.PngBase64), memory.ToArray());
                if (options.Tex)
                {
                    using var tex = new StreamReader(archive.GetEntry($"{contest.Abbr}/tex/problem01.tex")!.Open(), Encoding.UTF8);
                    Assert.Contains("\\statementimage{../problem01/image01.png}", await tex.ReadToEndAsync(token));
                }
                if (options.Markdown)
                {
                    using var md = new StreamReader(archive.GetEntry($"{contest.Abbr}/problem01/statement.md")!.Open(), Encoding.UTF8);
                    string source = await md.ReadToEndAsync(token);
                    Assert.Contains("![Повтор](image01.png)", source);
                    Assert.DoesNotContain("data:", source);
                }
            }
            if (options.Markdown)
            {
                stream.Position = 0;
                var imported = Assert.Single((await ProblemArchive.ReadAsync(stream, new(), token)).Problems);
                Assert.Null(imported.Error);
                Assert.Equal(problem.Text, imported.Statement);
                stream.Position = 0;
                var materials = Assert.Single(await MaterialArchive.ReadAsync(stream, new(), token));
                Assert.Null(materials.Error);
                Assert.Equal(problem.Text, materials.Statements[problem.Id]);
            }
        }
        var printable = await service.ExportStatementsAsync(contest.Id, token: token);
        await using var printableStream = printable.Stream;
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(printableStream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
        var simplified = await service.ExportProblemsAsync(contest.Id, token);
        await using var simplifiedStream = simplified.Stream;
        var restored = Assert.Single((await ProblemArchive.ReadAsync(simplifiedStream, new(), token)).Problems);
        Assert.Null(restored.Error);
        Assert.Equal(problem.Text, restored.Statement);
    }
}

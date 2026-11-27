using System.IO.Compression;
using System.Text;

using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.Statements;
using Olymp.Tests.Shared;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Fact]
    public async Task MarkdownExportsRetainSourceAndPrintableArchiveIncludesOnlyPublicActiveExamples()
    {
        var token = TestContext.Current.CancellationToken;
        var contest = await site.AddContestAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.StartTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.FromHours(7));
        var problem = TestEntities.CreateProblem(contest, 2);
        problem.Text = "# Русское условие\n\nСимвол `0`, ответ `YES`, $n \\le 10^9$.\n\n## Формат входных данных\n\nЧисло.\n\n## Формат выходных данных\n\nОтвет.\n";
        problem.Tests.Add(new Test { Problem = problem, Number = 1, IsActive = true, IsOpen = true, Input = "1\n2\n"u8.ToArray(), Output = "YES\n"u8.ToArray() });
        problem.Tests.Add(new Test { Problem = problem, Number = 2, IsActive = false, IsOpen = true, Input = "inactive"u8.ToArray(), Output = [] });
        problem.Tests.Add(new Test { Problem = problem, Number = 3, IsActive = true, IsOpen = false, Input = "secret"u8.ToArray(), Output = [] });
        var missing = TestEntities.CreateProblem(contest, 7);
        var inactive = TestEntities.CreateProblem(contest, 8);
        inactive.IsActive = false;
        db.Problems.AddRange(problem, missing, inactive);
        await db.SaveChangesAsync(token);
        var service = scope.ServiceProvider.GetRequiredService<ContestExportService>();
        foreach (bool simplified in new[] { false, true })
        {
            var export = simplified ? await service.ExportProblemsAsync(contest.Id, token) : await service.ExportAsync(contest.Id, new(Markdown: true), token);
            await using var stream = export.Stream;
            var imported = await ProblemArchive.ReadAsync(stream, new(), token);
            Assert.Equal(problem.Text, imported.Problems.Single(p => p.Manifest.Id == problem.Id).Statement);
        }
        var printable = await service.ExportStatementsAsync(contest.Id, token: token);
        await using var texStream = printable.Stream;
        using var archive = new ZipArchive(texStream);
        Assert.Equal(3, archive.Entries.Count(e => e.Name.StartsWith("problem", StringComparison.Ordinal) && e.Name.EndsWith(".tex", StringComparison.Ordinal)));
        Assert.Equal(2, archive.Entries.Count(e => e.FullName.StartsWith("samples/", StringComparison.Ordinal)));
        using var input = new StreamReader(archive.GetEntry("samples/problem02-1.in")!.Open(), Encoding.UTF8);
        Assert.Equal("1\n2\n", await input.ReadToEndAsync(token));
        using var warnings = new StreamReader(archive.GetEntry("warnings.txt")!.Open(), Encoding.UTF8);
        Assert.Contains("7.", await warnings.ReadToEndAsync(token));
    }

    [Fact]
    public async Task InactiveProblemFilesKeepImagesAndExamplesButStayOutsideTheBuild()
    {
        var token = TestContext.Current.CancellationToken;
        var contest = await site.AddContestAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problems = Enumerable.Range(1, 3).Select(number => TestEntities.CreateProblem(contest, number)).ToArray();
        foreach (var problem in problems) problem.Text = StatementTests.Source;
        var inactive = problems[1];
        inactive.IsActive = false;
        inactive.Text = StatementImageTests.Source($"![Рисунок]({StatementImageTests.PngUrl})");
        inactive.Tests.Add(new Test { Problem = inactive, Number = 2, IsActive = true, IsOpen = true, Input = "1"u8.ToArray(), Output = "2"u8.ToArray() });
        db.Problems.AddRange(problems);
        await db.SaveChangesAsync(token);
        var service = scope.ServiceProvider.GetRequiredService<ContestExportService>();
        var files = await ReadAsync(service, contest.Id, new(Tex: true));
        string root = contest.Abbr + "/";
        Assert.Contains(root + "tex/problem02.tex", files.Keys);
        Assert.Contains(root + "problem02/image01.png", files.Keys);
        Assert.Equal("1", Encoding.UTF8.GetString(files[root + "problem02/tests/input002.txt"]));
        Assert.Contains("../problem02/tests/input002.txt", Encoding.UTF8.GetString(files[root + "tex/problem02.tex"]));
        string main = Encoding.UTF8.GetString(files[root + "tex/statements.tex"]);
        Assert.Contains("\\input{problem01.tex}", main);
        Assert.DoesNotContain("\\input{problem02.tex}", main);
        Assert.Contains("\\input{problem03.tex}", main);
        Assert.StartsWith("\\setcounter{problem}{2}", Encoding.UTF8.GetString(files[root + "tex/problem03.tex"]));

        var printable = await service.ExportStatementsAsync(contest.Id, token: token);
        await using var stream = printable.Stream;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            Assert.NotNull(archive.GetEntry("problem02/image01.png"));
            Assert.NotNull(archive.GetEntry("samples/problem02-1.in"));
            await using var problem = archive.GetEntry("problem02.tex")!.Open();
            problem.SetLength(0);
            await problem.WriteAsync("\\errmessage{Inactive problem was included}"u8.ToArray(), token);
        }
        stream.Position = 0;
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(stream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }

    [Fact]
    public async Task InactiveOnlyContestsExportTexFilesButCannotGeneratePdf()
    {
        var token = TestContext.Current.CancellationToken;
        var contest = await site.AddContestAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        problem.IsActive = false;
        problem.Text = StatementTests.Source;
        db.Problems.Add(problem);
        await db.SaveChangesAsync(token);
        var service = scope.ServiceProvider.GetRequiredService<ContestExportService>();
        var files = await ReadAsync(service, contest.Id, new(Tex: true));
        Assert.Contains(contest.Abbr + "/tex/problem01.tex", files.Keys);
        Assert.DoesNotContain("\\input{problem", Encoding.UTF8.GetString(files[contest.Abbr + "/tex/statements.tex"]));
        var printable = await service.ExportStatementsAsync(contest.Id, token: token);
        await using var stream = printable.Stream;
        using var archive = new ZipArchive(stream);
        Assert.NotNull(archive.GetEntry("problem01.tex"));
        await Assert.ThrowsAsync<OperationValidationException>(() => service.ExportStatementsAsync(contest.Id, activeOnly: true, token: token));
    }
}

using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.Tests.Shared;
using Olymp.WebApp.Resources;
using Olymp.WebApp.Services;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestImportTests
{
    [Fact]
    public async Task TexExportWithInactiveOpenTestsCanBeImportedWithoutReplacingTests()
    {
        var setup = await SetupAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(setup.Contest);
        var problem = TestEntities.CreateProblem(setup.Contest);
        problem.Checker = null!;
        problem.CheckerId = 4;
        problem.Text = Olymp.Tests.Statements.StatementTests.Source;
        foreach (int number in new[] { 1, 2, 3 })
            problem.Tests.Add(new Test
            {
                Problem = problem,
                Number = number,
                IsOpen = number != 3,
                IsActive = number != 1,
                Input = "a\r\nb\r\n"u8.ToArray(),
                Output = "c\r\n"u8.ToArray()
            });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        string before = JsonSerializer.Serialize(problem.Tests.OrderBy(t => t.Number).Select(t => new { t.Id, t.Input, t.Output, t.IsActive, t.IsOpen }));
        var export = await scope.ServiceProvider.GetRequiredService<ContestExportService>()
            .ExportAsync(setup.Contest.Id, new(Tex: true), Token);
        await using var stream = export.Stream;
        var archived = Assert.Single((await ProblemArchive.ReadAsync(stream, new(), Token)).Problems);
        Assert.Equal(2, Assert.Single(archived.Tests).Number);
        stream.Position = 0;
        var service = scope.ServiceProvider.GetRequiredService<ContestImportService>();
        var preview = await service.PrepareAsync(setup.Actor, setup.Contest.Id, stream, Token);
        var row = Assert.Single(preview.Rows);
        Assert.Empty(row.Errors);
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        await service.SaveAsync(setup.Actor, preview, row, Token);
        db.ChangeTracker.Clear();
        var saved = await db.Tests.Where(t => t.ProblemId == problem.Id).OrderBy(t => t.Number).ToArrayAsync(Token);
        Assert.Equal(before, JsonSerializer.Serialize(saved.Select(t => new { t.Id, t.Input, t.Output, t.IsActive, t.IsOpen })));
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(true, 1)]
    public async Task EmptyProblemsRequireZeroOpenTestsIncludingEditedCounts(bool existing, int count)
    {
        var setup = await SetupAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        int? id = null;
        if (existing)
        {
            db.Attach(setup.Contest);
            var problem = TestEntities.CreateProblem(setup.Contest);
            problem.IsActive = false;
            problem.Checker = null!;
            problem.CheckerId = 4;
            db.Problems.Add(problem);
            await db.SaveChangesAsync(Token);
            id = problem.Id;
        }
        var service = scope.ServiceProvider.GetRequiredService<ContestImportService>();
        var preview = await PrepareAsync(service, setup.Actor, setup.Contest.Id,
            Package(new { id, number = 1, name = "Empty", isActive = false }, tests: false));
        var row = Assert.Single(preview.Rows);
        Assert.Empty(row.Errors);
        Assert.Equal(0, row.OpenTestCount);
        row.OpenTestCount = count;
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        Assert.Contains(SiteResources.ImportOpenCountInvalid, row.Errors);
        await Assert.ThrowsAsync<OperationValidationException>(() => service.SaveAsync(setup.Actor, preview, row, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialTestsPreserveFilesAndIdsWhileOpenCountCanBeEdited(bool includeExamples)
    {
        var setup = await SetupAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(setup.Contest);
        var problem = TestEntities.CreateProblem(setup.Contest);
        problem.IsActive = false;
        problem.SlowTimeLimit = 1;
        problem.Checker = null!;
        problem.CheckerId = 4;
        foreach (int number in new[] { 2, 7, 12 })
            problem.Tests.Add(new Test
            {
                Problem = problem,
                Number = number,
                IsOpen = number == 2,
                IsActive = number != 7,
                Score = number,
                Comment = "Preserve " + number,
                Input = "a\r\nb\r\n"u8.ToArray(),
                Output = "c\r\n"u8.ToArray()
            });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        var before = problem.Tests.OrderBy(t => t.Number).Select(t => new { t.Id, t.Input, t.Output, t.Score, t.Comment, t.IsActive }).ToArray();
        var service = scope.ServiceProvider.GetRequiredService<ContestImportService>();
        var archive = ProblemArchives.Zip([("A/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, testsComplete = false, openTestCount = 2 })),
            .. includeExamples ? new (string, byte[])[] { ("A/tests/input002.txt", "a\nb\n"u8.ToArray()), ("A/tests/output002.txt", "c\n"u8.ToArray()) } : []]);
        var preview = await PrepareAsync(service, setup.Actor, setup.Contest.Id, archive);
        var row = Assert.Single(preview.Rows);
        Assert.Empty(row.Errors);
        Assert.False(row.SuppliesTests);
        Assert.Equal(2, row.Tests.Count(t => t.IsOpen));
        row.OpenTestCount = 3;
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        await service.SaveAsync(setup.Actor, preview, row, Token);
        db.ChangeTracker.Clear();
        var saved = await db.Tests.AsNoTracking().Where(t => t.ProblemId == problem.Id).OrderBy(t => t.Number).ToArrayAsync(Token);
        Assert.All(saved, t => Assert.True(t.IsOpen));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(saved.Select(t => new { t.Id, t.Input, t.Output, t.Score, t.Comment, t.IsActive })));
        Assert.False(row.HasChanges);
        row.OpenTestCount = 0;
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        Assert.Empty(row.Errors);
        await service.SaveAsync(setup.Actor, preview, row, Token);
        db.ChangeTracker.Clear();
        Assert.All(await db.Tests.Where(t => t.ProblemId == problem.Id).ToArrayAsync(Token), t => Assert.False(t.IsOpen));
        row.OpenTestCount = -1;
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        Assert.Contains(SiteResources.ImportOpenCountInvalid, row.Errors);
        await Assert.ThrowsAsync<OperationValidationException>(() => service.SaveAsync(setup.Actor, preview, row, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZeroOpenCountIsAllowedOnlyForInactiveProblemsWithReplacementTests(bool active)
    {
        var setup = await SetupAsync();
        using var scope = site.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ContestImportService>();
        var preview = await PrepareAsync(service, setup.Actor, setup.Contest.Id,
            Package(new { number = 1, name = "Zero open tests", isActive = active, openTestCount = 0 }));
        var row = Assert.Single(preview.Rows);
        if (active)
        {
            Assert.Contains(SiteResources.ImportOpenCountInvalid, row.Errors);
            return;
        }
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        Assert.Empty(row.Errors);
        int id = await service.SaveAsync(setup.Actor, preview, row, Token);
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        Assert.All(await db.Tests.Where(t => t.ProblemId == id).ToArrayAsync(Token), t => Assert.False(t.IsOpen));
    }

    [Theory]
    [InlineData("number")]
    [InlineData("input")]
    [InlineData("output")]
    [InlineData("new")]
    [InlineData("count")]
    public async Task PartialArchiveRejectsMismatchesNewProblemsAndInvalidOpenCounts(string failure)
    {
        var setup = await SetupAsync();
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(setup.Contest);
        var problem = TestEntities.CreateProblem(setup.Contest);
        problem.IsActive = false;
        problem.SlowTimeLimit = 1;
        problem.Checker = null!;
        problem.CheckerId = 4;
        problem.Tests.Add(new Test { Problem = problem, Number = 1, IsOpen = true, IsActive = true, Input = [1], Output = [2] });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        var service = scope.ServiceProvider.GetRequiredService<ContestImportService>();
        string number = failure == "number" ? "002" : "001";
        var archive = ProblemArchives.Zip(
            ("A/problem.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = failure == "new" ? (int?)null : problem.Id,
                number = 1,
                name = "Partial",
                testsComplete = false,
                isActive = false,
                openTestCount = failure == "count" ? 2 : 1
            })),
            ($"A/tests/input{number}.txt", failure == "input" ? [9] : [1]),
            ($"A/tests/output{number}.txt", failure == "output" ? [9] : [2]));
        var preview = await PrepareAsync(service, setup.Actor, setup.Contest.Id, archive);
        Assert.NotEmpty(preview.Rows[0].Errors);
        await Assert.ThrowsAsync<OperationValidationException>(() => service.SaveAsync(setup.Actor, preview, preview.Rows[0], Token));
        Assert.Equal(1, await db.Tests.CountAsync(t => t.ProblemId == problem.Id, Token));
    }
}

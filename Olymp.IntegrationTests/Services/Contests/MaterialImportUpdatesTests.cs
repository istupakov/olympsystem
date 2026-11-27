using System.Security.Claims;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.Tests.Shared;
using Olymp.WebApp;
using Olymp.WebApp.Resources;
using Olymp.WebApp.Services;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

[Collection("Contest management")]
public class MaterialImportUpdatesTests(ContestServiceFixture site) : IClassFixture<ContestServiceFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<ClaimsPrincipal> AdminAsync()
    {
        var admin = await site.AddUserAsync(RoleNames.Admin);
        return new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, admin.Id.ToString()), new(ClaimTypes.Role, RoleNames.Admin)], "Test"));
    }

    [Fact]
    public async Task CheckerChangesAreOptionalNamedAndIdempotent()
    {
        var actor = await AdminAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        async Task<MaterialImportRow> Preview(object manifest)
        {
            using var stream = new MemoryStream(ProblemArchives.Zip(
                (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
                (contest.Abbr + "/problem01/problem.json", JsonSerializer.SerializeToUtf8Bytes(manifest))));
            return Assert.Single(await service.PreviewAsync(actor, stream, Token));
        }
        var omitted = await Preview(new { id = problem.Id });
        Assert.Null(omitted.Error);
        Assert.Empty(omitted.Changes);
        var row = await Preview(new { id = problem.Id, checkerId = 4 });
        Assert.Null(row.Error);
        var change = Assert.Single(row.Changes);
        Assert.Contains(problem.Checker.Description, change.Before!);
        Assert.Contains(await db.Checkers.Where(c => c.Id == 4).Select(c => c.Description).SingleAsync(Token), change.After!);
        await service.SaveAsync(actor, row, Token);
        Assert.Equal(4, await db.Problems.Where(p => p.Id == problem.Id).Select(p => p.CheckerId).SingleAsync(Token));
        Assert.Empty((await Preview(new { id = problem.Id, checkerId = 4 })).Changes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownOrUnsupportedCheckerRejectsContest(bool exists)
    {
        var actor = await AdminAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        int checkerId = exists ? problem.CheckerId : int.MaxValue;
        using var stream = new MemoryStream(ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/problem01/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, checkerId, timeLimit = 4 }))));
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        var row = Assert.Single(await service.PreviewAsync(actor, stream, Token));
        Assert.Contains(SiteResources.ImportUnsupportedChecker, row.Error!);
        Assert.False(row.CanSave);
    }

    [Fact]
    public async Task UpdatesResultingOpenTestsAndLimitsWithoutChangingOtherData()
    {
        var actor = await AdminAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.ProblemPdf = new Blob { Data = "%PDF-saved"u8.ToArray() };
        contest.TestZip = new Blob { Data = [10, 20] };
        var problem = TestEntities.CreateProblem(contest);
        problem.TimeLimit = 1;
        problem.SlowTimeLimit = 2;
        problem.MemoryLimit = 64;
        problem.Tests.Add(new Test { Problem = problem, Number = 2, IsOpen = true, IsActive = true, Input = [1, 13, 10], Output = [2], Score = 10, Comment = "First" });
        problem.Tests.Add(new Test { Problem = problem, Number = 3, IsOpen = false, IsActive = false, Input = [3], Output = [4], Score = 20, Comment = "Second" });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        int[] ids = [.. problem.Tests.OrderBy(t => t.Number).Select(t => t.Id)];
        int[] openTests = [3];
        var bytes = ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/problem01/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, timeLimit = 3, slowTimeLimit = 5, memoryLimit = 128, openTests })),
            (contest.Abbr + "/problem01/tests/input002.txt", [99]), (contest.Abbr + "/problem01/tests/output002.txt", [98]),
            (contest.Abbr + "/problem01/tests/input003.txt", [255, 10, 0]), (contest.Abbr + "/problem01/tests/output003.txt", [0, 255]));
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        using var stream = new MemoryStream(bytes);
        var row = Assert.Single(await service.PreviewAsync(actor, stream, Token));
        Assert.Null(row.Error);
        Assert.Equal(5, row.Changes.Count);
        Assert.Contains("3", Assert.Single(row.Changes, c => c.IsTestData).Name);
        await service.SaveAsync(actor, row, Token);
        db.ChangeTracker.Clear();
        var saved = await db.Problems.Include(p => p.Tests).SingleAsync(p => p.Id == problem.Id, Token);
        Assert.Equal((3, 5, 128), (saved.TimeLimit, saved.SlowTimeLimit, saved.MemoryLimit));
        var tests = saved.Tests.OrderBy(t => t.Number).ToArray();
        Assert.Equal(ids, tests.Select(t => t.Id));
        Assert.Equal([1, 13, 10], tests[0].Input);
        Assert.Equal([2], tests[0].Output);
        Assert.False(tests[0].IsOpen);
        Assert.True(tests[0].IsActive);
        Assert.Equal(10, tests[0].Score);
        Assert.Equal("First", tests[0].Comment);
        Assert.Equal([255, 10, 0], tests[1].Input);
        Assert.Equal([0, 255], tests[1].Output);
        Assert.True(tests[1].IsOpen);
        Assert.False(tests[1].IsActive);
        Assert.Equal(20, tests[1].Score);
        Assert.Equal("Second", tests[1].Comment);
        var attachments = await db.Contests.Include(c => c.ProblemPdf).Include(c => c.TestZip).SingleAsync(c => c.Id == contest.Id, Token);
        Assert.Equal("%PDF-saved"u8.ToArray(), attachments.ProblemPdf!.Data);
        Assert.Equal([10, 20], attachments.TestZip!.Data);
        using var repeated = new MemoryStream(bytes);
        var unchanged = Assert.Single(await service.PreviewAsync(actor, repeated, Token));
        Assert.Null(unchanged.Error);
        Assert.Empty(unchanged.Changes);
    }

    [Theory]
    [InlineData("input")]
    [InlineData("output")]
    [InlineData("slowLimit")]
    [InlineData("open")]
    [InlineData("checker")]
    public async Task ConcurrentChangesRejectTheWholeImport(string field)
    {
        var actor = await AdminAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        problem.TimeLimit = 1;
        problem.Tests.Add(new Test { Problem = problem, Number = 1, IsOpen = true, IsActive = true, Input = [1], Output = [2] });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        using var stream = new MemoryStream(ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/problem01/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, timeLimit = 4 })),
            (contest.Abbr + "/problem01/tests/input001.txt", [3]), (contest.Abbr + "/problem01/tests/output001.txt", [4])));
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        var row = Assert.Single(await service.PreviewAsync(actor, stream, Token));
        Assert.Null(row.Error);
        var tests = db.Tests.Where(t => t.ProblemId == problem.Id);
        switch (field)
        {
            case "checker": await db.Problems.Where(p => p.Id == problem.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.CheckerId, 4), Token); break;
            case "input": await tests.ExecuteUpdateAsync(s => s.SetProperty(t => t.Input, "\t"u8.ToArray()), Token); break;
            case "output": await tests.ExecuteUpdateAsync(s => s.SetProperty(t => t.Output, "\t"u8.ToArray()), Token); break;
            case "open": await tests.ExecuteUpdateAsync(s => s.SetProperty(t => t.IsOpen, false), Token); break;
            default: await db.Problems.Where(p => p.Id == problem.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.SlowTimeLimit, p => p.SlowTimeLimit + 1), Token); break;
        }
        var error = await Assert.ThrowsAsync<OperationValidationException>(() => service.SaveAsync(actor, row, Token));
        Assert.Equal(SiteResources.ImportStale, error.Message);
        Assert.Equal(1, await db.Problems.Where(p => p.Id == problem.Id).Select(p => p.TimeLimit).SingleAsync(Token));
    }

    [Fact]
    public async Task UnknownTestsCannotBeCreatedByMaterialImport()
    {
        var actor = await AdminAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        using var stream = new MemoryStream(ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/problem01/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, timeLimit = 4 })),
            (contest.Abbr + "/problem01/tests/input001.txt", [3]), (contest.Abbr + "/problem01/tests/output001.txt", [4])));
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        var row = Assert.Single(await service.PreviewAsync(actor, stream, Token));
        Assert.Contains(SiteResources.MaterialTestMissing, row.Error!);
        await Assert.ThrowsAsync<OperationValidationException>(() => service.SaveAsync(actor, row, Token));
        Assert.False(await db.Tests.AnyAsync(t => t.ProblemId == problem.Id, Token));
    }
}

using System.Security.Claims;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.Tests.Shared;
using Olymp.WebApp;
using Olymp.WebApp.Services;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

[Collection("Contest management")]
public class TestNormalizationTests(ContestServiceFixture site) : IClassFixture<ContestServiceFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BulkNormalizesClosedInactiveTestsPreservesMetadataAndRejectsStalePreview()
    {
        var admin = await site.AddUserAsync(RoleNames.Admin);
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, admin.Id.ToString()), new(ClaimTypes.Role, RoleNames.Admin)], "Test"));
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.IsHidden = true;
        contest.TestZip = new Blob { Data = [1, 2, 3] };
        var problem = TestEntities.CreateProblem(contest);
        problem.IsActive = false;
        problem.Tests.Add(new Test { Problem = problem, Number = 1, IsOpen = true, IsActive = true, Input = " a  \n\n"u8.ToArray(), Output = [], Score = 10, Comment = "Keep" });
        problem.Tests.Add(new Test { Problem = problem, Number = 2, IsOpen = false, IsActive = false, Input = [255, 9, 32, 32, 13], Output = "x\n\n"u8.ToArray(), Score = 20 });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        int[] ids = [.. problem.Tests.OrderBy(t => t.Number).Select(t => t.Id)];
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        var archive = ProblemArchives.Zip(
            ("C/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            ("C/A/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, testNormalization = new { finalNewline = true, trimFinalEmptyLines = true, trimTrailingSpaces = true, collapseSpaces = true, removeTabs = true } })));
        using var first = new MemoryStream(archive);
        var preview = Assert.Single(await service.PreviewAsync(actor, first, Token));
        Assert.Null(preview.Error);
        Assert.Single(preview.Changes, c => c.IsTestData);
        Assert.Equal(" a  \n\n"u8.ToArray(), await db.Tests.Where(t => t.Id == ids[0]).Select(t => t.Input).SingleAsync(Token));
        await db.Tests.Where(t => t.Id == ids[1]).ExecuteUpdateAsync(s => s.SetProperty(t => t.Output, "changed"u8.ToArray()), Token);
        await Assert.ThrowsAsync<OperationValidationException>(() => service.SaveAsync(actor, preview, Token));
        using var second = new MemoryStream(archive);
        preview = Assert.Single(await service.PreviewAsync(actor, second, Token));
        await service.SaveAsync(actor, preview, Token);
        var saved = await db.Tests.AsNoTracking().Where(t => t.ProblemId == problem.Id).OrderBy(t => t.Number).ToArrayAsync(Token);
        Assert.Equal(ids, saved.Select(t => t.Id));
        Assert.Equal(" a\r\n"u8.ToArray(), saved[0].Input);
        Assert.Equal("\r\n"u8.ToArray(), saved[0].Output);
        Assert.Equal(new byte[] { 255, 13, 10 }, saved[1].Input);
        Assert.Equal("changed\r\n"u8.ToArray(), saved[1].Output);
        Assert.Equal([true, false], saved.Select(t => t.IsOpen));
        Assert.Equal([true, false], saved.Select(t => t.IsActive));
        Assert.Equal([10, 20], saved.Select(t => t.Score));
        Assert.Equal("Keep", saved[0].Comment);
        Assert.Equal(new byte[] { 1, 2, 3 }, await db.Contests.Where(c => c.Id == contest.Id).Select(c => c.TestZip!.Data).SingleAsync(Token));
        using var third = new MemoryStream(archive);
        Assert.Empty(Assert.Single(await service.PreviewAsync(actor, third, Token)).Changes);
    }

    [Fact]
    public async Task FormatCheckGroupsFindingsIncludesHiddenAndInactiveAndNeverWrites()
    {
        var admin = await site.AddUserAsync(RoleNames.Admin);
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, admin.Id.ToString()), new(ClaimTypes.Role, RoleNames.Admin)], "Test"));
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.IsHidden = true;
        var problem = TestEntities.CreateProblem(contest);
        problem.IsActive = false;
        for (int i = 1; i <= 100; i++)
            problem.Tests.Add(new Test { Problem = problem, Number = i, IsActive = false, Input = [255, 9, 32, 32, 10, 10], Output = "ok\r\n"u8.ToArray() });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        var service = scope.ServiceProvider.GetRequiredService<TestFormatService>();
        Assert.Contains(await service.ContestsAsync(actor, Token), c => c.Id == contest.Id);
        var report = await service.CheckAsync(actor, contest.Id, Token);
        Assert.Equal(200, report.Files);
        Assert.Equal(100, report.ChangedFiles);
        Assert.Equal(6, report.Groups.Count);
        Assert.All(report.Groups, g => Assert.Equal(Enumerable.Range(1, 100), g.Numbers));
        var unusual = Assert.Single(report.Groups, g => g.Issue == TestFormatIssue.UnusualBytes);
        Assert.Equal(100, unusual.Bytes[255]);
        Assert.Equal(100, unusual.Bytes[9]);
        Assert.All(await db.Tests.Where(t => t.ProblemId == problem.Id).ToArrayAsync(Token), t => Assert.Equal(new byte[] { 255, 9, 32, 32, 10, 10 }, t.Input));
        var jury = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role, RoleNames.Jury)], "Test"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ContestsAsync(jury, Token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CheckAsync(jury, contest.Id, Token));
    }
}

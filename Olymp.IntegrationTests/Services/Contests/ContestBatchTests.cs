using System.Security.Claims;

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
public class ContestBatchTests(ContestServiceFixture site) : IClassFixture<ContestServiceFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private async Task<ClaimsPrincipal> ActorAsync(string role)
    {
        var user = await site.AddUserAsync(role);
        return new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, user.Id.ToString()), new(ClaimTypes.Role, role)], "Test"));
    }

    [Fact]
    public async Task BatchOperationsRequireAdministrator()
    {
        var actor = await ActorAsync(RoleNames.Admin);
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ContestBatchService>();
        Assert.DoesNotContain(await service.PreviewAsync(actor, ContestBatchOperation.RebuildPdf, Token), c => c.Id == contest.Id);
        Assert.DoesNotContain(await service.PreviewAsync(actor, ContestBatchOperation.RemoveTestZip, Token), c => c.Id == contest.Id);
        var jury = await ActorAsync(RoleNames.Jury);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PreviewAsync(jury, ContestBatchOperation.RebuildPdf, Token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RunAsync(jury, ContestBatchOperation.RemoveTestZip, contest.Id, Token));
    }

    [Theory]
    [InlineData(false, true, null, false)]
    [InlineData(false, true, "", false)]
    [InlineData(false, true, "   ", false)]
    [InlineData(false, false, "Statement", false)]
    [InlineData(true, true, "Statement", false)]
    [InlineData(false, true, "Statement", true)]
    public async Task PdfPreviewOnlyIncludesVisibleContestsWithNonEmptyActiveStatements(bool hidden, bool active, string? text, bool included)
    {
        var actor = await ActorAsync(RoleNames.Admin);
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.IsHidden = hidden;
        contest.EndTime = DateTimeOffset.UtcNow.AddYears(-5);
        var problem = TestEntities.CreateProblem(contest);
        problem.IsActive = active;
        problem.Text = text;
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        var items = await scope.ServiceProvider.GetRequiredService<ContestBatchService>()
            .PreviewAsync(actor, ContestBatchOperation.RebuildPdf, Token);
        Assert.Equal(included, items.Any(c => c.Id == contest.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingZipIncludesHiddenContestsAndPreservesTestsRegardlessOfEndTime(bool ended)
    {
        var actor = await ActorAsync(RoleNames.Admin);
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        if (ended) contest.EndTime = DateTimeOffset.UtcNow.AddYears(-5);
        contest.TestZip = new Blob { Data = [1, 2, 3] };
        var problem = TestEntities.CreateProblem(contest);
        problem.Tests.Add(new Test { Problem = problem, Number = 2, IsActive = true, Input = [0, 255], Output = [10] });
        problem.Tests.Add(new Test { Problem = problem, Number = 3, IsActive = false, Input = [1], Output = [2] });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        int[] ids = [.. problem.Tests.Select(t => t.Id).Order()];
        var service = scope.ServiceProvider.GetRequiredService<ContestBatchService>();
        Assert.Contains(await service.PreviewAsync(actor, ContestBatchOperation.RemoveTestZip, Token), c => c.Id == contest.Id);
        Assert.False((await service.RunAsync(actor, ContestBatchOperation.RemoveTestZip, contest.Id, Token)).Skipped);
        Assert.Null(await db.Contests.Where(c => c.Id == contest.Id).Select(c => c.TestZipId).SingleAsync(Token));
        Assert.Equal(ids, await db.Tests.Where(t => t.ProblemId == problem.Id).OrderBy(t => t.Id).Select(t => t.Id).ToArrayAsync(Token));
        Assert.True((await service.RunAsync(actor, ContestBatchOperation.RemoveTestZip, contest.Id, Token)).Skipped);
    }

    [Fact]
    public async Task InvalidOrEmptyStatementsPreservePdfAndValidStatementsReplaceIt()
    {
        var actor = await ActorAsync(RoleNames.Admin);
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        contest.IsHidden = false;
        contest.ProblemPdf = new Blob { Data = [1, 2, 3] };
        await db.SaveChangesAsync(Token);
        var service = scope.ServiceProvider.GetRequiredService<ContestBatchService>();
        Assert.True((await service.RunAsync(actor, ContestBatchOperation.RebuildPdf, contest.Id, Token)).Skipped);
        var problem = TestEntities.CreateProblem(contest);
        problem.Text = "invalid";
        db.Problems.Add(problem);
        await db.SaveChangesAsync(Token);
        await Assert.ThrowsAsync<OperationValidationException>(() => service.RunAsync(actor, ContestBatchOperation.RebuildPdf, contest.Id, Token));
        Assert.Equal([1, 2, 3], await db.Contests.Where(c => c.Id == contest.Id).Select(c => c.ProblemPdf!.Data).SingleAsync(Token));
        await db.Problems.Where(p => p.Id == problem.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Text, Olymp.Tests.Statements.StatementTests.Source), Token);
        Assert.Contains(await service.PreviewAsync(actor, ContestBatchOperation.RebuildPdf, Token), c => c.Id == contest.Id);
        await db.Contests.Where(c => c.Id == contest.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsHidden, true), Token);
        Assert.True((await service.RunAsync(actor, ContestBatchOperation.RebuildPdf, contest.Id, Token)).Skipped);
        Assert.Equal([1, 2, 3], await db.Contests.Where(c => c.Id == contest.Id).Select(c => c.ProblemPdf!.Data).SingleAsync(Token));
        await db.Contests.Where(c => c.Id == contest.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsHidden, false), Token);
        Assert.False((await service.RunAsync(actor, ContestBatchOperation.RebuildPdf, contest.Id, Token)).Skipped);
        var bytes = await db.Contests.Where(c => c.Id == contest.Id).Select(c => c.ProblemPdf!.Data).SingleAsync(Token);
        Assert.True(bytes.AsSpan().StartsWith("%PDF-"u8));
    }
}

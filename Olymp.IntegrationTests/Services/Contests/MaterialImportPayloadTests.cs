using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
public class MaterialImportPayloadTests(ContestServiceFixture site) : IClassFixture<ContestServiceFixture>
{
    [Fact]
    public async Task FlagOnlyImportNeverReadsOrWritesTestPayloads()
    {
        var token = TestContext.Current.CancellationToken;
        var admin = await site.AddUserAsync(RoleNames.Admin);
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, admin.Id.ToString()), new(ClaimTypes.Role, RoleNames.Admin)], "Test"));
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        var problem = TestEntities.CreateProblem(contest);
        problem.Tests.Add(new Test { Problem = problem, Number = 1, IsOpen = true, IsActive = true, Input = [1, 2, 3], Output = [4, 5], Score = 42, Comment = "Preserve" });
        problem.Tests.Add(new Test { Problem = problem, Number = 3, IsOpen = false, IsActive = true, Input = [6, 7], Output = [8], Score = 43, Comment = "Also preserve" });
        db.Problems.Add(problem);
        await db.SaveChangesAsync(token);
        var before = JsonSerializer.Serialize(problem.Tests.OrderBy(t => t.Number).Select(t => new { t.Id, t.Input, t.Output, t.Score, t.Comment, t.IsActive }));
        var options = new DbContextOptionsBuilder<OlympContext>().UseSqlServer(db.Database.GetConnectionString())
            .AddInterceptors(new RejectTestPayloads()).Options;
        var service = new MaterialImportService(new PooledDbContextFactory<OlympContext>(options),
            scope.ServiceProvider.GetRequiredService<IAuthorizationService>(),
            scope.ServiceProvider.GetRequiredService<IOptions<ContestImportOptions>>(),
            scope.ServiceProvider.GetServices<Olymp.Checker.ISimpleChecker>());
        int[] openTests = [3];
        var archive = ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/problem01/problem.json", JsonSerializer.SerializeToUtf8Bytes(new { id = problem.Id, openTests })));
        using var stream = new MemoryStream(archive);
        var row = Assert.Single(await service.PreviewAsync(actor, stream, token));
        Assert.Null(row.Error);
        await service.SaveAsync(actor, row, token);
        var saved = await db.Tests.AsNoTracking().Where(t => t.ProblemId == problem.Id).OrderBy(t => t.Number).ToArrayAsync(token);
        Assert.Equal([false, true], saved.Select(t => t.IsOpen));
        Assert.Equal(before, JsonSerializer.Serialize(saved.Select(t => new { t.Id, t.Input, t.Output, t.Score, t.Comment, t.IsActive })));
    }

    private sealed class RejectTestPayloads : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Assert.DoesNotContain("[Input]", command.CommandText, StringComparison.Ordinal);
            Assert.DoesNotContain("[Output]", command.CommandText, StringComparison.Ordinal);
            return ValueTask.FromResult(result);
        }
    }
}

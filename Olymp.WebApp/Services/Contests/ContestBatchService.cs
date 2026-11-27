using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Contests;

public enum ContestBatchOperation { RebuildPdf, RemoveTestZip }
public sealed record ContestBatchItem(int Id, string Name);
public sealed record ContestBatchResult(bool Skipped, string Message);

public sealed class ContestBatchService(IDbContextFactory<OlympContext> factory, IServiceScopeFactory scopes,
    IAuthorizationService authorization, StatementPdfService pdf, IOptions<ContestImportOptions> options)
{
    public async Task<IReadOnlyList<ContestBatchItem>> PreviewAsync(ClaimsPrincipal actor, ContestBatchOperation operation,
        CancellationToken token = default)
    {
        await AuthorizeAsync(actor);
        await using var db = await factory.CreateDbContextAsync(token);
        var contests = operation switch
        {
            ContestBatchOperation.RebuildPdf => db.Contests.Where(c => !c.IsHidden
                && c.Problems.Any(p => p.IsActive && !string.IsNullOrWhiteSpace(p.Text))),
            ContestBatchOperation.RemoveTestZip => db.Contests.Where(c => c.TestZipId != null),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        return await contests.AsNoTracking()
            .OrderBy(c => c.Id).Select(c => new ContestBatchItem(c.Id, c.Name)).ToArrayAsync(token);
    }

    public async Task<ContestBatchResult> RunAsync(ClaimsPrincipal actor, ContestBatchOperation operation, int contestId,
        CancellationToken token = default)
    {
        await AuthorizeAsync(actor);
        if (operation == ContestBatchOperation.RebuildPdf) return await RebuildPdfAsync(actor, contestId, token);
        if (operation != ContestBatchOperation.RemoveTestZip) throw new ArgumentOutOfRangeException(nameof(operation));
        await using var db = await factory.CreateDbContextAsync(token);
        var contest = await db.Contests.AsNoTracking().SingleOrDefaultAsync(c => c.Id == contestId, token)
            ?? throw new EntityNotFoundException();
        if (contest.TestZipId is null) return new(true, SiteResources.ContestBatchNoZip);
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ContestProblemService>().RemoveTestZipAsync(actor, contestId, token);
        return new(false, SiteResources.StaffSaved);
    }

    private async Task<ContestBatchResult> RebuildPdfAsync(ClaimsPrincipal actor, int contestId, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var contest = await db.Contests.AsTracking().Include(c => c.ProblemPdf)
            .Include(c => c.Problems.Where(p => p.IsActive)).ThenInclude(p => p.Tests.Where(t => t.IsActive && t.IsOpen))
            .AsSplitQuery().SingleOrDefaultAsync(c => c.Id == contestId, token) ?? throw new EntityNotFoundException();
        if (contest.IsHidden) return new(true, SiteResources.HiddenContest);
        if (!contest.Problems.Any(p => !string.IsNullOrWhiteSpace(p.Text))) return new(true, SiteResources.NoProblemsFound);
        using var tex = new MemoryStream();
        await StatementPrintService.WriteAsync(tex, contest, contest.Problems, true, token);
        tex.Position = 0;
        byte[] bytes = await pdf.CompileAsync(tex, token);
        if (bytes.LongLength > options.Value.MaxPdfBytes)
            throw new OperationValidationException(string.Format(SiteResources.ImportFileLimit, "statements.pdf"));
        await AuthorizeAsync(actor);
        contest.ProblemPdf ??= new Blob { Data = [] };
        contest.ProblemPdf.Data = bytes;
        await db.SaveChangesAsync(token);
        return new(false, SiteResources.StaffSaved);
    }

    private async Task AuthorizeAsync(ClaimsPrincipal actor)
    {
        if (!(await authorization.AuthorizeAsync(actor, PolicyNames.Admin)).Succeeded) throw new UnauthorizedAccessException();
    }
}

using Microsoft.EntityFrameworkCore;

using Olymp.Checker;
using Olymp.Domain;
using Olymp.WebApp.Components.Submissions;
using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Checker;

public sealed record TrialRunOptions(int ProblemId, int CompilerId, string Source,
    Guid? RunnerId = null, int? TestId = null, double? Seconds = null, int? Memory = null);

public sealed record TrialRunResult(CheckerResult Result, IReadOnlyList<int> Tests,
    double TimeLimitSeconds, int MemoryLimitMiB);

/// <summary>An active compiler with an available matching Runner.</summary>
public sealed record TrialCompiler(int Id, string Name, string SourceExtension);

public sealed class TrialRunUnavailableException() : Exception("No matching runner is available.");

public sealed class TrialRunService(IDbContextFactory<OlympContext> factory, ICheckerManager manager)
{
    public async Task<IReadOnlyList<TrialCompiler>> GetCompilersAsync(CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var compilers = await db.Compilators.AsNoTracking().Where(c => c.IsActive).OrderByDescending(c => c.Id).ToArrayAsync(token);
        return [.. compilers.Where(c => manager.Checkers.Values.Any(r => r.CanCheck(c)))
            .Select(c => new TrialCompiler(c.Id, c.Description ?? c.Name, c.SourceExtension))];
    }

    public async Task<TrialRunResult> RunAsync(TrialRunOptions options, CancellationToken token)
    {
        var (problem, runner, info, tests) = await PrepareAsync(options, validator: false, token);
        double seconds = options.Seconds ?? (info.Configuration.UseSlowTimeLimit ? problem.SlowTimeLimit : problem.TimeLimit);
        int memory = options.Memory ?? problem.MemoryLimit;
        var result = await runner.Check(new(Guid.NewGuid().ToString("N"), options.Source, info, problem.CheckerId,
            tests, TimeSpan.FromSeconds(seconds), memory, true), token);
        return new(result, [.. tests.Select(t => t.Number)], seconds, memory);
    }

    public async Task<ValidatorResult> ValidateAsync(TrialRunOptions options, CancellationToken token)
    {
        var (_, runner, info, tests) = await PrepareAsync(options, validator: true, token);
        return await runner.Validate(options.Source, info, [.. tests.Select(t => new ValidatorTest(t.Number, t.Input))], token);
    }

    private async Task<(Olymp.Domain.Models.Problem Problem, ICheckerService Runner, CompilatorInfo Info, CheckTest[] Tests)>
        PrepareAsync(TrialRunOptions options, bool validator, CancellationToken token)
    {
        if (new SourceCodeAttribute().GetValidationResult(options.Source, new(options)) is { } error)
            throw new OperationValidationException(error.ErrorMessage!);

        await using var db = await factory.CreateDbContextAsync(token);
        var problem = await db.Problems.AsNoTracking().SingleOrDefaultAsync(p => p.Id == options.ProblemId, token)
            ?? throw new EntityNotFoundException();
        var compiler = await db.Compilators.AsNoTracking().SingleOrDefaultAsync(c => c.Id == options.CompilerId && c.IsActive, token)
            ?? throw new OperationValidationException(SiteResources.StaffCompilerUnavailable);
        if (validator && compiler.Language != "C++")
            throw new OperationValidationException(SiteResources.StaffValidatorRequiresCpp);
        var runner = manager.Checkers.Values.Where(r => !options.RunnerId.HasValue || r.Id == options.RunnerId)
            .OrderBy(r => r.Name).ThenBy(r => r.Id).FirstOrDefault(r => r.CanCheck(compiler))
            ?? throw new TrialRunUnavailableException();
        var info = runner.Compilators!.Single(i => i.Error is null && CompilerMatching.Matches(compiler, i));
        var tests = await db.Tests.AsNoTracking().Where(t => t.ProblemId == problem.Id
            && (options.TestId.HasValue ? t.Id == options.TestId : t.IsActive)).OrderBy(t => t.Number)
            .Select(t => new CheckTest(t.Number, t.Input, t.Output, t.Score)).ToArrayAsync(token);
        if (tests.Length == 0) throw new OperationValidationException(SiteResources.StaffNoTests);
        return (problem, runner, info, tests);
    }
}

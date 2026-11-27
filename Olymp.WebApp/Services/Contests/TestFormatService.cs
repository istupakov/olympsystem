using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

using Olymp.Domain;

namespace Olymp.WebApp.Services.Contests;

public sealed record TestFormatGroup(int ProblemId, string Problem, bool Output, TestFormatIssue Issue,
    IReadOnlyList<int> Numbers, IReadOnlyDictionary<byte, long> Bytes);
public sealed record TestFormatReport(int Files, int ChangedFiles, IReadOnlyList<TestFormatGroup> Groups);

public sealed class TestFormatService(IDbContextFactory<OlympContext> factory, IAuthorizationService authorization)
{
    private static readonly TestNormalizationOptions AllOptions = new()
    {
        FinalNewline = true,
        TrimFinalEmptyLines = true,
        TrimTrailingSpaces = true,
        CollapseSpaces = true,
        RemoveTabs = true
    };

    public async Task<IReadOnlyList<ContestBatchItem>> ContestsAsync(ClaimsPrincipal actor, CancellationToken token = default)
    {
        await AuthorizeAsync(actor);
        await using var db = await factory.CreateDbContextAsync(token);
        return await db.Contests.AsNoTracking().Where(c => c.Problems.Any(p => p.Tests.Count != 0))
            .OrderBy(c => c.Id).Select(c => new ContestBatchItem(c.Id, c.Name)).ToArrayAsync(token);
    }

    public async Task<TestFormatReport> CheckAsync(ClaimsPrincipal actor, int contestId, CancellationToken token = default)
    {
        await AuthorizeAsync(actor);
        await using var db = await factory.CreateDbContextAsync(token);
        var groups = new Dictionary<(int Problem, bool Output, TestFormatIssue Issue), (string Name, List<int> Numbers, Dictionary<byte, long> Bytes)>();
        int files = 0, changed = 0;
        await foreach (var test in db.Tests.AsNoTracking().Where(t => t.Problem.ContestId == contestId)
            .OrderBy(t => t.Problem.Number).ThenBy(t => t.ProblemId).ThenBy(t => t.Number)
            .Select(t => new { t.ProblemId, t.Problem.Number, t.Problem.Name, TestNumber = t.Number, t.Input, t.Output })
            .AsAsyncEnumerable().WithCancellation(token))
        {
            Inspect(test.Input, false);
            Inspect(test.Output, true);
            void Inspect(byte[] data, bool output)
            {
                files++;
                if (!data.AsSpan().SequenceEqual(TestNormalization.Apply(data, AllOptions))) changed++;
                var issues = TestNormalization.Inspect(data);
                foreach (var issue in Enum.GetValues<TestFormatIssue>().Where(i => i != TestFormatIssue.None && issues.HasFlag(i)))
                {
                    var key = (test.ProblemId, output, issue);
                    if (!groups.TryGetValue(key, out var group))
                        groups[key] = group = ($"{test.Number}. {test.Name}", [], []);
                    group.Numbers.Add(test.TestNumber);
                    if (issue == TestFormatIssue.UnusualBytes)
                        foreach (byte value in data)
                            if (value is not (>= 0x20 and <= 0x7e) and not (13 or 10))
                                group.Bytes[value] = group.Bytes.GetValueOrDefault(value) + 1;
                }
            }
        }
        return new(files, changed, [.. groups.Select(g => new TestFormatGroup(g.Key.Problem, g.Value.Name, g.Key.Output,
            g.Key.Issue, g.Value.Numbers, g.Value.Bytes))]);
    }

    private async Task AuthorizeAsync(ClaimsPrincipal actor)
    {
        if (!(await authorization.AuthorizeAsync(actor, PolicyNames.Admin)).Succeeded) throw new UnauthorizedAccessException();
    }
}

using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Olymp.Checker;
using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.Statements;
using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Contests;

public sealed record MaterialChange(string Name, string? Before, string? After, bool IsTestData = false)
{
    public bool IsDeletion => !IsTestData && Before is not null && After is null;
}

public sealed class MaterialImportRow
{
    internal MaterialImportRow(ContestMaterials source) => Source = source;
    internal ContestMaterials Source { get; }
    internal string? Snapshot { get; set; }
    public int? ContestId => Source.ContestId;
    public string Name { get; internal set; } = "";
    public IReadOnlyList<MaterialChange> Changes { get; internal set; } = [];
    public string? Error { get; internal set; }
    public bool Saved { get; internal set; }
    public bool CanSave => !Saved && Error is null && Changes.Count != 0;
}

public sealed class MaterialImportService(IDbContextFactory<OlympContext> factory, IAuthorizationService authorization,
    IOptions<ContestImportOptions> options, IEnumerable<ISimpleChecker> supportedCheckers)
{
    public async Task<IReadOnlyList<MaterialImportRow>> PreviewAsync(ClaimsPrincipal actor, Stream archive,
        CancellationToken token = default)
    {
        await AuthorizeAsync(actor);
        var materials = await MaterialArchive.ReadAsync(archive, options.Value, token);
        var rows = new List<MaterialImportRow>();
        foreach (var source in materials)
        {
            token.ThrowIfCancellationRequested();
            var row = new MaterialImportRow(source) { Name = source.Folder, Error = source.Error };
            rows.Add(row);
            if (row.Error is not null) continue;
            try
            {
                await using var db = await factory.CreateDbContextAsync(token);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                var contest = await LoadAsync(db, source, false, token)
                    ?? throw new OperationValidationException(SiteResources.ImportUnknownId);
                row.Name = contest.Name;
                row.Snapshot = Snapshot(contest, source);
                var checkers = await LoadCheckersAsync(db, source, token);
                var changes = PrepareChanges(contest, source, checkers);
                await transaction.CommitAsync(token);
                row.Changes = changes;
            }
            catch (Exception exception) when (exception is OperationValidationException or EncoderFallbackException)
            {
                row.Error = exception is EncoderFallbackException ? SiteResources.MaterialTableEncoding : exception.Message;
            }
        }
        return rows;
    }

    public async Task SaveAsync(ClaimsPrincipal actor, MaterialImportRow preview, CancellationToken token = default)
    {
        await AuthorizeAsync(actor);
        if (!preview.CanSave || preview.Snapshot is null) throw new OperationValidationException(SiteResources.ImportValidationRequired);
        await using var db = await factory.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var contest = await LoadAsync(db, preview.Source, true, token);
        if (contest is null || Snapshot(contest, preview.Source) != preview.Snapshot)
            throw new OperationValidationException(SiteResources.ImportStale);
        var previousTables = new[] { contest.FinalTable, contest.OfficialTable }.OfType<Blob>().ToArray();
        _ = await LoadCheckersAsync(db, preview.Source, token);
        Apply(contest, preview.Source);
        await AuthorizeAsync(actor);
        await db.SaveChangesAsync(token);
        foreach (var old in previousTables.Where(b => b.Id != contest.FinalTableId && b.Id != contest.OfficialTableId).DistinctBy(b => b.Id))
        {
            if (!await db.Contests.AnyAsync(c => c.FinalTableId == old.Id || c.OfficialTableId == old.Id || c.ProblemPdfId == old.Id || c.TestZipId == old.Id, token))
                db.Blobs.Remove(old);
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        preview.Saved = true;
    }

    private async Task AuthorizeAsync(ClaimsPrincipal actor)
    {
        if (!(await authorization.AuthorizeAsync(actor, PolicyNames.Admin)).Succeeded)
            throw new UnauthorizedAccessException();
    }

    private static async Task<Contest?> LoadAsync(OlympContext db, ContestMaterials source, bool tracking, CancellationToken token)
    {
        var query = db.Contests.Where(c => c.Id == source.ContestId).Include(c => c.FinalTable).Include(c => c.OfficialTable)
            .Include(c => c.Problems).ThenInclude(p => p.Checker).AsQueryable();
        if (source.Participants.Count != 0) query = query.Include(c => c.Competitors).ThenInclude(p => p.Members);
        var contest = await (tracking ? query.AsTracking() : query.AsNoTracking()).AsSplitQuery().SingleOrDefaultAsync(token);
        if (contest is null) return null;
        var problems = contest.Problems.ToDictionary(p => p.Id);
        foreach (var problem in problems.Values)
        {
            List<Test> initialTests = [];
            db.Entry(problem).Collection(p => p.Tests).CurrentValue = initialTests;
        }
        int[] ids = [.. source.OpenTests.Keys.Union(source.Problems.Where(p => p.Value.Tests.Count != 0 || p.Value.TestNormalization is not null).Select(p => p.Key))];
        if (ids.Length == 0) return contest;
        var metadata = await db.Tests.AsNoTracking().Where(t => ids.Contains(t.ProblemId) && t.Problem.ContestId == contest.Id)
            .Select(t => new { t.Id, t.ProblemId, t.Number, t.IsActive, t.IsOpen }).ToArrayAsync(token);
        var tests = new Dictionary<int, Test>();
        foreach (var item in metadata)
        {
            var problem = problems[item.ProblemId];
            var test = new Test
            {
                Id = item.Id,
                ProblemId = item.ProblemId,
                Problem = problem,
                Number = item.Number,
                IsActive = item.IsActive,
                IsOpen = item.IsOpen,
                Input = [],
                Output = []
            };
            problem.Tests.Add(test);
            tests.Add(test.Id, test);
        }
        var payloadIds = new List<int>();
        foreach (var problem in problems.Values)
            if (source.Problems.TryGetValue(problem.Id, out var update) && (update.Tests.Count != 0 || update.TestNormalization is not null))
            {
                var open = source.OpenTests.TryGetValue(problem.Id, out var selection)
                    ? OpenTestNumbers(problem, selection).ToHashSet() : [.. problem.Tests.Where(t => t.IsOpen).Select(t => t.Number)];
                var supplied = update.Tests.Select(t => t.Number).ToHashSet();
                payloadIds.AddRange(problem.Tests.Where(t => update.TestNormalization is not null
                    || (open.Contains(t.Number) && supplied.Contains(t.Number))).Select(t => t.Id));
            }
        if (payloadIds.Count != 0)
            foreach (var payload in await db.Tests.AsNoTracking().Where(t => payloadIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Input, t.Output }).ToArrayAsync(token))
            {
                tests[payload.Id].Input = payload.Input;
                tests[payload.Id].Output = payload.Output;
            }
        if (tracking)
            foreach (var test in tests.Values) db.Entry(test).State = EntityState.Unchanged;
        return contest;
    }
    private async Task<Dictionary<int, Olymp.Domain.Models.Checker>> LoadCheckersAsync(OlympContext db, ContestMaterials source, CancellationToken token)
    {
        int[] ids = [.. source.Problems.Values.Where(p => p.CheckerId.HasValue).Select(p => p.CheckerId!.Value).Distinct()];
        if (ids.Length == 0) return [];
        var checkers = await db.Checkers.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, token);
        foreach (int id in ids)
            if (!checkers.ContainsKey(id) || !supportedCheckers.Any(c => c.Id == id))
                throw new OperationValidationException($"checkerId {id}: {SiteResources.ImportUnsupportedChecker}");
        return checkers;
    }

    private static string Snapshot(Contest contest, ContestMaterials source)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            contest.Name,
            contest.Abbr,
            contest.Description,
            contest.FinalTableId,
            contest.OfficialTableId,
            Final = contest.FinalTable?.Data,
            Official = contest.OfficialTable?.Data,
            Participants = source.Participants.Count == 0 ? null : contest.Competitors.OrderBy(p => p.Id)
                .Select(p => new { p.Id, p.Name, p.IsApproved, p.IsOutOfCompetition, p.IsDisqualified, p.MemberInfos, Members = p.Members.OrderBy(m => m.Id).Select(m => new { m.Id, m.Name }) }),
            Problems = contest.Problems.OrderBy(p => p.Id).Select(p => new
            {
                p.Id,
                p.Text,
                p.Number,
                p.Name,
                p.TimeLimit,
                p.SlowTimeLimit,
                p.MemoryLimit,
                p.CheckerId,
                p.IsActive,
                Tests = source.OpenTests.ContainsKey(p.Id) || (source.Problems.GetValueOrDefault(p.Id) is { } update && (update.Tests.Count > 0 || update.TestNormalization is not null))
                    ? p.Tests.OrderBy(t => t.Id).Select(t => new { t.Id, t.Number, t.Input, t.Output, t.IsOpen, t.IsActive }) : null
            })
        });
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static List<MaterialChange> PrepareChanges(Contest contest, ContestMaterials source, Dictionary<int, Olymp.Domain.Models.Checker> checkers)
    {
        var changes = new List<MaterialChange>();
        if (source.Name is { } name && contest.Name != name)
            changes.Add(new(SiteResources.StaffContest + " · " + SiteResources.StaffName, contest.Name, name));
        foreach (var (path, text) in source.Files)
        {
            string? before = path.ToLowerInvariant() switch
            {
                "description.html" => contest.Description,
                "tables/final.html" => contest.FinalTableText,
                "tables/official.html" => contest.OfficialTableText,
                _ => throw new InvalidDataException()
            };
            string? after = string.IsNullOrWhiteSpace(text) ? null : text;
            if (path.StartsWith("tables/", StringComparison.OrdinalIgnoreCase) && after is not null)
                TableBytes(after);
            if (before != after) changes.Add(new(path, before, after));
        }
        foreach (var (id, text) in source.Statements)
        {
            var problem = contest.Problems.SingleOrDefault(p => p.Id == id)
                ?? throw new OperationValidationException($"ID {id}: {SiteResources.MaterialProblemOwnership}");
            if (!string.IsNullOrWhiteSpace(text))
            {
                var document = StatementDocument.Parse(text);
                if (!document.IsValid)
                    throw new OperationValidationException($"{problem.NameWithNumber}:\n{string.Join("\n", document.Diagnostics.Select(StatementMessages.Diagnostic))}");
                if (problem.Name != document.Title)
                    changes.Add(new($"{problem.NameWithNumber} · ID {id} · {SiteResources.StaffName}", problem.Name, document.Title));
            }
            string? after = string.IsNullOrWhiteSpace(text) ? null : text;
            if (problem.Text != after) changes.Add(new($"{problem.NameWithNumber} · ID {id}", problem.Text, after));
        }
        foreach (var (id, selection) in source.OpenTests)
        {
            var problem = contest.Problems.SingleOrDefault(p => p.Id == id)
                ?? throw new OperationValidationException($"ID {id}: {SiteResources.MaterialProblemOwnership}");
            int[] before = [.. problem.Tests.Where(t => t.IsOpen).Select(t => t.Number).Order()];
            int[] after = OpenTestNumbers(problem, selection);
            if (!before.SequenceEqual(after)) changes.Add(new($"{problem.NameWithNumber} · {SiteResources.StaffOpenTests}",
                before.Length == 0 ? "–" : string.Join(", ", before), after.Length == 0 ? "–" : string.Join(", ", after)));
        }
        foreach (var (id, update) in source.Problems)
        {
            var problem = contest.Problems.SingleOrDefault(p => p.Id == id)
                ?? throw new OperationValidationException($"ID {id}: {SiteResources.MaterialProblemOwnership}");
            AddLimit(SiteResources.TimeLimit, problem.TimeLimit, update.TimeLimit);
            AddLimit(SiteResources.ImportSlowTimeLimit, problem.SlowTimeLimit, update.SlowTimeLimit);
            AddLimit(SiteResources.MemoryLimit, problem.MemoryLimit, update.MemoryLimit);
            if (update.CheckerId is int checkerId && checkerId != problem.CheckerId)
                changes.Add(new($"{problem.NameWithNumber} · {SiteResources.StaffChecker}",
                    $"{problem.Checker.Description} · ID {problem.CheckerId}", $"{checkers[checkerId].Description} · ID {checkerId}"));
            if (update.Tests.Any(t => problem.Tests.All(saved => saved.Number != t.Number)))
                throw new OperationValidationException($"{problem.NameWithNumber}: {SiteResources.MaterialTestMissing}");
            var open = source.OpenTests.TryGetValue(id, out var selection)
                ? OpenTestNumbers(problem, selection).ToHashSet() : [.. problem.Tests.Where(t => t.IsOpen).Select(t => t.Number)];
            int[] changed = [.. UpdatedTests(problem, update, open).Where(t => !t.Saved.Input.AsSpan().SequenceEqual(t.Input)
                || !t.Saved.Output.AsSpan().SequenceEqual(t.Output)).Select(t => t.Saved.Number).Order()];
            if (changed.Length != 0)
                changes.Add(new($"{problem.NameWithNumber} · {SiteResources.ImportChangedTests} ({changed.Length}): {string.Join(", ", changed)}", null, null, IsTestData: true));
            void AddLimit(string label, int before, int? after)
            {
                if (after.HasValue && before != after.Value)
                    changes.Add(new($"{problem.NameWithNumber} · {label}", before.ToString(), after.Value.ToString()));
            }
        }
        var renamedParticipants = source.Participants.Where(p => p.Name is not null).ToDictionary(p => p.Id, p => p.Name!);
        var finalParticipantNames = source.Participants.Count == 0 ? null : contest.Competitors.ToLookup(
            p => renamedParticipants.GetValueOrDefault(p.Id) ?? p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var item in source.Participants)
        {
            var participant = contest.Competitors.SingleOrDefault(p => p.Id == item.Id)
                ?? throw new OperationValidationException($"ID {item.Id}: {SiteResources.MaterialParticipantOwnership}");
            string label = $"{participant.Name} · ID {item.Id}";
            if (item.Name is { } participantName && participantName != participant.Name)
            {
                if (finalParticipantNames![participantName].Any(p => p.Id != item.Id))
                    throw new OperationValidationException(SiteResources.TeamNameAlreadyRegistered);
                changes.Add(new($"{label} · {SiteResources.StaffName}", participant.Name, participantName));
            }
            if (item.Members is { } members)
            {
                var current = AdminParticipantService.ReadRoster(participant);
                if (members.Count != current.Count || members.Where((m, i) => m.HasUserId && m.UserId != current[i].Id).Any())
                    throw new OperationValidationException($"{label}: {SiteResources.MaterialRosterMismatch}");
                foreach (var (index, member) in members.Index())
                {
                    if (string.IsNullOrWhiteSpace(member.Name) || member.Name.Contains(';'))
                        throw new OperationValidationException(string.Format(SiteResources.MaterialInvalidField, "members.name"));
                    if (member.Name != current[index].Name)
                        changes.Add(new($"{label} · {SiteResources.MaterialMemberName} {index + 1}", current[index].Name, member.Name));
                }
            }
            AddFlag(SiteResources.StaffApproval, participant.IsApproved, item.IsApproved);
            AddFlag(SiteResources.StaffUnofficial, participant.IsOutOfCompetition, item.IsOutOfCompetition);
            AddFlag(SiteResources.StaffDisqualified, participant.IsDisqualified, item.IsDisqualified);

            void AddFlag(string field, bool before, bool? after)
            {
                if (after is bool value && value != before)
                    changes.Add(new($"{label} · {field}", before ? SiteResources.StaffYes : SiteResources.StaffNo,
                        value ? SiteResources.StaffYes : SiteResources.StaffNo));
            }
        }
        return changes;
    }

    private static int[] OpenTestNumbers(Problem problem, OpenTestMaterials selection)
    {
        if (selection.Numbers is { } numbers)
        {
            if (numbers.Any(number => problem.Tests.All(t => t.Number != number)))
                throw new OperationValidationException($"{problem.NameWithNumber}: {SiteResources.MaterialOpenTestsInvalid}");
            if (problem.IsActive && numbers.Count == 0)
                throw new OperationValidationException($"{problem.NameWithNumber}: {SiteResources.ImportOpenCountInvalid}");
            return [.. numbers.Order()];
        }
        int count = selection.Count!.Value;
        if (count < (problem.IsActive ? 1 : 0) || count > problem.Tests.Count)
            throw new OperationValidationException($"{problem.NameWithNumber}: {SiteResources.ImportOpenCountInvalid}");
        return [.. problem.Tests.OrderBy(t => t.Number).Take(count).Select(t => t.Number)];
    }

    private static void Apply(Contest contest, ContestMaterials source)
    {
        foreach (var (id, selection) in source.OpenTests)
        {
            var problem = contest.Problems.Single(p => p.Id == id);
            var numbers = OpenTestNumbers(problem, selection).ToHashSet();
            foreach (var test in problem.Tests) test.IsOpen = numbers.Contains(test.Number);
        }
        foreach (var (id, update) in source.Problems)
        {
            var problem = contest.Problems.Single(p => p.Id == id);
            if (update.TimeLimit.HasValue) problem.TimeLimit = update.TimeLimit.Value;
            if (update.SlowTimeLimit.HasValue) problem.SlowTimeLimit = update.SlowTimeLimit.Value;
            if (update.MemoryLimit.HasValue) problem.MemoryLimit = update.MemoryLimit.Value;
            if (update.CheckerId.HasValue) problem.CheckerId = update.CheckerId.Value;
            var open = problem.Tests.Where(t => t.IsOpen).Select(t => t.Number).ToHashSet();
            foreach (var (saved, input, output) in UpdatedTests(problem, update, open))
            {
                saved.Input = input;
                saved.Output = output;
            }
        }
        if (source.Name is { } name) contest.Name = name;
        foreach (var (path, text) in source.Files)
        {
            string? after = string.IsNullOrWhiteSpace(text) ? null : text;
            switch (path.ToLowerInvariant())
            {
                case "description.html": contest.Description = after; break;
                case "tables/final.html":
                    contest.FinalTable = SetTable(contest.FinalTable, after);
                    break;
                case "tables/official.html":
                    contest.OfficialTable = SetTable(contest.OfficialTable, after);
                    break;
            }
        }
        foreach (var (id, text) in source.Statements)
        {
            var problem = contest.Problems.Single(p => p.Id == id);
            problem.Text = string.IsNullOrWhiteSpace(text) ? null : text;
            if (problem.Text is not null) problem.Name = StatementDocument.Parse(problem.Text).Title!;
        }
        foreach (var item in source.Participants)
        {
            var participant = contest.Competitors.Single(p => p.Id == item.Id);
            if (item.Members is { } members)
            {
                var current = AdminParticipantService.ReadRoster(participant);
                if (members.Where((m, i) => m.Name != current[i].Name).Any())
                    participant.MemberInfos = AdminParticipantService.WriteRoster([.. members.Select((m, i) => (m.Name, current[i].Id))]);
            }
            if (item.Name is { } participantName) participant.Name = participantName;
            if (item.IsApproved is bool approved) participant.IsApproved = approved;
            if (item.IsOutOfCompetition is bool unofficial) participant.IsOutOfCompetition = unofficial;
            if (item.IsDisqualified is bool disqualified) participant.IsDisqualified = disqualified;
        }
    }

    private static IEnumerable<(Test Saved, byte[] Input, byte[] Output)> UpdatedTests(Problem problem, ProblemMaterials update, HashSet<int> open)
    {
        var supplied = update.Tests.ToDictionary(t => t.Number);
        foreach (var saved in problem.Tests)
        {
            var replacement = open.Contains(saved.Number) ? supplied.GetValueOrDefault(saved.Number) : null;
            if (replacement is null && update.TestNormalization is null) continue;
            byte[] input = replacement?.Input ?? saved.Input, output = replacement?.Output ?? saved.Output;
            if (update.TestNormalization is { } normalization)
            {
                input = TestNormalization.Apply(input, normalization);
                output = TestNormalization.Apply(output, normalization);
            }
            yield return (saved, input, output);
        }
    }

    private static byte[] TableBytes(string text) => Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(text);

    private static Blob? SetTable(Blob? table, string? text)
    {
        if (text is null) return null;
        if (table is null) return new Blob { Data = TableBytes(text) };
        table.Data = TableBytes(text);
        return table;
    }
}

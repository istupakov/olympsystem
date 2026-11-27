using System.Text.Json;

using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Contests;

public sealed record ContestMaterials(string Folder, int? ContestId, IReadOnlyDictionary<string, string> Files,
    IReadOnlyDictionary<int, string> Statements, string? Error = null)
{
    public string? Name { get; init; }
    public IReadOnlyDictionary<int, OpenTestMaterials> OpenTests { get; init; } = new Dictionary<int, OpenTestMaterials>();
    public IReadOnlyDictionary<int, ProblemMaterials> Problems { get; init; } = new Dictionary<int, ProblemMaterials>();
    public IReadOnlyList<ParticipantMaterials> Participants { get; init; } = [];
}

public sealed record ParticipantMaterials(int Id, string? Name, bool? IsApproved, bool? IsOutOfCompetition, bool? IsDisqualified)
{
    public IReadOnlyList<MemberMaterials>? Members { get; init; }
}
public sealed record ProblemMaterials(int? TimeLimit, int? SlowTimeLimit, int? MemoryLimit, IReadOnlyList<ImportedTest> Tests)
{
    public int? CheckerId { get; init; }
    public TestNormalizationOptions? TestNormalization { get; init; }
}

public sealed record OpenTestMaterials(int? Count, IReadOnlyList<int>? Numbers);

public sealed record MemberMaterials(string Name, int? UserId, bool HasUserId);

public static class MaterialArchive
{
    public static async Task<IReadOnlyList<ContestMaterials>> ReadAsync(Stream source, ContestImportOptions options,
        CancellationToken token = default)
    {
        using var archive = await ImportArchive.ReadAsync(source, options, token);
        var files = archive.Files;
        var manifests = files.Keys.Where(p => p.Split('/').Length == 2 && p.EndsWith("/contest.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length == 0 || files.Keys.Any(p => !manifests.Any(m => p.StartsWith(m[..^"contest.json".Length], StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException(SiteResources.MaterialArchiveStructure);
        var result = new List<ContestMaterials>();
        var contestIds = new HashSet<int>();
        foreach (string manifest in manifests)
        {
            string prefix = manifest[..^"contest.json".Length];
            int? contestId = null;
            try
            {
                using var metadata = JsonDocument.Parse(await ImportArchive.ReadEntryAsync(files[manifest], token));
                contestId = ReadId(metadata.RootElement);
                if (!contestIds.Add(contestId.Value)) throw new InvalidDataException(SiteResources.MaterialDuplicateId);
                string? name = ReadName(metadata.RootElement);
                var materials = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in new[] { "description.html", "tables/final.html", "tables/official.html" })
                    if (files.TryGetValue(prefix + path, out var entry)) materials.Add(path, await ImportArchive.ReadUtf8Async(entry, token));
                var statements = new Dictionary<int, string>();
                var openTests = new Dictionary<int, OpenTestMaterials>();
                var problems = new Dictionary<int, ProblemMaterials>();
                var folders = files.Keys.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && p[prefix.Length..].Split('/').Length == 2
                    && (p.EndsWith("/problem.json", StringComparison.OrdinalIgnoreCase) || p.EndsWith("/statement.md", StringComparison.OrdinalIgnoreCase)))
                    .Select(p => p[..p.LastIndexOf('/')]).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string folder in folders)
                {
                    if (!files.TryGetValue(folder + "/problem.json", out var problemFile))
                        throw new InvalidDataException(SiteResources.MaterialMissingId);
                    using var problemJson = JsonDocument.Parse(await ImportArchive.ReadEntryAsync(problemFile, token));
                    int problemId = ReadId(problemJson.RootElement);
                    if (!problems.TryAdd(problemId, new(ReadPositiveInt(problemJson.RootElement, "timeLimit"),
                        ReadPositiveInt(problemJson.RootElement, "slowTimeLimit"), ReadPositiveInt(problemJson.RootElement, "memoryLimit"),
                        await archive.ReadTestsAsync(folder, int.MaxValue, token))
                    { CheckerId = ReadPositiveInt(problemJson.RootElement, "checkerId"), TestNormalization = TestNormalizationOptions.Read(problemJson.RootElement) }))
                        throw new InvalidDataException(SiteResources.MaterialDuplicateId);
                    string statementPath = folder + "/statement.md";
                    if (files.ContainsKey(statementPath))
                        statements.Add(problemId, await archive.ReadStatementAsync(statementPath, token));
                    OpenTestMaterials selection;
                    if (problemJson.RootElement.TryGetProperty("openTests", out var numbers))
                    {
                        if (numbers.ValueKind != JsonValueKind.Array)
                            throw new InvalidDataException(SiteResources.MaterialOpenTestsInvalid);
                        var values = new HashSet<int>();
                        foreach (var number in numbers.EnumerateArray())
                            if (number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int value) || value <= 0 || !values.Add(value))
                                throw new InvalidDataException(SiteResources.MaterialOpenTestsInvalid);
                        selection = new(null, [.. values.Order()]);
                    }
                    else
                    {
                        if (!problemJson.RootElement.TryGetProperty("openTestCount", out var count)) continue;
                        if (count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int value) || value < 0)
                            throw new InvalidDataException(SiteResources.ImportOpenCountInvalid);
                        selection = new(value, null);
                    }
                    if (!openTests.TryAdd(problemId, selection))
                        throw new InvalidDataException(SiteResources.MaterialDuplicateId);
                }
                var participants = new List<ParticipantMaterials>();
                if (files.TryGetValue(prefix + "participants.jsonl", out var participantFile))
                {
                    var ids = new HashSet<int>();
                    using var reader = new StringReader(await ImportArchive.ReadUtf8Async(participantFile, token));
                    while (await reader.ReadLineAsync(token) is { } line)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        using var json = JsonDocument.Parse(line);
                        var item = json.RootElement;
                        int id = ReadId(item);
                        if (!ids.Add(id)) throw new InvalidDataException(SiteResources.MaterialDuplicateId);
                        participants.Add(new(id, ReadName(item), ReadFlag(item, "isApproved"),
                            ReadFlag(item, "isOutOfCompetition"), ReadFlag(item, "isDisqualified"))
                        { Members = ReadMembers(item) });
                    }
                }
                result.Add(new(prefix.TrimEnd('/'), contestId, materials, statements) { Name = name, Participants = participants, OpenTests = openTests, Problems = problems });
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or System.Text.DecoderFallbackException)
            {
                result.Add(new(prefix.TrimEnd('/'), contestId, new Dictionary<string, string>(), new Dictionary<int, string>(), exception.Message));
            }
        }
        // Neither occurrence of an ambiguous contest ID may be saved.
        var duplicates = result.Where(r => r.ContestId.HasValue).GroupBy(r => r.ContestId).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. result.Select(r => duplicates.Contains(r.ContestId) ? r with { Error = SiteResources.MaterialDuplicateId } : r)];

    }

    private static int? ReadPositiveInt(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var value)) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int limit) || limit <= 0)
            throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, field));
        return limit;
    }

    private static List<MemberMaterials>? ReadMembers(JsonElement item)
    {
        if (!item.TryGetProperty("members", out var members)) return null;
        if (members.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, "members"));
        var result = new List<MemberMaterials>();
        foreach (var member in members.EnumerateArray())
        {
            if (member.ValueKind != JsonValueKind.Object || ReadName(member) is not { } name || name.Contains(';'))
                throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, "members.name"));
            bool hasId = member.TryGetProperty("userId", out var id);
            int? userId = null;
            if (hasId && id.ValueKind != JsonValueKind.Null)
            {
                if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int value) || value <= 0)
                    throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, "members.userId"));
                userId = value;
            }
            result.Add(new(name, userId, hasId));
        }
        return result;
    }

    private static int ReadId(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id)
            || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int value) || value <= 0)
            throw new InvalidDataException(SiteResources.MaterialMissingId);
        return value;
    }

    private static string? ReadName(JsonElement item)
    {
        if (!item.TryGetProperty("name", out var name)) return null;
        if (name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()))
            throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, "name"));
        return name.GetString()!;
    }

    private static bool? ReadFlag(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var value)) return null;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, field));
        return value.GetBoolean();
    }
}

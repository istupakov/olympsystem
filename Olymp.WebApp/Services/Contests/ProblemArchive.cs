using System.IO.Compression;
using System.Text.Json;

using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Contests;

public sealed class ProblemManifest
{
    public int? Id { get; set; }
    public int? Number { get; set; }
    public string? Name { get; set; }
    public int? TimeLimit { get; set; }
    public int? SlowTimeLimit { get; set; }
    public int? MemoryLimit { get; set; }
    public int? CheckerId { get; set; }
    public bool? IsActive { get; set; }
    public int? OpenTestCount { get; set; }
    public bool? TestsComplete { get; set; }
    public Dictionary<int, int>? Scores { get; set; }
    public int[]? InactiveTests { get; set; }
    public Dictionary<int, string>? TestComments { get; set; }
    public int[]? OpenTests { get; set; }
    public TestNormalizationOptions? TestNormalization { get; set; }
}

public sealed record ImportedTest(int Number, byte[] Input, byte[] Output);
public sealed record ImportedSolution(string Filename, string Source);
public sealed record ImportedProblem(string Folder, ProblemManifest Manifest, IReadOnlyList<ImportedTest> Tests,
    string? Validator, IReadOnlyList<ImportedSolution> Solutions, string? Error = null, string? Statement = null);
public sealed record ImportedContest(int? ContestId, IReadOnlyList<ImportedProblem> Problems);

public static class ProblemArchive
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<ImportedContest> ReadAsync(Stream source, ContestImportOptions options,
        CancellationToken token = default)
    {
        using var archive = await ImportArchive.ReadAsync(source, options, token);
        var files = archive.Files;
        var contestFiles = files.Keys.Where(x => x.EndsWith("/contest.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (contestFiles.Length > 1 || contestFiles.Any(x => x.Split('/').Length != 2))
            throw new InvalidDataException(SiteResources.ImportSingleContest);
        int? contestId = null;
        string prefix = "";
        if (contestFiles.Length == 1)
        {
            prefix = contestFiles[0][..^"contest.json".Length];
            using var metadata = JsonDocument.Parse(await ImportArchive.ReadEntryAsync(files[contestFiles[0]], token));
            if (metadata.RootElement.TryGetProperty("id", out var id)) contestId = id.GetInt32();
            if (files.Keys.Any(x => !x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(SiteResources.ImportOutsideContest);
        }
        var folders = files.Keys.Where(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(x => x[prefix.Length..]).Where(x => x.Split('/').Length == 2 && x.EndsWith("/problem.json", StringComparison.OrdinalIgnoreCase))
            .Select(x => prefix + x[..^"/problem.json".Length]).ToArray();
        if (folders.Length == 0) throw new InvalidDataException(SiteResources.ImportNoProblems);
        var result = new List<ImportedProblem>();
        foreach (var folder in folders)
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<ProblemManifest>(await ImportArchive.ReadEntryAsync(files[$"{folder}/problem.json"], token), JsonOptions)
                    ?? throw new InvalidDataException(SiteResources.ImportJsonObject);
                var tests = await archive.ReadTestsAsync(folder, 999, token);
                manifest.TestNormalization?.Validate();
                var solutions = new List<ImportedSolution>();
                string solutionPrefix = folder + "/solutions/";
                foreach (var (path, entry) in files.Where(f => f.Key.StartsWith(solutionPrefix, StringComparison.OrdinalIgnoreCase)))
                    solutions.Add(new(path[solutionPrefix.Length..], await ReadTextAsync(entry, token)));
                string? validator = files.TryGetValue($"{folder}/validator.cpp", out var file) ? await ReadTextAsync(file, token) : null;
                string? statement = files.ContainsKey($"{folder}/statement.md") ? await archive.ReadStatementAsync($"{folder}/statement.md", token) : null;
                result.Add(new(folder, manifest, tests, validator, solutions, Statement: statement));
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or System.Text.DecoderFallbackException)
            {
                result.Add(new(folder, new(), [], null, [], ex.Message));
            }
        }
        return new(contestId, result);
    }

    private static async Task<string> ReadTextAsync(ZipArchiveEntry entry, CancellationToken token)
    {
        using var reader = new StreamReader(new MemoryStream(await ImportArchive.ReadEntryAsync(entry, token)), new System.Text.UTF8Encoding(false, true));
        return await reader.ReadToEndAsync(token);
    }
}

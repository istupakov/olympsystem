using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Olymp.Statements;

public sealed record StatementExample(byte[] Input, byte[] Output, int Number = 0);
public sealed record PrintableProblem(int Number, string Name, int TimeLimit, int MemoryLimit,
    StatementDocument? Document, IReadOnlyList<StatementExample> Examples, bool IsActive = true);

public static class StatementTexArchive
{
    public static async Task WriteAsync(Stream destination, string contestName, string contestAbbr, DateTimeOffset start,
        IReadOnlyList<PrintableProblem> problems, string unavailable, CancellationToken token = default)
    {
        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        await WriteAsync(archive, "", contestName, contestAbbr, start, problems, unavailable, token: token);
    }

    public static async Task WriteAsync(ZipArchive archive, string prefix, string contestName, string contestAbbr, DateTimeOffset start,
        IReadOnlyList<PrintableProblem> problems, string unavailable, bool sharedFiles = false, CancellationToken token = default)
    {
        if (problems.Any(p => p.Number < 0) || problems.Select(p => p.Number).Distinct().Count() != problems.Count)
            throw new InvalidDataException("Problem numbers must be non-negative and unique.");
        var assembly = typeof(StatementTexArchive).Assembly;
        using var preamble = new StreamReader(assembly.GetManifestResourceStream("Olymp.Statements.Latex.preamble.tex")
            ?? throw new InvalidOperationException("Missing preamble resource."));
        var main = new StringBuilder((await preamble.ReadToEndAsync(token))
            .Replace("STATEMENT_CONTEST_HEADER", ContestHeader(contestName, contestAbbr, start), StringComparison.Ordinal));
        main.Append("\n\\begin{document}\n\\raggedbottom\n");
        var warnings = new List<string>();
        int previousNumber = 0;
        foreach (var problem in problems.OrderBy(p => p.Number))
        {
            string stem = "problem" + problem.Number.ToString("D2", CultureInfo.InvariantCulture);
            string imagePrefix = (sharedFiles ? "../" : "") + stem + "/";
            string title = problem.Document is { IsValid: true } valid ? valid.Title! : problem.Name;
            var text = new StringBuilder();
            if (problem.Number - 1 != previousNumber)
                text.Append("\\setcounter{problem}{").Append(problem.Number - 1).Append("}\n");
            if (problem.IsActive) previousNumber = problem.Number;
            text.Append("\\begin{problem}{").Append(StatementDocument.Escape(title, true)).Append("}{}{}{").Append(problem.TimeLimit)
                .Append(" с}{").Append(problem.MemoryLimit).Append(" MiB}{}\n");
            if (problem.Document is { IsValid: true } document)
            {
                text.Append(document.Latex(imagePrefix: imagePrefix));
                if (!sharedFiles)
                    foreach (var image in document.Images)
                        await WriteBytesAsync(archive, prefix + imagePrefix + image.Filename, image.Data, token);
            }
            else
            {
                text.Append(StatementDocument.Escape(unavailable, true)).Append('\n');
                warnings.Add($"{problem.Number}. {problem.Name}: {unavailable}");
            }
            if (problem.Examples.Count != 0)
            {
                text.Append(problem.Examples.Count == 1 ? "\\Example\n" : "\\Examples\n").Append("\\begin{autoexample}%\n");
                foreach (var (exampleIndex, example) in problem.Examples.Index())
                {
                    string input = $"samples/{stem}-{exampleIndex + 1}.in", output = $"samples/{stem}-{exampleIndex + 1}.out";
                    if (sharedFiles)
                    {
                        string number = example.Number.ToString("D3", CultureInfo.InvariantCulture);
                        input = $"../{stem}/tests/input{number}.txt";
                        output = $"../{stem}/tests/output{number}.txt";
                    }
                    else
                    {
                        await WriteBytesAsync(archive, prefix + input, example.Input, token);
                        await WriteBytesAsync(archive, prefix + output, example.Output, token);
                    }
                    text.Append("\\exmpfile{").Append(input).Append("}{").Append(output).Append("}%\n");
                }
                text.Append("\\end{autoexample}\n");
            }
            if (problem.Document is { IsValid: true } notes)
                text.Append(notes.Latex(notesOnly: true, imagePrefix: imagePrefix, exampleCount: problem.Examples.Count));
            text.Append("\\end{problem}\n");
            await WriteTextAsync(archive, prefix + stem + ".tex", text.ToString(), token);
            if (problem.IsActive) main.Append("\\input{").Append(stem).Append(".tex}\n");
        }
        main.Append("\\end{document}\n");
        await WriteTextAsync(archive, prefix + "statements.tex", main.ToString(), token);
        if (warnings.Count != 0) await WriteTextAsync(archive, prefix + "warnings.txt", string.Join('\n', warnings), token);
        await WriteTextAsync(archive, prefix + "build.sh", "#!/bin/sh\nset -eu\ncd -- \"$(dirname -- \"$0\")\"\npdflatex -no-shell-escape -halt-on-error -interaction=nonstopmode statements.tex\npdflatex -no-shell-escape -halt-on-error -interaction=nonstopmode statements.tex\n", token);
        foreach (string name in new[] { "olymp.sty", "LICENSE" })
        {
            await using var source = assembly.GetManifestResourceStream("Olymp.Statements.Latex." + name)
                ?? throw new InvalidOperationException("Missing template resource: " + name);
            await using var target = archive.CreateEntry(prefix + name).Open();
            await source.CopyToAsync(target, token);
        }
    }

    private static string ContestHeader(string name, string abbr, DateTimeOffset start)
    {
        bool international = abbr.StartsWith("acm", StringComparison.OrdinalIgnoreCase) || abbr.StartsWith("icpc", StringComparison.OrdinalIgnoreCase);
        bool personal = abbr.StartsWith("nsk", StringComparison.OrdinalIgnoreCase);
        bool university = abbr.StartsWith("nstu", StringComparison.OrdinalIgnoreCase);
        string title = name;
        string location = "Новосибирск";
        string date = start.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU"));
        if (international)
        {
            location = "Novosibirsk, NSTU";
            date = start.ToString("MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US"));
        }
        else if (personal || university)
        {
            title = personal ? "Новосибирская областная личная олимпиада по программированию"
                : $"Олимпиада по программированию НГТУ {start.Year}";
            location = "Новосибирск, НГТУ";
        }
        return "\\contest\n{" + StatementDocument.Escape(title, true) + "}%\n{"
            + StatementDocument.Escape(location, true) + "}%\n{" + StatementDocument.Escape(date, true) + "}%";
    }

    private static Task WriteTextAsync(ZipArchive archive, string path, string value, CancellationToken token) =>
        WriteBytesAsync(archive, path, Encoding.UTF8.GetBytes(value), token);

    private static async Task WriteBytesAsync(ZipArchive archive, string path, byte[] value, CancellationToken token)
    {
        await using var stream = archive.CreateEntry(path).Open();
        await stream.WriteAsync(value, token);
    }
}

using System.IO.Compression;
using System.Text;

using Microsoft.Extensions.DependencyInjection;

using Olymp.Statements;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Fact]
    public async Task ExampleWidthsSelectWideLayoutForEitherColumnAndResetForFollowingProblems()
    {
        var token = TestContext.Current.CancellationToken;
        static StatementExample Example(string input, string output) => new(Encoding.UTF8.GetBytes(input), Encoding.UTF8.GetBytes(output));
        var cases = new (StatementExample[] Examples, bool Wide)[]
        {
            ([Example("1\n2\n", "YES\n")], false),
            ([Example(new string('X', 60), "1\n")], true),
            ([Example("1\n", new string('Y', 60))], true),
            ([Example("1\n", "2\n"), Example(string.Concat(Enumerable.Repeat("a ", 30)), "3\n")], true),
            ([Example("\t\t\t\t\t\t\t\tX\n", "2\n")], false),
            ([Example(string.Concat(Enumerable.Repeat("X\t", 30)), "2\n")], true),
            ([Example(new string('я', 60), "2\n")], true),
            ([Example("", "")], false),
            ([Example("  1\t\n\n2\n", "YES\n")], false)
        };
        var document = StatementDocument.Parse(StatementTests.Source.Replace("Строка $s$.", "3. Внешний\n\n   - Вложенный\n\n4. Следующий", StringComparison.Ordinal));
        Assert.Empty(document.Diagnostics);
        var problems = cases.Select((sample, index) => new PrintableProblem(index + 1, "Problem", 1, 256, document, sample.Examples)).ToArray();
        using var stream = new MemoryStream();
        await StatementTexArchive.WriteAsync(stream, "Layouts", "test", DateTimeOffset.UnixEpoch, problems, "Missing", token);
        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
            for (int index = 0; index < cases.Length; index++)
            {
                var entry = archive.GetEntry($"problem{index + 1:D2}.tex")!;
                string source;
                using (var reader = new StreamReader(entry.Open())) source = await reader.ReadToEndAsync(token);
                string expected = cases[index].Wide ? "examplewide" : "example";
                string check = $"\\def\\expectedlayout{{{expected}}}\n";
                if (index == 0)
                    foreach (string layout in new[] { "example", "examplewide" })
                        check += $"\\AddToHook{{env/{layout}/begin}}{{\\def\\actuallayout{{{layout}}}\\ifx\\actuallayout\\expectedlayout\\else\\errmessage{{Incorrect example layout}}\\fi}}\n";
                Assert.Contains("\\begin{autoexample}", source);
                source = source.Replace("\\begin{autoexample}", check + "\\begin{autoexample}", StringComparison.Ordinal);
                await using var content = entry.Open();
                content.SetLength(0);
                await content.WriteAsync(Encoding.UTF8.GetBytes(source), token);
            }
        stream.Position = 0;
        using var scope = site.Services.CreateScope();
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(stream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}

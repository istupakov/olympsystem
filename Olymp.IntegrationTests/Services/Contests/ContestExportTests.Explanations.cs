using System.IO.Compression;

using Microsoft.Extensions.DependencyInjection;

using Olymp.Statements;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Theory]
    [InlineData(1, "Explanation")]
    [InlineData(2, "Explanations")]
    public async Task ExplanationsAndEllipsisInMathTextCompileToPdf(int count, string command)
    {
        var token = TestContext.Current.CancellationToken;
        string source = StatementImageTests.Source("$" + StatementCompatibilityTests.CardsFormula + "$")
            .Replace(StatementDocument.NoteHeading, StatementDocument.ExplanationHeading, StringComparison.Ordinal)
            + "\n\n## Примечание\n\nОтдельное примечание.";
        var document = StatementDocument.Parse(source);
        Assert.Empty(document.Diagnostics);
        var examples = Enumerable.Range(0, count).Select(_ => new StatementExample("1\n"u8.ToArray(), "2\n"u8.ToArray())).ToArray();
        using var stream = new MemoryStream();
        await StatementTexArchive.WriteAsync(stream, "Contest", "test", DateTimeOffset.UnixEpoch,
            [new(1, "Problem", 1, 256, document, examples)], "Missing", token);
        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            using var reader = new StreamReader(archive.GetEntry("problem01.tex")!.Open());
            string tex = await reader.ReadToEndAsync(token);
            Assert.Contains("\\" + command + "\n", tex);
            Assert.Contains("\\Note\n", tex);
        }
        stream.Position = 0;
        using var scope = site.Services.CreateScope();
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(stream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}

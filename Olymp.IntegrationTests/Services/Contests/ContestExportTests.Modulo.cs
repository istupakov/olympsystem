using Microsoft.Extensions.DependencyInjection;

using Olymp.Statements;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Fact]
    public async Task ModuloCommandsInInlineAndDisplayMathCompileToPdf()
    {
        var token = TestContext.Current.CancellationToken;
        var document = StatementDocument.Parse(StatementImageTests.Source(
            "Остаток $a \\bmod m$. Сравнения $a \\equiv b \\pmod{m}$ и $a \\equiv b \\mod m$.\n\n$$\na \\bmod m = b \\bmod m \\pmod{10^9 + 7}, \\quad a \\equiv b \\mod{m}\n$$"));
        Assert.Empty(document.Diagnostics);
        using var stream = new MemoryStream();
        await StatementTexArchive.WriteAsync(stream, "Contest", "test", DateTimeOffset.UnixEpoch,
            [new(1, "Problem", 1, 256, document, [])], "Missing", token);
        stream.Position = 0;
        using var scope = site.Services.CreateScope();
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(stream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}

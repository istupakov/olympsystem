using Microsoft.Extensions.DependencyInjection;

using Olymp.Statements;
using Olymp.Tests.Statements;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestExportTests
{
    [Fact]
    public async Task TypographicQuotesInTitlesTextAndTablesCompileToPdf()
    {
        var token = TestContext.Current.CancellationToken;
        string source = StatementImageTests.Source("\"English\", 'single' and don't. \"**Bold**\" and \"$x$\" here.\n\n"
            + "<<Русские кавычки>>... -- next --- last.\n\n"
            + "| \"Column\" | 'Value' |\n| --- | --- |\n| don't | \"text\" |\n\n"
            + "`\"code\" can't`\n\n```\n\"code\" 'single' can't\n```\n\n$f'(x) + \\text{\"don't\"}$")
            .Replace("# Двоичная строка", "# \"Quoted\" title", StringComparison.Ordinal);
        var document = StatementDocument.Parse(source);
        Assert.Empty(document.Diagnostics);
        Assert.Equal("“Quoted” title", document.Title);
        using var stream = new MemoryStream();
        await StatementTexArchive.WriteAsync(stream, "Contest", "test", DateTimeOffset.UnixEpoch,
            [new(1, "Problem", 1, 256, document, [])], "Missing", token);
        stream.Position = 0;
        using var scope = site.Services.CreateScope();
        byte[] pdf = await scope.ServiceProvider.GetRequiredService<StatementPdfService>().CompileAsync(stream, token);
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}

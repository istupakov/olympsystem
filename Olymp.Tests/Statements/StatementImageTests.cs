using System.IO.Compression;
using System.Text;

using Olymp.Statements;
using Olymp.Tests.Shared;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.Tests.Statements;

public class StatementImageTests
{
    public const string PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    public const string PngUrl = "data:image/png;base64," + PngBase64;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static byte[] Png => Convert.FromBase64String(PngBase64);
    public static string Source(string content) => StatementTests.Source.Replace("Строка $s$.", content, StringComparison.Ordinal);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task LimitsFinalUtf8SizeIncludingEachImageOccurrence(int excess)
    {
        string source = Source("![A](<image.png>)\n\n![B](image.png)");
        int growth = 2 * (PngUrl.Length - "image.png".Length);
        source += new string('x', StatementDocument.MaxSourceBytes - Encoding.UTF8.GetByteCount(source) - growth - 2 + excess) + "я";
        if (excess > 0)
        {
            await Assert.ThrowsAsync<StatementSizeException>(() => StatementDocument.EmbedImagesAsync(source,
                (_, _) => Task.FromResult<byte[]?>(Png), Token));
            return;
        }
        string embedded = await StatementDocument.EmbedImagesAsync(source, (_, _) => Task.FromResult<byte[]?>(Png), Token);
        Assert.Equal(StatementDocument.MaxSourceBytes, Encoding.UTF8.GetByteCount(embedded));
        Assert.True(StatementDocument.Parse(embedded).IsValid);
    }

    [Fact]
    public async Task RejectsOversizedSourceBeforeReadingImages()
    {
        string source = Source("![A](image.png)") + new string('я', StatementDocument.MaxSourceBytes / 2);
        Assert.Equal("Size", Assert.Single(StatementDocument.Parse(source).Diagnostics).Code);
        await Assert.ThrowsAsync<StatementSizeException>(() => StatementDocument.EmbedImagesAsync(source,
            (_, _) => throw new InvalidOperationException("Must reject the oversized source first."), Token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BothArchiveImportersReportStatementSizeLimit(bool material, bool embedImage)
    {
        string markdown = Source(embedImage ? "![A](image.png)" : "Text");
        markdown += new string('x', StatementDocument.MaxSourceBytes - Encoding.UTF8.GetByteCount(markdown) + (embedImage ? 0 : 1));
        byte[] source = Encoding.UTF8.GetBytes(markdown);
        using var stream = new MemoryStream(ProblemArchives.Zip(
            ("contest/contest.json", "{\"id\":1}"u8.ToArray()),
            ("contest/problem01/problem.json", "{\"id\":2}"u8.ToArray()),
            ("contest/problem01/statement.md", source),
            ("contest/problem01/image.png", Png)));
        string expected = StatementMessages.Diagnostic(new(1, "Size"));
        if (material)
            Assert.Contains(expected, Assert.Single(await MaterialArchive.ReadAsync(stream, new(), Token)).Error!);
        else
            Assert.Contains(expected, Assert.Single((await ProblemArchive.ReadAsync(stream, new(), Token)).Problems).Error!);
    }

    [Theory]
    [InlineData("![Рисунок](image.png)")]
    [InlineData("![Рисунок](<image.png> \"Подпись\")")]
    [InlineData("![Рисунок][ref]\n\n[ref]: image.png \"Подпись\"")]
    [InlineData("![ref]\n\n[ref]: image.png")]
    public async Task EmbedsAndExtractsImageUrlsWithoutRewritingOtherMarkdown(string markdown)
    {
        string source = Source(markdown);
        string embedded = await StatementDocument.EmbedImagesAsync(source, (path, _) =>
        {
            Assert.Equal("image.png", path);
            return Task.FromResult<byte[]?>(Png);
        }, Token);
        Assert.Equal(source.Replace("image.png", PngUrl, StringComparison.Ordinal), embedded);
        var document = StatementDocument.Parse(embedded);
        Assert.Empty(document.Diagnostics);
        Assert.Equal(Png, Assert.Single(document.Images).Data);
        Assert.Equal(source.Replace("image.png", "image01.png", StringComparison.Ordinal), document.MarkdownWithImageFiles());
        Assert.Contains("src=\"" + PngUrl + "\"", document.Html(StatementSection.Input));
        Assert.Contains("\\statementimage{problem01/image01.png}", document.Latex(imagePrefix: "problem01/"));
    }

    [Fact]
    public async Task RepeatedImagesAreReadAndExportedOnceIncludingNotesAndCodeRemainsLiteral()
    {
        string source = Source("![A](first.png)\n\n![B](first.png)\n\n`![code](missing.png)`\n\n```\n![code](missing.png)\n```")
            .Replace("*Пояснение*.", "![C](second.png)", StringComparison.Ordinal);
        var reads = new List<string>();
        string embedded = await StatementDocument.EmbedImagesAsync(source, (path, _) =>
        {
            reads.Add(path);
            return Task.FromResult<byte[]?>(Png);
        }, Token);
        Assert.Equal(["first.png", "second.png"], reads);
        var document = StatementDocument.Parse(embedded);
        Assert.Empty(document.Diagnostics);
        Assert.Single(document.Images);
        Assert.Contains("![C](image01.png)", document.MarkdownWithImageFiles());
        Assert.Contains("![code](missing.png)", document.MarkdownWithImageFiles());
        using var stream = new MemoryStream();
        await StatementTexArchive.WriteAsync(stream, "Contest", "test", DateTimeOffset.UnixEpoch,
            [new(1, "Problem", 1, 256, document, [])], "Missing", Token);
        stream.Position = 0;
        using var archive = new ZipArchive(stream);
        Assert.Single(archive.Entries, e => e.FullName.EndsWith(".png", StringComparison.Ordinal));
        using var image = archive.GetEntry("problem01/image01.png")!.Open();
        using var bytes = new MemoryStream();
        await image.CopyToAsync(bytes, Token);
        Assert.Equal(Png, bytes.ToArray());
        using var tex = new StreamReader(archive.GetEntry("problem01.tex")!.Open());
        string latex = await tex.ReadToEndAsync(Token);
        Assert.Contains("\\Note\n\\statementimage{problem01/image01.png}", latex);
    }

    [Theory]
    [InlineData("../other/image.png")]
    [InlineData("%2e%2e/other/image.png")]
    [InlineData("/image.png")]
    [InlineData("https://example.test/image.png")]
    [InlineData("image.svg")]
    [InlineData("image.png?x=1")]
    [InlineData("image.png#fragment")]
    [InlineData("data:image/svg+xml;base64,PHN2Zy8+")]
    [InlineData("data:image/png;base64,YmFk")]
    public async Task RejectsUnsupportedImagesAndPathsBeforeReadingFiles(string url)
    {
        var error = await Assert.ThrowsAsync<StatementImageException>(() => StatementDocument.EmbedImagesAsync(Source($"![A]({url})"),
            (_, _) => throw new InvalidOperationException("Must not read outside image files."), Token));
        Assert.Equal("Image", error.Diagnostic.Code);
        Assert.True(error.Diagnostic.Line > 1);
    }

    [Fact]
    public void ValidatesMimeDimensionsFileSizeAndEscapesDescriptionAndTitle()
    {
        Assert.False(StatementImage.TryRead("data:image/jpeg;base64," + PngBase64, out _, out _));
        Assert.Null(StatementImage.DataUrlFromFile("fake.jpg", Png));
        Assert.Null(StatementImage.DataUrlFromFile("image.png", new byte[StatementImage.MaxBytes + 1]));
        byte[] huge = Png;
        huge[16] = 1;
        Assert.Null(StatementImage.DataUrlFromFile("image.png", huge));
        Assert.Null(StatementImage.DataUrlFromFile("image.png", Png[..^1]));
        var document = StatementDocument.Parse(Source($"![A & \"quoted\"]({PngUrl} 'a\"b')"));
        Assert.True(document.IsValid);
        Assert.Contains("alt=\"A &amp; &quot;quoted&quot;\" title=\"a&quot;b\"", document.Html(StatementSection.Input));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothArchiveImportersEmbedLocalImagesAndReportMissingOrInvalidFiles(bool material)
    {
        foreach (byte[]? image in new byte[]?[] { Png, "invalid"u8.ToArray(), null })
        {
            var entries = new List<(string, byte[])>
            {
                ("contest/contest.json", "{\"id\":1}"u8.ToArray()),
                ("contest/problem01/problem.json", "{\"id\":2}"u8.ToArray()),
                ("contest/problem01/statement.md", Encoding.UTF8.GetBytes(Source("![A](image.png)")))
            };
            if (image is not null) entries.Add(("contest/problem01/image.png", image));
            using var stream = new MemoryStream(ProblemArchives.Zip([.. entries]));
            if (material)
            {
                var imported = Assert.Single(await MaterialArchive.ReadAsync(stream, new(), Token));
                if (image?.SequenceEqual(Png) == true) Assert.Contains(PngUrl, imported.Statements[2]);
                else Assert.NotNull(imported.Error);
            }
            else
            {
                var imported = Assert.Single((await ProblemArchive.ReadAsync(stream, new(), Token)).Problems);
                if (image?.SequenceEqual(Png) == true) Assert.Contains(PngUrl, imported.Statement!);
                else Assert.NotNull(imported.Error);
            }
        }
    }
}

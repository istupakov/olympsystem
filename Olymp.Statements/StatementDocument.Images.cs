using System.Security.Cryptography;
using System.Text;

using Markdig;
using Markdig.Extensions.SmartyPants;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Olymp.Statements;

public sealed class StatementImageException(int line) : Exception("Invalid statement image.")
{
    public StatementDiagnostic Diagnostic { get; } = new(line, "Image");
}

public sealed partial class StatementDocument
{
    private readonly Dictionary<string, StatementImage> _images = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, StatementImage> _imageHashes = [with(StringComparer.Ordinal)];
    public IReadOnlyCollection<StatementImage> Images => _imageHashes.Values;

    private bool AddImage(LinkInline link)
    {
        if (link.Url is not { } url || link.Descendants().Any(i => i is not LiteralInline and not LineBreakInline and not SmartyPant)) return false;
        if (_images.ContainsKey(url)) return true;
        if (!StatementImage.TryRead(url, out byte[] data, out string extension)) return false;
        string hash = Convert.ToHexString(SHA256.HashData(data));
        if (!_imageHashes.TryGetValue(hash, out var image))
        {
            image = new($"image{_imageHashes.Count + 1:D2}{extension}", data, url);
            _imageHashes.Add(hash, image);
        }
        _images.Add(url, image);
        return true;
    }

    public static async Task<string> EmbedImagesAsync(string source, Func<string, CancellationToken, Task<byte[]?>> readFile,
        CancellationToken token = default)
    {
        long sourceBytes = Encoding.UTF8.GetByteCount(source);
        if (sourceBytes > MaxSourceBytes) throw new StatementSizeException();
        var document = Markdown.Parse(source, Pipeline);
        var replacements = new Dictionary<SourceSpan, string>();
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var image in document.Descendants<LinkInline>().Where(i => i.IsImage))
        {
            token.ThrowIfCancellationRequested();
            string url = image.Url ?? "";
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (!StatementImage.TryRead(url, out _, out _)) throw new StatementImageException(image.Line + 1);
                continue;
            }
            if (!urls.TryGetValue(url, out string? embedded))
            {
                string path = Uri.UnescapeDataString(url);
                if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
                if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny([':', '\\', '?', '#']) >= 0
                    || path.Split('/').Any(p => string.IsNullOrWhiteSpace(p) || p is "." or "..")
                    || Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
                    throw new StatementImageException(image.Line + 1);
                byte[]? data = await readFile(path, token);
                embedded = (data is null ? null : StatementImage.DataUrlFromFile(path, data)) ?? throw new StatementImageException(image.Line + 1);
                urls.Add(url, embedded);
            }
            var span = image.Reference?.UrlSpan ?? image.UrlSpan;
            if (replacements.TryAdd(span, embedded))
            {
                bool brackets = source[span.Start] == '<' && source[span.End] == '>';
                sourceBytes += Encoding.UTF8.GetByteCount(embedded) + (brackets ? 2 : 0)
                    - Encoding.UTF8.GetByteCount(source.AsSpan(span.Start, span.Length));
                if (sourceBytes > MaxSourceBytes) throw new StatementSizeException();
            }
        }
        return ReplaceImageUrls(source, replacements);
    }

    public string MarkdownWithImageFiles()
    {
        var replacements = new Dictionary<SourceSpan, string>();
        foreach (var image in _document.Descendants<LinkInline>().Where(i => i.IsImage))
            if (image.Url is { } url && _images.TryGetValue(url, out var file))
                replacements[image.Reference?.UrlSpan ?? image.UrlSpan] = file.Filename;
        return ReplaceImageUrls(Source, replacements);
    }

    private static string ReplaceImageUrls(string source, Dictionary<SourceSpan, string> replacements)
    {
        var result = new StringBuilder(source);
        foreach (var (span, value) in replacements.OrderByDescending(r => r.Key.Start))
        {
            bool brackets = source[span.Start] == '<' && source[span.End] == '>';
            result.Remove(span.Start, span.Length).Insert(span.Start, brackets ? "<" + value + ">" : value);
        }
        return result.ToString();
    }

    private static string ImageDescription(LinkInline image) => string.Concat(image.Descendants().Select(i => i switch
    {
        LiteralInline literal => literal.Content.ToString(),
        SmartyPant quote => quote.ToString(),
        LineBreakInline => " ",
        _ => ""
    }));
}

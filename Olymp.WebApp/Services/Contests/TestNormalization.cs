using System.Text.Json;
using System.Text.Json.Serialization;

using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Contests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TestNormalizationOptions
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    public string? LineEndings { get; init; }
    public bool FinalNewline { get; init; }
    public bool TrimFinalEmptyLines { get; init; }
    public bool TrimTrailingSpaces { get; init; }
    public bool CollapseSpaces { get; init; }
    public bool RemoveTabs { get; init; }

    public void Validate()
    {
        if (LineEndings is not (null or "crlf" or "lf"))
            throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, "testNormalization.lineEndings"));
    }

    internal static TestNormalizationOptions? Read(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("testNormalization", out var value)) return null;
        var options = value.Deserialize<TestNormalizationOptions>(JsonOptions)
            ?? throw new InvalidDataException(string.Format(SiteResources.MaterialInvalidField, "testNormalization"));
        options.Validate();
        return options;
    }
}

[Flags]
public enum TestFormatIssue
{
    None = 0, LineEndings = 1, FinalNewline = 2, FinalEmptyLines = 4,
    TrailingSpaces = 8, MultipleSpaces = 16, Tabs = 32, UnusualBytes = 64
}

public static class TestNormalization
{
    public static byte[] Apply(byte[] source, TestNormalizationOptions options, ImportLineEndings defaultEndings = ImportLineEndings.Crlf)
    {
        options.Validate();
        var buffer = new byte[checked(source.Length + 1)];
        int length = 0;
        for (int i = 0; i < source.Length; i++)
        {
            byte value = source[i];
            if (value == '\t' && options.RemoveTabs) continue;
            if (value is (byte)'\r' or (byte)'\n')
            {
                if (options.TrimTrailingSpaces)
                    while (length > 0 && buffer[length - 1] == ' ') length--;
                buffer[length++] = (byte)'\n';
                if (value == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
            }
            else if (!(options.CollapseSpaces && value == ' ' && length > 0 && buffer[length - 1] == ' '))
                buffer[length++] = value;
        }
        if (options.TrimTrailingSpaces)
            while (length > 0 && buffer[length - 1] == ' ') length--;
        if (options.TrimFinalEmptyLines)
            while (length > 1 && buffer[length - 1] == '\n' && buffer[length - 2] == '\n') length--;
        if (options.FinalNewline && (length == 0 || buffer[length - 1] != '\n')) buffer[length++] = (byte)'\n';
        bool crlf = options.LineEndings == "crlf" || (options.LineEndings is null && defaultEndings == ImportLineEndings.Crlf);
        int breaks = crlf ? buffer.AsSpan(0, length).Count((byte)'\n') : 0;
        var result = new byte[checked(length + breaks)];
        int offset = 0;
        for (int i = 0; i < length; i++)
        {
            if (crlf && buffer[i] == '\n') result[offset++] = (byte)'\r';
            result[offset++] = buffer[i];
        }
        return result;
    }

    public static TestFormatIssue Inspect(byte[] source)
    {
        var issues = TestFormatIssue.None;
        if (source.Length == 0 || source[^1] is not ((byte)'\r' or (byte)'\n')) issues |= TestFormatIssue.FinalNewline;
        int finalBreaks = 0;
        for (int i = 0; i < source.Length; i++)
        {
            byte value = source[i];
            if (value == '\t') issues |= TestFormatIssue.Tabs;
            if (value is not (>= 0x20 and <= 0x7e) and not (13 or 10)) issues |= TestFormatIssue.UnusualBytes;
            if (value == ' ')
            {
                if (i > 0 && source[i - 1] == ' ') issues |= TestFormatIssue.MultipleSpaces;
                if (i + 1 == source.Length || source[i + 1] is 13 or 10) issues |= TestFormatIssue.TrailingSpaces;
            }
            if (value == '\r')
            {
                if (i + 1 == source.Length || source[i + 1] != '\n') issues |= TestFormatIssue.LineEndings;
                finalBreaks++;
            }
            else if (value == '\n')
            {
                if (i == 0 || source[i - 1] != '\r') { issues |= TestFormatIssue.LineEndings; finalBreaks++; }
            }
            else if (value is not (32 or 9)) finalBreaks = 0;
        }
        if (finalBreaks > 1) issues |= TestFormatIssue.FinalEmptyLines;
        return issues;
    }
}

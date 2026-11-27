using System.Buffers.Binary;

namespace Olymp.Statements;

public sealed record StatementImage(string Filename, byte[] Data, string DataUrl)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    private const long MaxPixels = 25_000_000;

    public static string? DataUrlFromFile(string path, byte[] data)
    {
        string? mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => null
        };
        return mime is not null && ValidData(data, mime) ? $"data:{mime};base64,{Convert.ToBase64String(data)}" : null;
    }

    public static bool TryRead(string? url, out byte[] data, out string extension)
    {
        data = [];
        extension = "";
        string mime;
        int offset;
        if (url?.StartsWith("data:image/png;base64,", StringComparison.Ordinal) == true)
            (mime, extension, offset) = ("image/png", ".png", 22);
        else if (url?.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) == true)
            (mime, extension, offset) = ("image/jpeg", ".jpg", 23);
        else return false;
        var encoded = url.AsSpan(offset);
        if (encoded.Length > ((MaxBytes + 2) / 3 * 4) || encoded.ContainsAny(" \r\n\t")) return false;
        try { data = Convert.FromBase64String(encoded.ToString()); }
        catch (FormatException) { return false; }
        return ValidData(data, mime);
    }

    private static bool ValidData(ReadOnlySpan<byte> data, string mime)
    {
        if (data.Length is 0 or > MaxBytes) return false;
        if (mime == "image/png")
        {
            if (data.Length < 33 || !data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                || !data.Slice(12, 4).SequenceEqual("IHDR"u8)
                || !ValidDimensions(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]))) return false;
            int position = 8;
            bool pixels = false;
            while (data.Length - position >= 12)
            {
                uint length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
                if (length > data.Length - position - 12) return false;
                if (Crc32(data.Slice(position + 4, (int)length + 4))
                    != BinaryPrimitives.ReadUInt32BigEndian(data[(position + (int)length + 8)..])) return false;
                var type = data.Slice(position + 4, 4);
                if (position == 8 && length != 13) return false;
                if (type.SequenceEqual("IDAT"u8)) pixels = true;
                position += (int)length + 12;
                if (type.SequenceEqual("IEND"u8)) return pixels && length == 0 && position == data.Length;
            }
            return false;
        }
        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8 || data[^2] != 0xff || data[^1] != 0xd9) return false;
        int index = 2;
        bool dimensions = false;
        while (data.Length - index >= 4)
        {
            if (data[index++] != 0xff) return false;
            while (index < data.Length && data[index] == 0xff) index++;
            if (index >= data.Length) return false;
            byte marker = data[index++];
            if (marker == 0xda) return dimensions;
            if (marker is 0xd8 or 0xd9 or 0x00) return false;
            if (data.Length - index < 2) return false;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[index..]);
            if (length < 2 || length > data.Length - index) return false;
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (length < 8 || !ValidDimensions(BinaryPrimitives.ReadUInt16BigEndian(data[(index + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(data[(index + 3)..]))) return false;
                dimensions = true;
            }
            index += length;
        }
        return false;
    }

    private static bool ValidDimensions(uint width, uint height) => width is > 0 and <= 10000
        && height is > 0 and <= 10000 && (long)width * height <= MaxPixels;

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        return ~crc;
    }
}

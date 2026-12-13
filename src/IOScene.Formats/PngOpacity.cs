using System.Buffers.Binary;
using System.IO.Compression;

namespace IOScene.Formats;

internal static class PngOpacity
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    private const uint Header = 0x49484452; // IHDR
    private const uint ImageData = 0x49444154; // IDAT
    private const uint Transparency = 0x74524e53; // tRNS
    private const uint End = 0x49454e44; // IEND
    private const int ChunkOverhead = 12;
    private const int HeaderLength = 13;
    // Bound the decompression needed to check or normalize a texture.
    private const int MaxPixelBytes = 256 * 1024 * 1024;
    private static readonly uint[] CrcTable = CreateCrcTable();

    public static byte[]? MakeOpaque(byte[] png) => CheckOrMakeOpaque(png, rewrite: true);

    public static bool IsOpaque(byte[] png) => CheckOrMakeOpaque(png, rewrite: false) is not null;

    private static byte[]? CheckOrMakeOpaque(byte[] png, bool rewrite)
    {
        if (!png.AsSpan().StartsWith(Signature) || png.Length < 8 + ChunkOverhead + HeaderLength ||
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8)) != HeaderLength ||
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(12)) != Header)
            return null;

        int colorType = png[25];
        if (colorType is not (0 or 2 or 3 or 4 or 6)) return null;
        bool hasAlpha = colorType is 4 or 6;
        using var compressed = hasAlpha ? new MemoryStream() : null;
        int dataStart = -1, dataEnd = -1, transparencyStart = -1, transparencySize = 0;
        int start = 8 + ChunkOverhead + HeaderLength;
        while (png.Length - start >= ChunkOverhead)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(start));
            if (length < 0 || length > png.Length - start - ChunkOverhead) return null;

            uint type = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(start + 4));
            int next = start + ChunkOverhead + length;
            if (type == ImageData)
            {
                if (dataStart < 0) dataStart = start;
                else if (start != dataEnd) return null;
                dataEnd = next;
                compressed?.Write(png.AsSpan(start + 8, length));
            }
            else if (type == Transparency)
            {
                if (!rewrite || hasAlpha || transparencyStart >= 0 || dataStart >= 0) return null;
                transparencyStart = start;
                transparencySize = next - start;
            }
            else if (type == End)
            {
                if (length != 0 || dataStart < 0 || next != png.Length) return null;
                if (compressed is not null)
                    return CheckAlphaSamples(png, colorType, compressed, dataStart, dataEnd, rewrite);
                if (transparencyStart < 0) return png;

                var opaque = new byte[png.Length - transparencySize];
                png.AsSpan(0, transparencyStart).CopyTo(opaque);
                png.AsSpan(transparencyStart + transparencySize).CopyTo(opaque.AsSpan(transparencyStart));
                return opaque;
            }
            start = next;
        }
        return null;
    }

    private static byte[]? CheckAlphaSamples(byte[] png, int colorType, MemoryStream compressed,
        int dataStart, int dataEnd, bool rewrite)
    {
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        int bitDepth = png[24];
        int interlace = png[28];
        int sampleBytes = bitDepth / 8;
        int pixelBytes = sampleBytes * (colorType == 4 ? 2 : 4);
        if (width <= 0 || height <= 0 || bitDepth is not (8 or 16) || png[26] != 0 || png[27] != 0 ||
            interlace is not (0 or 1) || (long)width * height > MaxPixelBytes / pixelBytes)
            return null;

        compressed.Position = 0;
        using var decoded = new ZLibStream(compressed, CompressionMode.Decompress);
        using var updated = rewrite ? new MemoryStream() : null;
        var rowBuffer = new byte[1 + width * pixelBytes];
        bool changed = false;
        // Adam7 pass starts and steps in (X, Y) order. The filter resets at each pass.
        ReadOnlySpan<(int X, int Y, int StepX, int StepY)> passes = interlace == 0
            ? [(0, 0, 1, 1)]
            : [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
        try
        {
            using (var encoded = updated is null ? null :
                new ZLibStream(updated, CompressionLevel.Fastest, leaveOpen: true))
            {
                foreach (var (x, y, stepX, stepY) in passes)
                {
                    if (x >= width || y >= height) continue;
                    int columns = (width - x - 1) / stepX + 1;
                    var row = rowBuffer.AsSpan(0, 1 + columns * pixelBytes);
                    for (int j = y; j < height; j += stepY)
                    {
                        decoded.ReadExactly(row);
                        int filter = row[0];
                        if (filter > 4) return null;
                        int above = j == y ? 0 : 255;
                        int left = 0;
                        for (int i = pixelBytes - sampleBytes + 1; i < row.Length; i += pixelBytes)
                        {
                            // PNG predicts each channel independently. Using opaque neighbours lets
                            // us check or replace alpha without decoding the filtered color bytes.
                            int prediction = filter switch
                            {
                                1 => left,
                                2 => above,
                                3 => (left + above) / 2,
                                4 => Math.Max(left, above),
                                _ => 0,
                            };
                            byte alpha = (byte)(255 - prediction);
                            for (int b = 0; b < sampleBytes; b++)
                            {
                                if (row[i + b] == alpha) continue;
                                if (!rewrite) return null;
                                changed = true;
                                row[i + b] = alpha;
                            }
                            left = 255;
                        }
                        encoded?.Write(row);
                    }
                }
                if (decoded.ReadByte() != -1) return null;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            // Malformed image data cannot contribute a texture.
            return null;
        }

        if (updated is null || !changed) return png;
        int length = checked((int)updated.Length);
        var output = new byte[checked(dataStart + ChunkOverhead + length + (png.Length - dataEnd))];
        png.AsSpan(0, dataStart).CopyTo(output);
        Span<byte> chunk = output.AsSpan(dataStart, length + ChunkOverhead);
        BinaryPrimitives.WriteInt32BigEndian(chunk, length);
        BinaryPrimitives.WriteUInt32BigEndian(chunk[4..], ImageData);
        updated.GetBuffer().AsSpan(0, length).CopyTo(chunk[8..]);
        uint crc = uint.MaxValue;
        foreach (byte value in chunk.Slice(4, length + 4))
            crc = (crc >> 8) ^ CrcTable[(crc ^ value) & 0xff];
        BinaryPrimitives.WriteUInt32BigEndian(chunk[^4..], ~crc);
        png.AsSpan(dataEnd).CopyTo(output.AsSpan(dataStart + chunk.Length));
        return output;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320);
            table[i] = crc;
        }
        return table;
    }
}

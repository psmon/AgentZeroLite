using System.Buffers.Binary;
using System.IO.Compression;

namespace AgentOne.Tools.Browser;

/// <summary>
/// A PNG decoded to RGBA, eight bits a channel — enough for a browser's screenshot (8-bit truecolour, with or
/// without alpha; grey and palette read too). Interlaced and 16-bit files are refused: a screenshot is neither.
/// No imaging package: one more native or reflection-bound dependency is what Native AOT is kept clear of.
/// </summary>
public sealed class PngImage
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>Width × Height × 4 bytes, rows top to bottom, R G B A.</summary>
    public byte[] Rgba { get; }

    public PngImage(int width, int height, byte[] rgba)
    {
        if (rgba.Length != width * height * 4) throw new ArgumentException("rgba must hold width × height × 4 bytes");
        (Width, Height, Rgba) = (width, height, rgba);
    }

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Null when the bytes are not a PNG this reader takes; <paramref name="why"/> says which.</summary>
    public static PngImage? TryDecode(ReadOnlySpan<byte> png, out string why)
    {
        why = "";
        if (png.Length < 33 || !png[..8].SequenceEqual(Signature)) { why = "not a PNG file"; return null; }

        int width = 0, height = 0, depth = 0, colour = 0, interlace = 0;
        byte[]? palette = null, transparency = null;
        using var data = new MemoryStream();

        for (var at = 8; at + 12 <= png.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png[at..]);
            var type = png.Slice(at + 4, 4);
            if (length < 0 || at + 12 + length > png.Length) { why = "a chunk runs past the end of the file"; return null; }
            var body = png.Slice(at + 8, length);

            if (type.SequenceEqual("IHDR"u8))
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(body);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                (depth, colour, interlace) = (body[8], body[9], body[12]);
            }
            else if (type.SequenceEqual("PLTE"u8)) palette = body.ToArray();
            else if (type.SequenceEqual("tRNS"u8)) transparency = body.ToArray();
            else if (type.SequenceEqual("IDAT"u8)) data.Write(body);
            else if (type.SequenceEqual("IEND"u8)) break;

            at += 12 + length;
        }

        if (width <= 0 || height <= 0 || (long)width * height > 64_000_000) { why = $"unusable size {width}×{height}"; return null; }
        if (depth != 8) { why = $"{depth}-bit channels (only 8-bit is read)"; return null; }
        if (interlace != 0) { why = "interlaced"; return null; }
        var channels = colour switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || (colour == 3 && palette is null)) { why = $"colour type {colour}"; return null; }

        var stride = width * channels;
        var raw = new byte[(stride + 1) * height];
        try
        {
            data.Position = 0;
            using var inflate = new ZLibStream(data, CompressionMode.Decompress);
            inflate.ReadExactly(raw);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { why = "pixel data does not decompress"; return null; }

        var rgba = new byte[width * height * 4];
        var previous = new byte[stride];
        var line = new byte[stride];

        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (stride + 1)];
            raw.AsSpan(y * (stride + 1) + 1, stride).CopyTo(line);
            for (var i = 0; i < stride; i++)
            {
                int left = i >= channels ? line[i - channels] : 0, up = previous[i], upLeft = i >= channels ? previous[i - channels] : 0;
                line[i] = (byte)(line[i] + filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => 0
                });
            }

            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                var s = x * channels;
                switch (colour)
                {
                    case 0: rgba[o] = rgba[o + 1] = rgba[o + 2] = line[s]; rgba[o + 3] = 255; break;
                    case 2: rgba[o] = line[s]; rgba[o + 1] = line[s + 1]; rgba[o + 2] = line[s + 2]; rgba[o + 3] = 255; break;
                    case 3:
                        var p = line[s] * 3;
                        if (p + 2 < palette!.Length) { rgba[o] = palette[p]; rgba[o + 1] = palette[p + 1]; rgba[o + 2] = palette[p + 2]; }
                        rgba[o + 3] = transparency is not null && line[s] < transparency.Length ? transparency[line[s]] : (byte)255;
                        break;
                    case 4: rgba[o] = rgba[o + 1] = rgba[o + 2] = line[s]; rgba[o + 3] = line[s + 1]; break;
                    default: rgba[o] = line[s]; rgba[o + 1] = line[s + 1]; rgba[o + 2] = line[s + 2]; rgba[o + 3] = line[s + 3]; break;
                }
            }

            (previous, line) = (line, previous);
        }

        return new PngImage(width, height, rgba);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>An 8-bit RGBA PNG of this image (filter 0) — for tests, and for nothing else.</summary>
    public byte[] Encode()
    {
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            for (var y = 0; y < Height; y++)
            {
                deflate.WriteByte(0);
                deflate.Write(Rgba, y * Width * 4, Width * 4);
            }

        using var file = new MemoryStream();
        file.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)Width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)Height);
        (header[8], header[9]) = (8, 6);
        Chunk(file, "IHDR"u8, header);
        Chunk(file, "IDAT"u8, packed.ToArray());
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> body)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)body.Length);
        file.Write(number);
        file.Write(type);
        file.Write(body);
        var crc = Crc(body, Crc(type, 0xFFFFFFFF)) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        file.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes, uint crc)
    {
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc;
    }
}

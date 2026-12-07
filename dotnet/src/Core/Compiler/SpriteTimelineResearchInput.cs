// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

public static class SpriteTimelineResearchInput
{
    public const int AtlasXmlByteLimit = 4 * 1024 * 1024;
    public const int PngByteLimit = 128 * 1024 * 1024;
    public const int ProjectByteLimit = 32 * 1024 * 1024;

    public static byte[] ReadBoundedFile(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Need(stream.Length >= 0 && stream.Length <= limit, "Input exceeds byte budget: " + Path.GetFileName(path));
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        Need(stream.ReadByte() == -1, "Input changed while reading.");
        return bytes;
    }

    public static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    private static void Need(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    public static (TextureAtlas Atlas, int Width, int Height) ReadAtlas(byte[] xml, byte[] png, string pngName)
    {
        Need(xml.Length <= AtlasXmlByteLimit, "Atlas XML exceeds byte budget.");
        Need(png.Length <= PngByteLimit, "PNG exceeds byte budget.");
        Need(png.Length >= 33 && png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) == 13 &&
            png.AsSpan(12, 4).SequenceEqual("IHDR"u8), "invalid PNG header");
        int w = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)));
        int h = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)));
        ValidateRgbaPng(png, w, h);
        var root = XDocument.Parse("<Atlas>" + new UTF8Encoding(false, true).GetString(xml) + "</Atlas>").Root!;
        Need(root.Elements("Texture").Count() == 1 && root.Elements("Images").Count() == 1,
            "Expected exactly one Texture and Images element.");
        var texture = root.Element("Texture")!;
        Need((string?)texture.Attribute("name") == pngName && (int?)texture.Attribute("w") == w &&
            (int?)texture.Attribute("h") == h, "atlas PNG/XML identity or dimensions");
        var imageElements = root.Element("Images")!.Elements("Image").Take(4097).ToArray();
        Need(imageElements.Length is > 0 and <= 4096, "Atlas frame count budget.");
        var frames = imageElements.Select((x, i) =>
            new AtlasFrame(i, (string)x.Attribute("name")!, (int)x.Attribute("x")!, (int)x.Attribute("y")!,
                (int)x.Attribute("w")!, (int)x.Attribute("h")!, (float)x.Attribute("refx")!,
                (float)x.Attribute("refy")!, new Dictionary<string, string>().ToFrozenDictionary())).ToImmutableArray();
        Need(frames.Length is > 0 and <= 4096 && frames.All(f =>
            f.Name.EndsWith(".png", StringComparison.Ordinal) && f.Name.Length > 4 &&
            f.X >= 0 && f.Y >= 0 && f.Width > 0 && f.Height > 0 &&
            (long)f.X + f.Width <= w && (long)f.Y + f.Height <= h &&
            f.ReferenceX == 0 && f.ReferenceY == 0), "Atlas frame bounds, name or unsupported pivot.");
        Need(frames.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() == frames.Length,
            "Duplicate atlas sprite name.");
        return (new TextureAtlas("<external-xml>", pngName, "<external-png>", frames), w, h);
    }

    // Validation checks chunk identity and scanline shape; the atlas authoring path also reconstructs raw RGBA samples.
    public static SpritePixelBuffer DecodeSprite(string name, byte[] png, bool individual = false)
    {
        Need(png.Length <= PngByteLimit, "PNG exceeds byte budget.");
        Need(png.Length >= 33 && png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) == 13 &&
            png.AsSpan(12, 4).SequenceEqual("IHDR"u8), "invalid PNG header");
        int w = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)));
        int h = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)));
        Need(!individual || (w <= 4096 && h <= 4096), "Sprite dimension budget");
        return new(name, w, h, ValidateRgbaPng(png, w, h, true)!);
    }

    private static byte[]? ValidateRgbaPng(byte[] png, int w, int h, bool reconstruct = false)
    {
        Need(w is > 0 and <= 16384 && h is > 0 and <= 16384 && (long)w * h <= 64_000_000,
            "PNG dimension budget");
        Need(png.AsSpan(24, 5).SequenceEqual(new byte[] { 8, 6, 0, 0, 0 }), "only noninterlaced RGBA8 PNG is qualified");
        using var compressed = new MemoryStream();
        int offset = 8;
        bool haveIdat = false, endedIdat = false, ended = false;
        while (offset < png.Length)
        {
            Need(png.Length - offset >= 12, "truncated PNG chunk");
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4)));
            Need(size <= png.Length - offset - 12, "truncated PNG payload");
            var type = png.AsSpan(offset + 4, 4);
            var data = png.AsSpan(offset + 8, size);
            uint crc = 0xffffffff;
            foreach (byte b in png.AsSpan(offset + 4, size + 4))
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            Need(~crc == BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + size + 8, 4)), "PNG chunk CRC");
            if (type.SequenceEqual("IHDR"u8))
                Need(offset == 8 && size == 13, "duplicate or invalid IHDR");
            else if (type.SequenceEqual("IDAT"u8))
            {
                Need(!endedIdat, "nonconsecutive IDAT");
                haveIdat = true;
                compressed.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                Need(size == 0 && haveIdat && offset + 12 == png.Length, "invalid IEND");
                ended = true;
            }
            else
            {
                Need(!type.SequenceEqual("acTL"u8) && !type.SequenceEqual("fcTL"u8) &&
                    !type.SequenceEqual("fdAT"u8), "Animated PNG is not a static sprite.");
                Need((type[0] & 32) != 0 || type.SequenceEqual("PLTE"u8), "unknown critical PNG chunk");
                if (haveIdat) endedIdat = true;
            }
            offset += size + 12;
        }
        Need(ended && haveIdat, "missing IDAT/IEND");
        Need(compressed.Length >= 6, "Truncated zlib stream.");
        var compressedBytes = compressed.GetBuffer();
        int cmf = compressedBytes[0], flg = compressedBytes[1];
        Need((cmf & 15) == 8 && (cmf >> 4) <= 7 && ((cmf << 8) + flg) % 31 == 0 &&
            (flg & 32) == 0, "Invalid PNG zlib header.");
        uint expectedAdler = BinaryPrimitives.ReadUInt32BigEndian(compressedBytes.AsSpan((int)compressed.Length - 4, 4));
        uint adlerA = 1, adlerB = 0;
        compressed.Position = 0;
        using var decoder = new ZLibStream(compressed, CompressionMode.Decompress);
        byte[] row = new byte[checked(1 + w * 4)];
        byte[]? pixels = reconstruct ? new byte[checked(w * h * 4)] : null;
        byte[]? previous = reconstruct ? new byte[w * 4] : null;
        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
        for (int y = 0; y < h; y++)
        {
            decoder.ReadExactly(row);
            foreach (byte value in row)
            {
                adlerA = (adlerA + value) % 65521;
                adlerB = (adlerB + adlerA) % 65521;
            }
            Need(row[0] <= 4, "invalid PNG scanline filter");
            if (pixels is not null && previous is not null)
            {
                for (int i = 0; i < w * 4; i++)
                {
                    int a = i >= 4 ? row[i - 3] : 0, b = previous[i], c = i >= 4 ? previous[i - 4] : 0;
                    int predictor = row[0] switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) };
                    row[i + 1] = unchecked((byte)(row[i + 1] + predictor));
                }
                row.AsSpan(1).CopyTo(previous);
                for (int x = 0; x < w; x++)
                {
                    int src = 1 + x * 4, dst = (y * w + x) * 4;
                    pixels[dst] = row[src + 2]; pixels[dst + 1] = row[src + 1];
                    pixels[dst + 2] = row[src]; pixels[dst + 3] = row[src + 3];
                }
            }
        }
        Need(decoder.ReadByte() == -1, "PNG scanline overflow");
        Need(((adlerB << 16) | adlerA) == expectedAdler, "PNG zlib checksum or trailer mismatch.");
        return pixels;
    }

    private static void Fields(JsonElement e, params string[] fields)
    {
        Need(e.ValueKind == JsonValueKind.Object, "object expected");
        var names = e.EnumerateObject().Select(p => p.Name).ToArray();
        Need(names.Length == fields.Length && names.Distinct(StringComparer.Ordinal).Count() == names.Length &&
            names.ToHashSet(StringComparer.Ordinal).SetEquals(fields), "unexpected, missing or duplicate field");
    }

    public static ResearchSpriteTimeline ReadPlan(byte[] json, byte[] xml, byte[] png, string pngName)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Fields(root, "schema", "donorSha256", "atlasXmlSha256", "atlasPngSha256", "actions");
        Need(root.GetProperty("schema").GetString() == "WC4SpriteTimelineResearch/v1", "plan schema");
        Need(root.GetProperty("donorSha256").GetString() == DonorBackedSpriteTimelineResearchCompiler.DonorSha256 &&
            root.GetProperty("atlasXmlSha256").GetString() == Hash(xml) &&
            root.GetProperty("atlasPngSha256").GetString() == Hash(png), "input hash mismatch");
        var (atlas, w, h) = ReadAtlas(xml, png, pngName);
        var actions = new List<ResearchSpriteAction>();
        foreach (var a in root.GetProperty("actions").EnumerateArray())
        {
            Fields(a, "name", "rootDonorIndex", "frames");
            var frames = new List<IReadOnlyList<ResearchSpriteDraw>>();
            foreach (var f in a.GetProperty("frames").EnumerateArray())
            {
                var draws = new List<ResearchSpriteDraw>();
                foreach (var d in f.EnumerateArray())
                {
                    Fields(d, "sprite", "affine", "colour");
                    float[] v = d.GetProperty("affine").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    Need(v.Length == 6, "affine arity");
                    draws.Add(new(d.GetProperty("sprite").GetString()!, new(v[0], v[1], v[2], v[3], v[4], v[5]),
                        PackedColour.FromRaw(d.GetProperty("colour").GetUInt32())));
                }
                frames.Add(draws);
            }
            actions.Add(new(a.GetProperty("name").GetString()!, a.GetProperty("rootDonorIndex").GetInt32(), frames));
        }
        return new(atlas, w, h, actions);
    }

}

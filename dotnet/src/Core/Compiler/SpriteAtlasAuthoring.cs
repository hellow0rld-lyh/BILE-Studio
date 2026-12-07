// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Non-destructive authoring atlas generation; no native BILE structure is modified.</summary>
public static class SpriteAtlasAuthoring
{
    private static void Need(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }

    private static byte[] Read(string path)
    {
        return SpriteTimelineResearchInput.ReadBoundedFile(path,
            Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)
                ? SpriteTimelineResearchInput.AtlasXmlByteLimit : SpriteTimelineResearchInput.PngByteLimit);
    }

    internal static byte[] Encode(PackedSpriteAtlas atlas)
    {
        using var result = new MemoryStream();
        result.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string type, byte[] data)
        {
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(n, (uint)data.Length);
            result.Write(n);
            byte[] tag = Encoding.ASCII.GetBytes(type);
            result.Write(tag); result.Write(data);
            uint crc = 0xffffffff;
            void Add(ReadOnlySpan<byte> values)
            {
                foreach (byte b in values)
                {
                    crc ^= b;
                    for (int bit = 0; bit < 8; bit++)
                        crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
                }
            }
            Add(tag); Add(data);
            BinaryPrimitives.WriteUInt32BigEndian(n, ~crc); result.Write(n);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)atlas.Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)atlas.Height);
        header[8] = 8; header[9] = 6;
        Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[checked(1 + atlas.Width * 4)];
            for (int y = 0; y < atlas.Height; y++)
            {
                for (int x = 0; x < atlas.Width; x++)
                {
                    int src = (y * atlas.Width + x) * 4, dst = 1 + x * 4;
                    row[dst] = atlas.Bgra32[src + 2]; row[dst + 1] = atlas.Bgra32[src + 1];
                    row[dst + 2] = atlas.Bgra32[src]; row[dst + 3] = atlas.Bgra32[src + 3];
                }
                z.Write(row);
            }
        }
        Chunk("IDAT", compressed.ToArray()); Chunk("IEND", []);
        return result.ToArray();
    }

    public static string CreateOrRepack(SpriteTimelineAuthoringProject? source, IReadOnlyList<string> inputs, bool replace, string newDirectory)
    {
        Need(inputs.Count is > 0 and <= 256, "Choose 1–256 PNGs.");
        string target = Path.GetFullPath(newDirectory);
        Need(!Directory.Exists(target) && !File.Exists(target), "Choose a new atlas project directory.");
        string parent = Path.GetDirectoryName(target) ?? throw new InvalidDataException("Invalid output directory.");
        Need(Directory.Exists(parent), "Output parent must exist.");
        var project = source is null ? new SpriteTimelineAuthoringProject { Actions = [] } :
            SpriteTimelineAuthoringProject.Deserialize(source.Serialize());
        var sprites = new Dictionary<string, SpritePixelBuffer>(StringComparer.Ordinal);
        var checks = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        byte[] Capture(string path)
        {
            path = Path.GetFullPath(path);
            byte[] bytes = Read(path);
            string hash = SpriteTimelineResearchInput.Hash(bytes);
            if (checks.TryGetValue(path, out var previous)) Need(hash == previous, "Source changed.");
            checks[path] = hash;
            return bytes;
        }
        long pixels = 0;
        void Put(SpritePixelBuffer sprite, bool allowReplace)
        {
            if (sprites.TryGetValue(sprite.Name, out var old))
            {
                Need(allowReplace, "Sprite already exists: " + sprite.Name);
                pixels -= (long)old.Width * old.Height;
            }
            pixels += (long)sprite.Width * sprite.Height;
            Need(sprite.Width <= 4096 && sprite.Height <= 4096 && pixels <= 32_000_000 && (sprites.Count < 4096 || old is not null),
                "Sprite budget exceeded.");
            sprites[sprite.Name] = sprite;
        }
        if (source is not null)
        {
            byte[] xml = Capture(project.AtlasXml), png = Capture(project.AtlasPng);
            Need(SpriteTimelineResearchInput.Hash(xml) == project.AtlasXmlSha256 &&
                SpriteTimelineResearchInput.Hash(png) == project.AtlasPngSha256, "Atlas source changed.");
            var (oldAtlas, w, h) = SpriteTimelineResearchInput.ReadAtlas(xml, png, Path.GetFileName(project.AtlasPng));
            project.Validate(oldAtlas);
            var sheet = SpriteTimelineResearchInput.DecodeSprite("sheet", png);
            Need(sheet.Width == w && sheet.Height == h, "Atlas dimensions changed.");
            foreach (var f in oldAtlas.Frames)
            {
                Need(f.Width <= 4096 && f.Height <= 4096 && pixels + (long)f.Width * f.Height <= 32_000_000, "Existing sprite budget exceeded.");
                byte[] crop = new byte[checked(f.Width * f.Height * 4)];
                for (int y = 0; y < f.Height; y++)
                    Buffer.BlockCopy(sheet.Bgra32, ((f.Y + y) * w + f.X) * 4, crop, y * f.Width * 4, f.Width * 4);
                Put(new(f.Name[..^4], f.Width, f.Height, crop), false);
            }
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string input in inputs)
        {
            Need(Path.GetExtension(input).Equals(".png", StringComparison.OrdinalIgnoreCase), "Only PNG sprite input.");
            string name = Path.GetFileNameWithoutExtension(input);
            Need(names.Add(name), "Duplicate input name: " + name);
            var data = Capture(input);
            var sprite = SpriteTimelineResearchInput.DecodeSprite(name, data, individual: true);
            Put(sprite, replace);
        }
        var packed = SpriteAtlasPackingCore.Pack(sprites.Values.ToArray());
        byte[] pngOut = Encode(packed), xmlOut = packed.CreateXml("atlas.png");
        Need(pngOut.Length <= 128 * 1024 * 1024 && xmlOut.Length <= 4 * 1024 * 1024, "Portable atlas output budget exceeded.");
        var (atlas, width, height) = SpriteTimelineResearchInput.ReadAtlas(xmlOut, pngOut, "atlas.png");
        var decoded = SpriteTimelineResearchInput.DecodeSprite("sheet", pngOut);
        Need(decoded.Bgra32.AsSpan().SequenceEqual(packed.Bgra32), "Generated pixel readback mismatch.");
        if (source is null) SpriteEditCommands.AddAction(project, atlas);
        project.AtlasXmlSha256 = SpriteTimelineResearchInput.Hash(xmlOut);
        project.AtlasPngSha256 = SpriteTimelineResearchInput.Hash(pngOut);
        _ = project.CompilePlan(atlas, width, height);
        foreach (var c in checks) Need(SpriteTimelineResearchInput.Hash(Read(c.Key)) == c.Value, "Input changed during packing.");
        string staging = Path.Combine(parent, ".atlas-" + Guid.NewGuid().ToString("N"));
        Need(!Directory.Exists(staging) && !File.Exists(staging), "Staging collision.");
        Directory.CreateDirectory(staging);
        void Write(string name, byte[] data)
        {
            string path = Path.Combine(staging, name);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(data); stream.Flush(true); }
            Need(data.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "Atlas output readback failed.");
        }
        try
        {
            Write("atlas.png", pngOut); Write("atlas.xml", xmlOut);
            project.AtlasXml = Path.Combine(target, "atlas.xml");
            project.AtlasPng = Path.Combine(target, "atlas.png");
            Write("project.wc4anim.json", Encoding.UTF8.GetBytes(project.Serialize() + "\n"));
            Directory.Move(staging, target);
            return Path.Combine(target, "project.wc4anim.json");
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}

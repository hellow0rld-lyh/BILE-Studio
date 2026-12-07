// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using WC4.AnimationStudio.Compiler;

namespace WC4.AnimationStudio.Editor;

internal static class SpriteAtlasPacker
{
    private sealed record Sprite(string Name, int Width, int Height, byte[] Pixels, string? Path, string? Sha);

    internal static void Pack(string[] inputs, string pngPath, string xmlPath, IReadOnlyDictionary<string, BitmapSource>? existing = null, bool replace = false)
    {
        static void Need(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
        Need(inputs.Length is > 0 and <= 4096, "Select 1–4096 sprites.");
        Need(!File.Exists(pngPath) && !File.Exists(xmlPath) && !Directory.Exists(pngPath) && !Directory.Exists(xmlPath), "Atlas targets must be new files.");
        var byName = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        long totalPixels = 0;
        void Add(string name, BitmapSource source, string? path, string? sha, bool allowReplace)
        {
            Need(!string.IsNullOrWhiteSpace(name) && name.IndexOf('\0') < 0, "Invalid sprite name.");
            if (byName.TryGetValue(name, out var old))
            {
                Need(allowReplace, "Duplicate sprite name: " + name);
                totalPixels -= (long)old.Width * old.Height;
            }
            var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
            totalPixels += (long)w * h;
            Need(w is > 0 and <= 4096 && h is > 0 and <= 4096 && totalPixels <= 32_000_000, "Sprite dimensions or total pixel budget exceeded.");
            byte[] pixels = new byte[checked(w * h * 4)]; bitmap.CopyPixels(pixels, w * 4, 0);
            byName[name] = new(name, w, h, pixels, path, sha);
        }
        if (existing is not null)
            foreach (var entry in existing) Add(entry.Key, entry.Value, null, null, false);
        var inputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in inputs.OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            Need(inputNames.Add(name), "Duplicate input sprite name: " + name);
            byte[] bytes = SpriteTimelineResearchInput.ReadBoundedFile(path, SpriteTimelineResearchInput.PngByteLimit);
            Need(bytes.Length >= 33 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8, 4)) == 13 &&
                bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8), "Invalid PNG header.");
            uint w = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)),
                h = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4));
            Need(w is > 0 and <= 4096 && h is > 0 and <= 4096, "Sprite dimension budget exceeded.");
            BitmapSource source;
            if (bytes.AsSpan(24, 5).SequenceEqual(new byte[] { 8, 6, 0, 0, 0 }))
            {
                var decoded = SpriteTimelineResearchInput.DecodeSprite(name, bytes, individual: true);
                source = BitmapSource.Create(decoded.Width, decoded.Height, 96, 96, PixelFormats.Bgra32,
                    null, decoded.Bgra32, checked(decoded.Width * 4));
            }
            else
            {
                // Preserve the existing WPF conversion path for other PNG formats.
                // It is not the core's qualified RGBA8 input path.
                using var stream = new MemoryStream(bytes);
                var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Need(decoder.Frames.Count == 1, "Expected one static PNG frame.");
                source = decoder.Frames[0];
            }
            Add(name, source, path, SpriteTimelineResearchInput.Hash(bytes), replace);
        }
        var sprites = byName.Values.ToList();
        Need(sprites.Count is > 0 and <= 4096, "Total sprite count exceeded.");
        var packed = SpriteAtlasPackingCore.Pack(sprites.Select(s => new SpritePixelBuffer(s.Name, s.Width, s.Height, s.Pixels)).ToArray());
        int atlasW = packed.Width, atlasH = packed.Height;
        byte[] target = packed.Bgra32;
        var sheet = BitmapSource.Create(atlasW, atlasH, 96, 96, PixelFormats.Bgra32, null, target, atlasW * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(sheet));
        using var output = new MemoryStream(); encoder.Save(output); byte[] png = output.ToArray();
        byte[] xml = packed.CreateXml(Path.GetFileName(pngPath));
        _ = SpriteTimelineResearchInput.ReadAtlas(xml, png, Path.GetFileName(pngPath));
        foreach (var s in sprites.Where(s => s.Path is not null)) Need(SpriteTimelineResearchInput.Hash(SpriteTimelineResearchInput.ReadBoundedFile(s.Path!, SpriteTimelineResearchInput.PngByteLimit)) == s.Sha, "Sprite source changed: " + s.Name);
        string t1 = pngPath + "." + Guid.NewGuid().ToString("N") + ".tmp", t2 = xmlPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool publishedPng = false, created1 = false, created2 = false;
        void Write(string path, byte[] data, ref bool created)
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            file.Write(data); file.Flush(true);
        }
        try
        {
            Write(t1, png, ref created1); Write(t2, xml, ref created2);
            Need(png.AsSpan().SequenceEqual(File.ReadAllBytes(t1)) && xml.AsSpan().SequenceEqual(File.ReadAllBytes(t2)), "Atlas readback failed.");
            File.Move(t1, pngPath, false); publishedPng = true; File.Move(t2, xmlPath, false);
        }
        catch
        {
            if (publishedPng && File.Exists(pngPath) && png.AsSpan().SequenceEqual(File.ReadAllBytes(pngPath))) File.Delete(pngPath);
            throw;
        }
        finally
        {
            if (created1 && File.Exists(t1)) File.Delete(t1);
            if (created2 && File.Exists(t2)) File.Delete(t2);
        }
    }
}

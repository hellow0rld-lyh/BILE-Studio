// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using System.Xml.Linq;

namespace WC4.AnimationStudio.Compiler;

public sealed record SpritePixelBuffer(string Name, int Width, int Height, byte[] Bgra32);
public sealed record PackedSpriteRect(string Name, int X, int Y, int Width, int Height);
public sealed record PackedSpriteAtlas(int Width, int Height, byte[] Bgra32, IReadOnlyList<PackedSpriteRect> Rectangles)
{
    public byte[] CreateXml(string pngName)
    {
        if (string.IsNullOrWhiteSpace(pngName) || Path.GetFileName(pngName) != pngName)
            throw new InvalidDataException("Invalid atlas PNG name.");
        var texture = new XElement("Texture", new XAttribute("name", pngName),
            new XAttribute("w", Width), new XAttribute("h", Height));
        var images = new XElement("Images", Rectangles.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p =>
            new XElement("Image", new XAttribute("name", p.Name + ".png"), new XAttribute("x", p.X),
                new XAttribute("y", p.Y), new XAttribute("w", p.Width), new XAttribute("h", p.Height),
                new XAttribute("refx", 0), new XAttribute("refy", 0))));
        return Encoding.UTF8.GetBytes(texture + "\n" + images + "\n");
    }
}

/// <summary>Deterministic, platform-neutral packing. Pixel decode and PNG encode belong to adapters.</summary>
public static class SpriteAtlasPackingCore
{
    public static PackedSpriteAtlas Pack(IReadOnlyList<SpritePixelBuffer> sprites)
    {
        static void Need(bool ok, string reason) { if (!ok) throw new InvalidDataException(reason); }
        Need(sprites.Count is > 0 and <= 4096, "Invalid sprite count.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        long totalPixels = 0;
        foreach (var s in sprites)
        {
            Need(!string.IsNullOrWhiteSpace(s.Name) && s.Name.IndexOf('\0') < 0 && names.Add(s.Name), "Invalid or duplicate sprite name.");
            Need(s.Width is > 0 and <= 4096 && s.Height is > 0 and <= 4096 &&
                s.Bgra32.LongLength == (long)s.Width * s.Height * 4, "Invalid pixel buffer.");
            totalPixels += (long)s.Width * s.Height;
            Need(totalPixels <= 32_000_000, "Sprite pixel budget exceeded.");
        }
        int atlasW = 64;
        while (atlasW < sprites.Max(s => s.Width + 2) || (long)atlasW * atlasW < totalPixels)
            atlasW = checked(atlasW * 2);
        var placements = new List<(SpritePixelBuffer Sprite, int X, int Y)>(); int atlasH;
        while (true)
        {
            placements.Clear(); int x = 1, y = 1, shelf = 0;
            foreach (var sprite in sprites.OrderByDescending(s => s.Height).ThenBy(s => s.Name, StringComparer.Ordinal))
            {
                if (x + sprite.Width + 1 > atlasW) { x = 1; y += shelf + 2; shelf = 0; }
                placements.Add((sprite, x, y)); x += sprite.Width + 2; shelf = Math.Max(shelf, sprite.Height);
            }
            atlasH = y + shelf + 1;
            if (atlasH <= 16384 && (long)atlasW * atlasH <= 64_000_000) break;
            Need(atlasW < 16384, "Atlas packing budget exceeded."); atlasW *= 2;
        }
        byte[] target = new byte[checked(atlasW * atlasH * 4)];
        foreach (var p in placements)
            for (int y = 0; y < p.Sprite.Height; y++)
                Buffer.BlockCopy(p.Sprite.Bgra32, y * p.Sprite.Width * 4, target, ((p.Y + y) * atlasW + p.X) * 4, p.Sprite.Width * 4);
        return new(atlasW, atlasH, target, placements.Select(p => new PackedSpriteRect(p.Sprite.Name, p.X, p.Y, p.Sprite.Width, p.Sprite.Height)).ToArray());
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class SpriteInputReliabilityTests
{
    private static byte[] Png() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII=");
    private const string Xml = "<Texture name=\"atlas.png\" w=\"2\" h=\"2\"/><Images><Image name=\"body.png\" x=\"0\" y=\"0\" w=\"2\" h=\"2\" refx=\"0\" refy=\"0\"/></Images>";

    private static byte[] Chunk(string type, byte[] bytes)
    {
        var result = new byte[bytes.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(result, bytes.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(result, 4);
        bytes.CopyTo(result, 8);
        uint crc = 0xffffffff;
        foreach (byte b in result.AsSpan(4, bytes.Length + 4))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(result.Length - 4), ~crc);
        return result;
    }

    private static byte[] WithIdat(byte[] data) => [..Png()[..33], ..Chunk("IDAT", data), ..Chunk("IEND", [])];

    [Fact]
    public void ValidRgbaPixelsAndAtlasReopen()
    {
        var pixels = SpriteTimelineResearchInput.DecodeSprite("body", Png(), true);
        Assert.Equal((2, 2), (pixels.Width, pixels.Height));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels.Bgra32[..4]);
        var (atlas, w, h) = SpriteTimelineResearchInput.ReadAtlas(Encoding.UTF8.GetBytes(Xml), Png(), "atlas.png");
        Assert.Equal((2, 2), (w, h));
        Assert.Single(atlas.Frames);
    }

    [Fact]
    public void TruncatedPngAndZlibTrailerFailBeforeAuthoring()
    {
        Assert.ThrowsAny<Exception>(() => SpriteTimelineResearchInput.DecodeSprite("body", Png()[..43]));
        byte[] data = Png().AsSpan(41, 17).ToArray();
        // Correct outer chunk CRC, but missing the inner zlib trailer.
        Assert.ThrowsAny<Exception>(() => SpriteTimelineResearchInput.DecodeSprite("body", WithIdat(data[..^4])));
        data[^1] ^= 1;
        Assert.ThrowsAny<Exception>(() => SpriteTimelineResearchInput.DecodeSprite("body", WithIdat(data)));
        var animated = new byte[] { 0, 0, 0, 2, 0, 0, 0, 0 };
        var apng = Png()[..33].Concat(Chunk("acTL", animated)).Concat(Png()[33..]).ToArray();
        Assert.Throws<InvalidDataException>(() => SpriteTimelineResearchInput.ReadAtlas(Encoding.UTF8.GetBytes(Xml), apng, "atlas.png"));
    }

    [Fact]
    public void DuplicateNamesAndOversizeFilesRejectedWithoutOutput()
    {
        string duplicate = Xml.Replace("</Images>", "<Image name=\"body.png\" x=\"0\" y=\"0\" w=\"1\" h=\"1\" refx=\"0\" refy=\"0\"/></Images>");
        Assert.Throws<InvalidDataException>(() => SpriteTimelineResearchInput.ReadAtlas(Encoding.UTF8.GetBytes(duplicate), Png(), "atlas.png"));
        string root = Path.Combine(Path.GetTempPath(), "wc4-sprite-reliability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string png = Path.Combine(root, "body.png"), bad = Path.Combine(root, "bad.png");
            File.WriteAllBytes(png, Png());
            File.WriteAllBytes(bad, Png()[..43]);
            Assert.Throws<InvalidDataException>(() => SpriteTimelineResearchInput.ReadBoundedFile(png, 10));
            string output = Path.Combine(root, "out");
            Assert.ThrowsAny<Exception>(() => SpriteAtlasAuthoring.CreateOrRepack(null, [png, bad], false, output));
            Assert.False(Directory.Exists(output));
            Assert.Empty(Directory.GetDirectories(root, ".atlas-*"));
            Assert.Equal(Png(), File.ReadAllBytes(png));
            string projectPath = SpriteAtlasAuthoring.CreateOrRepack(null, [png], false, output);
            var project = SpriteAuthoringService.Open(projectPath);
            SpriteEditCommands.AddLayer(project.Actions[0], "body", 0);
            string saved = Path.Combine(root, "saved.wc4anim.json");
            SpriteAuthoringService.Save(project, saved);
            var reopened = SpriteAuthoringService.Open(saved);
            Assert.Equal(SpriteAuthoringService.SampleJson(project, project.Actions[0].Name, 0),
                SpriteAuthoringService.SampleJson(reopened, reopened.Actions[0].Name, 0));
            string rejected = Path.Combine(root, "bad.bin");
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.ExportBile(project, bad, rejected));
            Assert.False(File.Exists(rejected));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally { Directory.Delete(root, true); }
    }
}

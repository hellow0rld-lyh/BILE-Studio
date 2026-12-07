// SPDX-License-Identifier: GPL-3.0-only

using System.Security.Cryptography;
using System.Text;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;
using Xunit;
using Xunit.Abstractions;

namespace WC4.AnimationStudio.Tests;

/// <summary>
/// Test-only authored-project bridge with explicit synthetic opaque words.
/// These values are fixture inputs and have no default/native meaning.
/// This intentionally has no CLI/WPF/production export entry point.
/// </summary>
public sealed class AuthoredBileResearchBridgeTests(ITestOutputHelper log)
{
    private sealed record ElementWords(uint Raw24, uint Raw28);
    private sealed record ClipWords(uint Raw10, uint Raw14, uint Raw30, uint Raw34);
    private sealed record RawInputs(ElementWords[] Elements, ClipWords[] Clips, uint[] Headers);

    private static RawInputs CreateRawInputs() => new(
        Enumerable.Range(0, 6).Select(index => new ElementWords(
            0xA11B0000u + (uint)index, 0xB22C0000u + (uint)index)).ToArray(),
        Enumerable.Range(0, 4).Select(index => new ClipWords(
            0xC33D0000u + (uint)index, 0xD44E0000u + (uint)index, 0,
            0xE55F0000u + (uint)index)).ToArray(),
        [0x106, 0x207, 0x308, 0x409, 0x50A, 0]);

    // The mapping of the six/four explicit synthetic words to new record
    // ordinals is part of this specific fixture. It is NOT evidence that
    // opaque values can be copied between unrelated native records.
    private static byte[] CompileFixture(ResearchSpriteTimeline plan, RawInputs raw)
    {
        if (plan.Atlas.Frames.Length != 3 || plan.Actions.Count != 1 ||
            plan.Actions[0].Frames.Count != 2 ||
            plan.Actions[0].Frames[0].Count != 3 || plan.Actions[0].Frames[1].Count != 2 ||
            raw.Elements.Length != 6 || raw.Clips.Length != 4 || raw.Headers.Length != 6)
            throw new InvalidDataException("Fixture shape or explicit raw input count mismatch.");
        var elements = new List<BileStructuralElement>();
        var refs = new List<BileStructuralChildReference>();
        var segments = new List<BileStructuralKeySegment>();
        var layers = new List<BileStructuralLayer>();
        var clips = new List<BileStructuralClip>();
        using var strings = new MemoryStream();
        static uint Bits(float x) => BitConverter.SingleToUInt32Bits(x);
        uint AddName(string name)
        {
            uint offset = checked((uint)strings.Position);
            strings.Write(new UTF8Encoding(false, true).GetBytes(name));
            strings.WriteByte(0);
            return offset;
        }
        void AddElement(Affine2D affine, PackedColour colour)
        {
            var w = raw.Elements[elements.Count];
            elements.Add(new(affine, colour, 0, 0, w.Raw24, w.Raw28));
        }
        void AddClip(string name, float x, float y, uint isStatic, int frames, int segmentCount, int childCount)
        {
            var w = raw.Clips[clips.Count];
            clips.Add(new(clips.Count, AddName(name), name, Bits(x), Bits(y),
                w.Raw10, w.Raw14, isStatic, frames, 1, segmentCount, childCount,
                0, w.Raw30, w.Raw34));
        }

        AddElement(Affine2D.Identity, PackedColour.White);
        var spriteIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sprite in plan.Atlas.Frames)
        {
            string name = sprite.Name[..^4];
            spriteIndices.Add(name, clips.Count);
            refs.Add(new(0, -1));
            segments.Add(new(0, 1, 0));
            layers.Add(new(1, 0));
            AddClip(name, -sprite.Width / 2f, -sprite.Height / 2f, 1, 1, 1, 1);
        }

        var action = plan.Actions.Single();
        int drawCount = 0;
        for (int f = 0; f < action.Frames.Count; f++)
        {
            var draws = action.Frames[f];
            segments.Add(new(checked((ushort)f), checked((ushort)draws.Count), 0));
            foreach (var draw in draws)
            {
                refs.Add(new(elements.Count, spriteIndices[draw.Sprite]));
                AddElement(draw.Affine, draw.Colour);
                drawCount++;
            }
        }
        layers.Add(new(2, 0));
        AddClip(action.Name, 0, 0, 0, 2, 2, drawCount);

        var model = new BileStructuralModel(4, 20, Bits(24), [],
            new[] { "BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS" }
                .Select((n, i) => new BileStructuralSectionLayout(n, raw.Headers[i])),
            elements, refs, segments, layers, clips, strings.ToArray());
        return new BileStructuredRebuilder().Rebuild(
            BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(model));
    }

    private static void ExportNew(string path, ResearchSpriteTimeline plan, RawInputs raw)
    {
        byte[] bytes = CompileFixture(plan, raw);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
    }

    [Fact]
    public void AuthoredProjectExportsReopensAndReimportsWithExplicitRawInputs()
    {
        var raw = CreateRawInputs();
        string dir = Path.Combine(Path.GetTempPath(), "wc4-authored-bile-research-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var images = new[] { "body", "arm", "flash" }.Select(n => Path.Combine(dir, n + ".png")).ToArray();
            // Existing self-authored 2x2 RGBA8 PNG test vector.
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII=");
            foreach (string image in images) File.WriteAllBytes(image, png);
            string baseProject = SpriteAtlasAuthoring.CreateOrRepack(null, images, false, Path.Combine(dir, "atlas"));
            byte[] baseProjectBytes = File.ReadAllBytes(baseProject);
            var p = SpriteAuthoringService.Open(baseProject);
            byte[] atlasXml = File.ReadAllBytes(p.AtlasXml), atlasPng = File.ReadAllBytes(p.AtlasPng);

            var body = new SpriteLayer { Id = new Guid("00000000-0000-0000-0000-000000000001"),
                Name = "Body", Keys = [new(0, new("body", X: 10, Y: 20, ScaleX: 2, ScaleY: 2, PivotX: 3, PivotY: 4))] };
            var arm = new SpriteLayer { Id = new Guid("00000000-0000-0000-0000-000000000002"),
                Name = "Arm", ParentId = body.Id, Keys = [new(0, new("arm", X: 5, Y: 1, PivotX: 1))] };
            var flash = new SpriteLayer { Id = new Guid("00000000-0000-0000-0000-000000000003"),
                Name = "Flash", ParentId = body.Id, Keys = [new(0, new("flash", X: -2, Y: 3)),
                    new(1, new("flash", Visible: false))] };
            p.Actions = [new() { Name = "original_action", FrameCount = 2, Layers = [body, arm, flash] }];
            // Actual edit, not an independently hard-coded exported frame.
            SpriteTimelineAuthoringProject.SetKey(body, new(1, body.Keys[0].Pose with { X = 12, Y = 24 }));
            string projectPath = Path.Combine(dir, "edited.wc4anim.json");
            SpriteAuthoringService.Save(p, projectPath);
            byte[] savedProject = File.ReadAllBytes(projectPath);
            var reopened = SpriteAuthoringService.Open(projectPath);
            Assert.Equal(body.Id, reopened.Actions[0].Layers[1].ParentId);
            Assert.Equal(3, reopened.Actions[0].Layers[0].Keys[0].Pose.PivotX);
            var plan = SpriteAuthoringService.Plan(reopened);

            var expectedNames = new[] { new[] { "body", "arm", "flash" }, new[] { "body", "arm" } };
            var expectedX = new[] { new[] { 4f, 18f, 6f }, new[] { 6f, 20f } };
            var expectedY = new[] { new[] { 12f, 22f, 26f }, new[] { 16f, 26f } };
            for (int f = 0; f < 2; f++)
            {
                Assert.Equal(expectedNames[f], plan.Actions[0].Frames[f].Select(d => d.Sprite));
                Assert.Equal(expectedX[f], plan.Actions[0].Frames[f].Select(d => d.Affine.TranslateX));
                Assert.Equal(expectedY[f], plan.Actions[0].Frames[f].Select(d => d.Affine.TranslateY));
            }

            string output = Path.Combine(dir, "research-only.bin");
            string invalid = Path.Combine(dir, "missing-raw.bin");
            Assert.Throws<InvalidDataException>(() => ExportNew(invalid, plan, raw with { Elements = raw.Elements[..^1] }));
            Assert.False(File.Exists(invalid));
            Assert.Throws<InvalidDataException>(() => ExportNew(invalid, plan, raw with { Clips = [] }));
            Assert.False(File.Exists(invalid));
            ExportNew(output, plan, raw);
            byte[] bytes = File.ReadAllBytes(output);
            Assert.Equal(bytes, CompileFixture(plan, raw));
            Assert.Throws<IOException>(() => ExportNew(output, plan, raw));
            Assert.Equal(bytes, File.ReadAllBytes(output));

            var imageReadback = new BileRawImageReader().Read(bytes, output);
            var model = BileStructuralModel.Import(imageReadback);
            Assert.Equal(4, model.Version);
            Assert.Equal(24f, model.FramesPerSecond);
            Assert.Equal(6, model.Elements.Count);
            Assert.Equal(4, model.Clips.Count);
            Assert.Equal(new uint[] { 0, 1, 2, 3 }, model.Clips.Select(c => c.RawLayerStart));
            Assert.Equal(new uint[] { 0, 1, 2, 3 }, model.Layers.Select(l => l.RawKeySegmentStart));
            Assert.Equal(new uint[] { 0, 1, 2, 3, 6 }, model.KeySegments.Select(s => s.RawChildStart));
            Assert.Equal(raw.Elements, model.Elements.Select(e => new ElementWords(e.Raw24, e.Raw28)).ToArray());
            Assert.Equal(raw.Clips, model.Clips.Select(c => new ClipWords(c.Raw10, c.Raw14, c.Raw30, c.Raw34)).ToArray());
            Assert.Equal(raw.Headers, model.SectionLayout.Select(s => s.RawHeaderValue));
            Assert.Equal(bytes, new BileStructuredRebuilder().Rebuild(model));

            var player = new AnimationPlayer(imageReadback.SemanticDocument, plan.Atlas, "original_action");
            for (int f = 0; f < 2; f++)
            {
                var sample = player.Sample(Affine2D.Identity, PackedColour.White);
                Assert.Empty(sample.Diagnostics);
                Assert.Equal(expectedNames[f], sample.DrawCommands.Select(d => d.ClipName));
                Assert.Equal(expectedX[f], sample.DrawCommands.Select(d => d.WorldAffine.TranslateX));
                Assert.Equal(expectedY[f], sample.DrawCommands.Select(d => d.WorldAffine.TranslateY));
                Assert.Equal(plan.Actions[0].Frames[f].Select(d => d.Affine), sample.DrawCommands.Select(d => d.WorldAffine));
                Assert.All(sample.DrawCommands, d =>
                {
                    Assert.Equal(PackedColour.White, d.Colour);
                    Assert.Equal(-1f, d.LocalGeometry.Left);
                    Assert.Equal(-1f, d.LocalGeometry.Top);
                    Assert.Equal(2f, d.LocalGeometry.Width);
                    Assert.Equal(2f, d.LocalGeometry.Height);
                });
                player.StepFrame();
            }
            Assert.Equal(0, player.CurrentFrame);
            Assert.True(player.IsActive);

            // Exercise the public existing read-only import route and reopen
            // the resulting flat editable draw-stream project.
            string imported = Path.Combine(dir, "reimported.wc4anim.json");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-import", output, p.AtlasXml, p.AtlasPng,
                imported, "original_action"], stdout, stderr));
            var reimported = SpriteAuthoringService.Plan(SpriteAuthoringService.Open(imported));
            for (int f = 0; f < 2; f++)
                Assert.Equal(plan.Actions[0].Frames[f].ToArray(), reimported.Actions[0].Frames[f].ToArray());

            Assert.Equal(savedProject, File.ReadAllBytes(projectPath));
            Assert.Equal(baseProjectBytes, File.ReadAllBytes(baseProject));
            Assert.Equal(atlasXml, File.ReadAllBytes(p.AtlasXml));
            Assert.Equal(atlasPng, File.ReadAllBytes(p.AtlasPng));
            foreach (string input in images) Assert.Equal(png, File.ReadAllBytes(input));
            Assert.Equal(bytes, File.ReadAllBytes(output));
            log.WriteLine($"Research-only export: bytes={bytes.Length}, sha256={Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}");
            log.WriteLine("Frame draws=3,2; raw inputs=24 opaque words; exact rebuild and CLI reimport passed; production=NoGo");
        }
        finally { Directory.Delete(dir, true); }
    }
}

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
/// Independently authored multi-action evidence, deliberately separate from
/// the 767-byte fixture. All opaque words below are explicit synthetic test
/// inputs keyed to their intended records, never native defaults.
/// No production export entry or original donor/profile is involved.
/// </summary>
public sealed class AuthoredBileMultiActionResearchTests(ITestOutputHelper log)
{
    private sealed record ElementWords(uint Raw24, uint Raw28);
    private sealed record ClipWords(uint Raw10, uint Raw14, uint Raw30, uint Raw34);
    private sealed record DrawKey(string Action, int Frame, int Slot, string Sprite);
    private sealed record RawInputs(
        ElementWords NullElement,
        Dictionary<DrawKey, ElementWords> Draws,
        Dictionary<string, ClipWords> Clips,
        Dictionary<string, uint> Headers);

    private static RawInputs ExplicitFixtureWords() => new(
        new(0x11000001, 0x22000001),
        new()
        {
            [new("drift", 1, 0, "body")] = new(0x11000002, 0x22000002),
            [new("drift", 2, 0, "body")] = new(0x11000003, 0x22000003),
            [new("drift", 2, 1, "arm")] = new(0x11000004, 0x22000004),
            [new("drift", 3, 0, "body")] = new(0x11000005, 0x22000005),
            [new("burst", 0, 0, "body")] = new(0x11000006, 0x22000006),
            [new("burst", 0, 1, "arm")] = new(0x11000007, 0x22000007),
            [new("burst", 2, 0, "arm")] = new(0x11000008, 0x22000008),
        },
        new(StringComparer.Ordinal)
        {
            ["body"] = new(0x33000001, 0x44000001, 0x66000001, 0x55000001),
            ["arm"] = new(0x33000002, 0x44000002, 0x66000002, 0x55000002),
            ["drift"] = new(0x33000003, 0x44000003, 0x66000003, 0x55000003),
            ["burst"] = new(0x33000004, 0x44000004, 0x66000004, 0x55000004),
        },
        new(StringComparer.Ordinal)
        {
            ["BELE"] = 0x77000001, ["BXDI"] = 0x77000002,
            ["BMRF"] = 0x77000003, ["BYAL"] = 0x77000004,
            ["BMTI"] = 0x77000005, ["BRTS"] = 0,
        });

    // Test-only builder: no record templates or opaque-word fallback.
    // Its inputs are explicitly bound to clip name / action, frame, slot,
    // sprite. Every frame is emitted, including the explicit null child
    // representation already exercised by the existing donor-backed route.
    private static byte[] CompileFixture(ResearchSpriteTimeline plan, RawInputs raw)
    {
        new DonorBackedSpriteTimelineResearchCompiler().ValidatePlan(plan);
        var elements = new List<BileStructuralElement>();
        var refs = new List<BileStructuralChildReference>();
        var segments = new List<BileStructuralKeySegment>();
        var layers = new List<BileStructuralLayer>();
        var clips = new List<BileStructuralClip>();
        var usedDraws = new HashSet<DrawKey>();
        var usedClips = new HashSet<string>(StringComparer.Ordinal);
        string[] sections = ["BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS"];
        if (raw.Headers.Count != sections.Length || sections.Any(n => !raw.Headers.ContainsKey(n)))
            throw new InvalidDataException("Missing or extra explicit section word.");
        using var strings = new MemoryStream();
        static uint Bits(float x) => BitConverter.SingleToUInt32Bits(x);
        uint AddName(string name)
        {
            uint offset = checked((uint)strings.Position);
            strings.Write(new UTF8Encoding(false, true).GetBytes(name));
            strings.WriteByte(0);
            return offset;
        }
        void AddElement(Affine2D affine, PackedColour colour, ElementWords w)
            => elements.Add(new(affine, colour, 0, 0, w.Raw24, w.Raw28));
        void AddClip(string name, float x, float y, uint isStatic, int frames, int segmentCount, int childCount)
        {
            if (!raw.Clips.TryGetValue(name, out var w) || !usedClips.Add(name))
                throw new InvalidDataException("Missing or duplicate explicit clip words: " + name);
            clips.Add(new(clips.Count, AddName(name), name, Bits(x), Bits(y), w.Raw10, w.Raw14,
                isStatic, frames, 1, segmentCount, childCount, 0, w.Raw30, w.Raw34));
        }

        AddElement(Affine2D.Identity, PackedColour.White, raw.NullElement);
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sprite in plan.Atlas.Frames)
        {
            string name = sprite.Name[..^4];
            indices.Add(name, clips.Count);
            refs.Add(new(0, -1));
            segments.Add(new(0, 1, 0));
            layers.Add(new(1, 0));
            AddClip(name, -sprite.Width / 2f, -sprite.Height / 2f, 1, 1, 1, 1);
        }
        foreach (var action in plan.Actions)
        {
            int childStart = refs.Count;
            for (int frame = 0; frame < action.Frames.Count; frame++)
            {
                var draws = action.Frames[frame];
                segments.Add(new(checked((ushort)frame), checked((ushort)Math.Max(1, draws.Count)), 0));
                if (draws.Count == 0)
                    refs.Add(new(0, -1));
                for (int slot = 0; slot < draws.Count; slot++)
                {
                    var draw = draws[slot];
                    var key = new DrawKey(action.Name, frame, slot, draw.Sprite);
                    if (!raw.Draws.TryGetValue(key, out var w) || !usedDraws.Add(key))
                        throw new InvalidDataException("Missing or duplicate explicit draw words: " + key);
                    refs.Add(new(elements.Count, indices[draw.Sprite]));
                    AddElement(draw.Affine, draw.Colour, w);
                }
            }
            layers.Add(new(checked((uint)action.Frames.Count), 0));
            AddClip(action.Name, 0, 0, 0, action.Frames.Count, action.Frames.Count, refs.Count - childStart);
        }
        if (usedDraws.Count != raw.Draws.Count || usedClips.Count != raw.Clips.Count)
            throw new InvalidDataException("Unused explicit record words.");
        var model = new BileStructuralModel(4, 20, Bits(24), [],
            sections.Select(n => new BileStructuralSectionLayout(n, raw.Headers[n])),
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

    private static ResearchSpriteDraw Draw(string name, float x, float y, uint colour = 0xFFFFFFFF)
        => new(name, Affine2D.Identity with { TranslateX = x, TranslateY = y }, PackedColour.FromRaw(colour));

    [Fact]
    public void MultipleAuthoredActionsPreserveBlankFramesAndExplicitRecordIdentities()
    {
        var raw = ExplicitFixtureWords();
        string dir = Path.Combine(Path.GetTempPath(), "wc4-authored-multi-bile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII=");
            string[] images = [Path.Combine(dir, "body.png"), Path.Combine(dir, "arm.png")];
            foreach (string image in images) File.WriteAllBytes(image, png);
            string basePath = SpriteAtlasAuthoring.CreateOrRepack(null, images, false, Path.Combine(dir, "atlas"));
            byte[] originalProject = File.ReadAllBytes(basePath);
            var p = SpriteAuthoringService.Open(basePath);
            byte[] xml = File.ReadAllBytes(p.AtlasXml), atlasPng = File.ReadAllBytes(p.AtlasPng);

            var body = new SpriteLayer { Name = "Body", Keys = [
                new(1, new("body", X: 2, Y: 3), true),
                new(3, new("body", X: 6, Y: 7)),
                new(4, new("body", Visible: false))] };
            var arm = new SpriteLayer { Name = "Arm", ParentId = body.Id, Keys = [
                new(2, new("arm", X: 3, Y: -1)),
                new(3, new("arm", Visible: false))] };
            var burstBody = new SpriteLayer { Name = "Burst body", Keys = [
                new(0, new("body", X: -4, Y: 2, Colour: 0xFF123456)),
                new(1, new("body", Visible: false)),
                new(2, new("arm", X: 8, Y: 4))] };
            var burstArm = new SpriteLayer { Name = "Burst arm", Keys = [
                new(0, new("arm", X: 8, Y: -2, Colour: 0x80ABCDEF)),
                new(1, new("arm", Visible: false))] };
            p.Actions = [
                new() { Name = "drift", FrameCount = 5, Layers = [body, arm] },
                new() { Name = "burst", FrameCount = 3, Layers = [burstBody, burstArm] }];
            SpriteTimelineAuthoringProject.SetKey(burstBody,
                new(2, burstBody.Keys[2].Pose with { X = 9 }));
            string projectPath = Path.Combine(dir, "edited.wc4anim.json");
            SpriteAuthoringService.Save(p, projectPath);
            byte[] savedProject = File.ReadAllBytes(projectPath);
            var reopened = SpriteAuthoringService.Open(projectPath);
            Assert.Equal(body.Id, reopened.Actions[0].Layers[1].ParentId);
            var plan = SpriteAuthoringService.Plan(reopened);

            ResearchSpriteDraw[][][] expected = [
                [[], [Draw("body", 2, 3)], [Draw("body", 4, 5), Draw("arm", 7, 4)],
                    [Draw("body", 6, 7)], []],
                [[Draw("body", -4, 2, 0xFF123456), Draw("arm", 8, -2, 0x80ABCDEF)], [],
                    [Draw("arm", 9, 4)]]];
            Assert.Equal(new[] { "drift", "burst" }, plan.Actions.Select(a => a.Name));
            for (int a = 0; a < expected.Length; a++)
            {
                Assert.Equal(expected[a].Length, plan.Actions[a].Frames.Count);
                for (int f = 0; f < expected[a].Length; f++)
                    Assert.Equal(expected[a][f], plan.Actions[a].Frames[f].ToArray());
            }

            // Same cardinality but wrong record identity must fail, as must
            // missing or unused raw words. No output file may be created.
            var wrong = new Dictionary<DrawKey, ElementWords>(raw.Draws);
            var first = new DrawKey("drift", 1, 0, "body");
            wrong.Remove(first, out var moved);
            wrong.Add(first with { Sprite = "arm" }, moved!);
            var missing = new Dictionary<DrawKey, ElementWords>(raw.Draws);
            missing.Remove(first);
            var extra = new Dictionary<DrawKey, ElementWords>(raw.Draws)
                { [new("drift", 0, 0, "body")] = raw.NullElement };
            var missingClip = new Dictionary<string, ClipWords>(raw.Clips);
            missingClip.Remove("burst");
            string refused = Path.Combine(dir, "refused.bin");
            foreach (var invalid in new[] {
                raw with { Draws = wrong }, raw with { Draws = missing },
                raw with { Draws = extra }, raw with { Clips = missingClip } })
            {
                Assert.Throws<InvalidDataException>(() => ExportNew(refused, plan, invalid));
                Assert.False(File.Exists(refused));
            }

            string output = Path.Combine(dir, "research-only.bin");
            ExportNew(output, plan, raw);
            byte[] bytes = File.ReadAllBytes(output);
            Assert.Equal(917, bytes.Length);
            Assert.Equal("263712347088eff9c4040bdbfda51c963a52b5acc96e436c101542dd18f0f332",
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            Assert.Equal(bytes, CompileFixture(plan, raw));
            Assert.Throws<IOException>(() => ExportNew(output, plan, raw));
            Assert.Equal(bytes, File.ReadAllBytes(output));
            var imageReadback = new BileRawImageReader().Read(bytes, output);
            var model = BileStructuralModel.Import(imageReadback);
            Assert.Equal(4, model.Version);
            Assert.Equal(24f, model.FramesPerSecond);
            Assert.Equal(8, model.Elements.Count);
            Assert.Equal(12, model.ChildReferences.Count);
            Assert.Equal(10, model.KeySegments.Count);
            Assert.Equal(4, model.Layers.Count);
            Assert.Equal(4, model.Clips.Count);
            Assert.Equal(new uint[] { 0, 1, 2, 3 }, model.Clips.Select(c => c.RawLayerStart));
            Assert.Equal(new uint[] { 0, 1, 2, 7 }, model.Layers.Select(l => l.RawKeySegmentStart));
            Assert.Equal(new uint[] { 0, 1, 2, 3, 4, 6, 7, 8, 10, 11 },
                model.KeySegments.Select(s => s.RawChildStart));
            Assert.Equal(new ushort[] { 1, 1, 1, 1, 2, 1, 1, 2, 1, 1 },
                model.KeySegments.Select(s => s.ChildCount));
            Assert.Equal(new int[] { 1, 1, 5, 3 }, model.Clips.Select(c => c.FrameCount));
            Assert.Equal(new int[] { 1, 1, 5, 3 }, model.Clips.Select(c => c.TotalKeySegmentCount));
            Assert.Equal(new int[] { 1, 1, 6, 4 }, model.Clips.Select(c => c.TotalChildReferenceCount));
            Assert.Equal(new[] { 0, 1, 2, 7, 10 }, model.ChildReferences.Select((r, i) => (r, i))
                .Where(x => x.r.ChildClipIndex == -1).Select(x => x.i));
            Assert.All(model.ChildReferences.Where(r => r.ChildClipIndex == -1), r => Assert.Equal(0, r.ElementIndex));
            Assert.Equal(raw.NullElement, new ElementWords(model.Elements[0].Raw24, model.Elements[0].Raw28));
            Assert.Equal(Enumerable.Range(1, 7), model.ChildReferences
                .Where(r => r.ChildClipIndex != -1).Select(r => r.ElementIndex));
            // Verify raw words by structural reference and expected draw identity,
            // rather than relying only on dictionary enumeration order.
            for (int a = 0; a < plan.Actions.Count; a++)
            {
                var range = model.GetClipRange(a + 2);
                for (int f = 0; f < expected[a].Length; f++)
                {
                    var segment = model.KeySegments[range.KeySegmentStart + f];
                    Assert.Equal(f, segment.FrameMarker);
                    for (int slot = 0; slot < expected[a][f].Length; slot++)
                    {
                        var draw = expected[a][f][slot];
                        var reference = model.ChildReferences[checked((int)segment.RawChildStart + slot)];
                        Assert.Equal(draw.Sprite, model.Clips[reference.ChildClipIndex].Name);
                        var e = model.Elements[reference.ElementIndex];
                        Assert.Equal(raw.Draws[new(plan.Actions[a].Name, f, slot, draw.Sprite)],
                            new ElementWords(e.Raw24, e.Raw28));
                    }
                }
            }
            foreach (var c in model.Clips)
                Assert.Equal(raw.Clips[c.Name], new ClipWords(c.Raw10, c.Raw14, c.Raw30, c.Raw34));
            foreach (var s in model.SectionLayout)
                Assert.Equal(raw.Headers[s.Name], s.RawHeaderValue);
            Assert.Equal(bytes, new BileStructuredRebuilder().Rebuild(model));

            int blankFrames = 0, visibleDraws = 0;
            for (int a = 0; a < expected.Length; a++)
            {
                var player = new AnimationPlayer(imageReadback.SemanticDocument, plan.Atlas, plan.Actions[a].Name);
                for (int f = 0; f < expected[a].Length; f++)
                {
                    Assert.Equal(f, player.CurrentFrame);
                    var sample = player.Sample(Affine2D.Identity, PackedColour.White);
                    Assert.Equal(expected[a][f].Length, sample.DrawCommands.Length);
                    if (expected[a][f].Length == 0)
                    {
                        Assert.Equal("NULL_CHILD_CLIP", Assert.Single(sample.Diagnostics).Code);
                        blankFrames++;
                    }
                    else Assert.Empty(sample.Diagnostics);
                    for (int slot = 0; slot < expected[a][f].Length; slot++)
                    {
                        var e = expected[a][f][slot];
                        var d = sample.DrawCommands[slot];
                        Assert.Equal(e.Sprite, d.ClipName);
                        Assert.Equal(e.Affine, d.WorldAffine);
                        Assert.Equal(e.Colour, d.Colour);
                        Assert.Equal(-1f, d.LocalGeometry.Left);
                        Assert.Equal(-1f, d.LocalGeometry.Top);
                        Assert.Equal(2f, d.LocalGeometry.Width);
                        Assert.Equal(2f, d.LocalGeometry.Height);
                        visibleDraws++;
                    }
                    player.StepFrame();
                }
                Assert.True(player.IsActive);
                Assert.Equal(0, player.CurrentFrame);
                var loop = player.Sample(Affine2D.Identity, PackedColour.White);
                Assert.Equal(expected[a][0].Length, loop.DrawCommands.Length);
                if (expected[a][0].Length == 0)
                    Assert.Equal("NULL_CHILD_CLIP", Assert.Single(loop.Diagnostics).Code);
                else Assert.Empty(loop.Diagnostics);
                Assert.Equal(expected[a][0], loop.DrawCommands.Select(d => new ResearchSpriteDraw(
                    d.ClipName, d.WorldAffine, d.Colour)).ToArray());
            }
            Assert.Equal(3, blankFrames);
            Assert.Equal(7, visibleDraws);

            Assert.Equal(originalProject, File.ReadAllBytes(basePath));
            Assert.Equal(savedProject, File.ReadAllBytes(projectPath));
            Assert.Equal(xml, File.ReadAllBytes(p.AtlasXml));
            Assert.Equal(atlasPng, File.ReadAllBytes(p.AtlasPng));
            foreach (string input in images) Assert.Equal(png, File.ReadAllBytes(input));
            Assert.Equal(bytes, File.ReadAllBytes(output));
            log.WriteLine($"Multi-action research export: bytes={bytes.Length}, sha256={Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}");
            log.WriteLine("Actions=2, frames=8, blanks=3, draws=7; BELE/BXDI/BMRF/BYAL/BMTI=8/12/10/4/4; opaque words=28; production=NoGo");
        }
        finally { Directory.Delete(dir, true); }
    }
}

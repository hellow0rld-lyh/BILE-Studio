// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;
using Xunit;
using Xunit.Abstractions;

namespace WC4.AnimationStudio.Tests;

/// <summary>
/// Exercises authoring identity across structural edits and project persistence.
/// The five opaque fields are only synthetic per-record values; this test does
/// not claim native meaning, native initialization, or production export.
/// </summary>
public sealed class AuthoredBileIdentityStabilityTests(ITestOutputHelper log)
{
    private sealed record DrawIdentity(Guid ActionId, Guid LayerId, Guid KeyId, int SampleFrame);
    private sealed record ClipIdentity(string Kind, Guid ActionId, string SpriteName);
    private sealed record DrawRecord(DrawIdentity Identity, ResearchSpriteDraw Draw);
    private sealed record ElementOpaqueWords(uint Bele24, uint Bele28);
    // Raw30 is carried separately as an explicit synthetic auxiliary word;
    // it is not one of the five target opaque fields.
    private sealed record ClipWords(uint Bmti10, uint Bmti14, uint Raw30, uint Bmti34);
    private sealed record Bindings(
        List<KeyValuePair<DrawIdentity, ElementOpaqueWords>> Elements,
        List<KeyValuePair<ClipIdentity, ClipWords>> Clips,
        ElementOpaqueWords NullElement,
        Dictionary<string, uint> SectionHeaders);

    private static readonly Guid ActionId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid BodyId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid ArmId = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid TemporaryId = Guid.Parse("20000000-0000-0000-0000-000000000003");
    private static readonly Guid BodyKey0Id = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid BodyKey3Id = Guid.Parse("30000000-0000-0000-0000-000000000002");
    private static readonly Guid ArmKey0Id = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid ArmKey4Id = Guid.Parse("30000000-0000-0000-0000-000000000004");
    private static readonly Guid TemporaryKeyId = Guid.Parse("30000000-0000-0000-0000-000000000005");

    private static TextureAtlasAuthoringResult CreateAtlas(string dir)
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII=");
        string[] images = new[] { "body", "arm", "spark", "temporary" }
            .Select(n => Path.Combine(dir, n + ".png")).ToArray();
        foreach (string image in images) File.WriteAllBytes(image, png);
        string projectPath = SpriteAtlasAuthoring.CreateOrRepack(null, images, false, Path.Combine(dir, "atlas"));
        var project = SpriteAuthoringService.Open(projectPath);
        var (atlas, width, height) = SpriteAuthoringService.ReadVerifiedAtlas(project);
        return new(projectPath, project, atlas, width, height, images, png);
    }

    private sealed record TextureAtlasAuthoringResult(
        string ProjectPath, SpriteTimelineAuthoringProject Project, TextureAtlas Atlas,
        int Width, int Height, string[] Images, byte[] Png);

    private static SpriteTimelineAuthoringProject InitialProject(SpriteTimelineAuthoringProject source)
    {
        var body = new SpriteLayer
        {
            Id = BodyId, Name = "Body",
            Keys =
            [
                new SpriteKey(0, new("body", X: 10, Y: 20), true) { Id = BodyKey0Id },
                new SpriteKey(3, new("body", X: 16, Y: 26)) { Id = BodyKey3Id }
            ]
        };
        var arm = new SpriteLayer
        {
            Id = ArmId, Name = "Arm", ParentId = BodyId,
            Keys =
            [
                new SpriteKey(0, new("arm", X: 3, Y: 4)) { Id = ArmKey0Id },
                new SpriteKey(4, new("arm", X: 8, Y: 9)) { Id = ArmKey4Id }
            ]
        };
        var temporary = new SpriteLayer
        {
            Id = TemporaryId, Name = "Temporary",
            Keys = [new SpriteKey(1, new("temporary", X: -3, Y: 6)) { Id = TemporaryKeyId }]
        };
        source.Actions =
        [
            new SpriteAction
            {
                Id = ActionId, Name = "march", RootDonorIndex = 148, FrameCount = 6,
                Layers = [body, arm, temporary]
            }
        ];
        return source;
    }

    private static DrawRecord[][] EnumerateFrameRecords(SpriteAction action)
    {
        return Enumerable.Range(0, action.FrameCount).Select(frame =>
            SpriteTimelineAuthoringProject.Sample(action, frame).Select(sample =>
            {
                var layer = action.Layers.Single(l => l.Id == sample.Id);
                var key = layer.Keys.LastOrDefault(k => k.Frame <= frame)
                    ?? throw new InvalidDataException("Visible draw has no owning key.");
                return new DrawRecord(new(action.Id, layer.Id, key.Id, frame), sample.Draw);
            }).ToArray()).ToArray();
    }

    private static ClipIdentity SpriteClip(string name) => new("sprite", Guid.Empty, name);
    private static ClipIdentity ActionClip(Guid id) => new("action", id, "");

    // This helper models an explicit user rebind. Values are deterministic
    // within the authored project and are never inferred from donor records.
    private static Bindings ExplicitlyRebindCurrentRecords(
        SpriteTimelineAuthoringProject project, TextureAtlas atlas)
    {
        _ = project.Serialize(); // fail closed on duplicate/empty stable identities
        var draws = project.Actions.SelectMany(EnumerateFrameRecords).SelectMany(x => x)
            .Select(x => x.Identity).OrderBy(x => x.ActionId).ThenBy(x => x.LayerId)
            .ThenBy(x => x.KeyId).ThenBy(x => x.SampleFrame).ToArray();
        var clips = atlas.Frames.Select(f => SpriteClip(f.Name[..^4]))
            .Concat(project.Actions.Select(a => ActionClip(a.Id)))
            .OrderBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.ActionId)
            .ThenBy(x => x.SpriteName, StringComparer.Ordinal).ToArray();
        return new(
            draws.Select((id, i) => new KeyValuePair<DrawIdentity, ElementOpaqueWords>(id,
                new(0xA1000000u | checked((uint)(i + 1)), 0xA2000000u | checked((uint)(i + 1))))).ToList(),
            clips.Select((id, i) => new KeyValuePair<ClipIdentity, ClipWords>(id,
                new(0xB1000000u | checked((uint)(i + 1)), 0xB2000000u | checked((uint)(i + 1)),
                    0xB3000000u | checked((uint)(i + 1)), 0xB4000000u | checked((uint)(i + 1))))).ToList(),
            new(0xA0000001, 0xA0000002),
            new(StringComparer.Ordinal)
            {
                ["BELE"] = 0x71000101, ["BXDI"] = 0x72000202,
                ["BMRF"] = 0x73000303, ["BYAL"] = 0x74000404,
                ["BMTI"] = 0x75000505, ["BRTS"] = 0
            });
    }

    private static Dictionary<TKey, TValue> UniqueMap<TKey, TValue>(
        IEnumerable<KeyValuePair<TKey, TValue>> pairs, string label) where TKey : notnull
    {
        var map = new Dictionary<TKey, TValue>();
        foreach (var pair in pairs)
            if (!map.TryAdd(pair.Key, pair.Value))
                throw new InvalidDataException("Duplicate " + label + " binding identity: " + pair.Key);
        return map;
    }

    private static void RequireExactIdentities<TKey, TValue>(
        HashSet<TKey> expected, Dictionary<TKey, TValue> actual, string label) where TKey : notnull
    {
        var missing = expected.Except(actual.Keys).Take(8).ToArray();
        var stale = actual.Keys.Except(expected).Take(8).ToArray();
        if (missing.Length != 0 || stale.Length != 0)
            throw new InvalidDataException($"{label} identity map mismatch: missing={missing.Length}, stale={stale.Length}; explicit rebind required.");
    }

    private static byte[] CompileResearchOnly(
        SpriteTimelineAuthoringProject project, TextureAtlas atlas, int width, int height, Bindings bindings)
    {
        var plan = project.CompilePlan(atlas, width, height);
        var elementWords = UniqueMap(bindings.Elements, "BELE");
        var clipWords = UniqueMap(bindings.Clips, "BMTI");
        var frameRecords = project.Actions.Select(EnumerateFrameRecords).ToArray();
        var expectedDraws = frameRecords.SelectMany(x => x).SelectMany(x => x).Select(x => x.Identity).ToHashSet();
        var expectedClips = atlas.Frames.Select(f => SpriteClip(f.Name[..^4]))
            .Concat(project.Actions.Select(a => ActionClip(a.Id))).ToHashSet();
        RequireExactIdentities(expectedDraws, elementWords, "BELE");
        RequireExactIdentities(expectedClips, clipWords, "BMTI");
        if (bindings.SectionHeaders.Count != 6 ||
            !new[] { "BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS" }.All(bindings.SectionHeaders.ContainsKey))
            throw new InvalidDataException("Explicit section-header fixture is incomplete.");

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
        void AddElement(ResearchSpriteDraw draw, ElementOpaqueWords raw)
            => elements.Add(new(draw.Affine, draw.Colour, 0, 0, raw.Bele24, raw.Bele28));
        void AddClip(string name, float x, float y, uint isStatic, int frameCount,
            int segmentCount, int childCount, ClipIdentity identity)
        {
            if (!clipWords.TryGetValue(identity, out var raw))
                throw new InvalidDataException("Missing BMTI identity binding: " + identity);
            clips.Add(new(clips.Count, AddName(name), name, Bits(x), Bits(y),
                raw.Bmti10, raw.Bmti14, isStatic, frameCount, 1, segmentCount, childCount,
                0, raw.Raw30, raw.Bmti34));
        }

        elements.Add(new(Affine2D.Identity, PackedColour.White, 0, 0,
            bindings.NullElement.Bele24, bindings.NullElement.Bele28));
        var spriteIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sprite in atlas.Frames)
        {
            string name = sprite.Name[..^4];
            spriteIndices.Add(name, clips.Count);
            refs.Add(new(0, -1));
            segments.Add(new(0, 1, 0));
            layers.Add(new(1, 0));
            AddClip(name, -sprite.Width / 2f, -sprite.Height / 2f, 1, 1, 1, 1, SpriteClip(name));
        }

        for (int actionIndex = 0; actionIndex < project.Actions.Count; actionIndex++)
        {
            var action = project.Actions[actionIndex];
            var records = frameRecords[actionIndex];
            if (records.Length != plan.Actions[actionIndex].Frames.Count)
                throw new InvalidDataException("Plan/action frame count mismatch.");
            int childStart = refs.Count;
            for (int frame = 0; frame < records.Length; frame++)
            {
                var draws = records[frame];
                if (!draws.Select(d => d.Draw).SequenceEqual(plan.Actions[actionIndex].Frames[frame]))
                    throw new InvalidDataException("Plan draw stream lost its authoring identity order.");
                segments.Add(new(checked((ushort)frame), checked((ushort)Math.Max(1, draws.Length)), 0));
                if (draws.Length == 0)
                    refs.Add(new(0, -1));
                foreach (var draw in draws)
                {
                    var raw = elementWords[draw.Identity];
                    refs.Add(new(elements.Count, spriteIndices[draw.Draw.Sprite]));
                    AddElement(draw.Draw, raw);
                }
            }
            layers.Add(new(checked((uint)records.Length), 0));
            AddClip(action.Name, 0, 0, 0, records.Length, records.Length,
                refs.Count - childStart, ActionClip(action.Id));
        }
        if (elementWords.Count != expectedDraws.Count || clipWords.Count != expectedClips.Count)
            throw new InvalidDataException("Unconsumed explicit raw identity binding.");

        var sectionNames = new[] { "BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS" };
        var model = new BileStructuralModel(4, 20, Bits(24), [],
            sectionNames.Select(n => new BileStructuralSectionLayout(n, bindings.SectionHeaders[n])),
            elements, refs, segments, layers, clips, strings.ToArray());
        return new BileStructuredRebuilder().Rebuild(
            BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(model));
    }

    private static void ExportNew(string path, SpriteTimelineAuthoringProject project,
        TextureAtlas atlas, int width, int height, Bindings bindings)
    {
        byte[] bytes = CompileResearchOnly(project, atlas, width, height, bindings);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
    }

    private static void AssertExportBindingsAndPreview(
        byte[] bytes, string output, SpriteTimelineAuthoringProject project,
        TextureAtlas atlas, int width, int height, Bindings bindings)
    {
        var plan = SpriteAuthoringService.Plan(project);
        var model = BileStructuralModel.Import(new BileRawImageReader().Read(bytes, output));
        Assert.Equal(4, model.Version);
        Assert.Equal(24f, model.FramesPerSecond);
        var clipWords = UniqueMap(bindings.Clips, "BMTI");
        var elementWords = UniqueMap(bindings.Elements, "BELE");
        foreach (var sprite in atlas.Frames)
        {
            string name = sprite.Name[..^4];
            var clip = Assert.Single(model.Clips, c => c.Name == name);
            var raw = clipWords[SpriteClip(name)];
            Assert.Equal(raw.Bmti10, clip.Raw10);
            Assert.Equal(raw.Bmti14, clip.Raw14);
            Assert.Equal(raw.Raw30, clip.Raw30);
            Assert.Equal(raw.Bmti34, clip.Raw34);
        }
        for (int a = 0; a < project.Actions.Count; a++)
        {
            var action = project.Actions[a];
            int clipIndex = model.Clips.FindIndex(c => c.Name == action.Name);
            Assert.True(clipIndex >= 0);
            var rawClip = clipWords[ActionClip(action.Id)];
            var clip = model.Clips[clipIndex];
            Assert.Equal(rawClip.Bmti10, clip.Raw10);
            Assert.Equal(rawClip.Bmti14, clip.Raw14);
            Assert.Equal(rawClip.Raw30, clip.Raw30);
            Assert.Equal(rawClip.Bmti34, clip.Raw34);

            var records = EnumerateFrameRecords(action);
            var range = model.GetClipRange(clipIndex);
            var player = new AnimationPlayer(
                new BileRawImageReader().Read(bytes, output).SemanticDocument, atlas, action.Name);
            for (int frame = 0; frame < records.Length; frame++)
            {
                var segment = model.KeySegments[range.KeySegmentStart + frame];
                Assert.Equal(frame, segment.FrameMarker);
                Assert.Equal(Math.Max(1, records[frame].Length), segment.ChildCount);
                if (records[frame].Length == 0)
                {
                    var nullRef = model.ChildReferences[checked((int)segment.RawChildStart)];
                    Assert.Equal(-1, nullRef.ChildClipIndex);
                    Assert.Equal(0, nullRef.ElementIndex);
                }
                for (int slot = 0; slot < records[frame].Length; slot++)
                {
                    var record = records[frame][slot];
                    var reference = model.ChildReferences[checked((int)segment.RawChildStart + slot)];
                    Assert.Equal(record.Draw.Sprite, model.Clips[reference.ChildClipIndex].Name);
                    var element = model.Elements[reference.ElementIndex];
                    var expectedRaw = elementWords[record.Identity];
                    Assert.Equal(expectedRaw.Bele24, element.Raw24);
                    Assert.Equal(expectedRaw.Bele28, element.Raw28);
                }

                Assert.Equal(frame, player.CurrentFrame);
                var sample = player.Sample(Affine2D.Identity, PackedColour.White);
                Assert.Equal(records[frame].Length, sample.DrawCommands.Length);
                if (records[frame].Length == 0)
                    Assert.Equal("NULL_CHILD_CLIP", Assert.Single(sample.Diagnostics).Code);
                else
                    Assert.Empty(sample.Diagnostics);
                for (int slot = 0; slot < records[frame].Length; slot++)
                {
                    var expected = records[frame][slot].Draw;
                    var actual = sample.DrawCommands[slot];
                    Assert.Equal(expected.Sprite, actual.ClipName);
                    Assert.Equal(expected.Affine, actual.WorldAffine);
                    Assert.Equal(expected.Colour, actual.Colour);
                    var sprite = atlas.FramesByName[expected.Sprite + ".png"];
                    Assert.Equal(-sprite.Width / 2f, actual.LocalGeometry.Left);
                    Assert.Equal(-sprite.Height / 2f, actual.LocalGeometry.Top);
                    Assert.Equal((float)sprite.Width, actual.LocalGeometry.Width);
                    Assert.Equal((float)sprite.Height, actual.LocalGeometry.Height);
                }
                var sampleJson = System.Text.Json.JsonDocument.Parse(
                    SpriteAuthoringService.SampleJson(project, action.Name, frame));
                Assert.Equal(action.Layers[0].Id, sampleJson.RootElement.GetProperty("poses")[0]
                    .GetProperty("id").GetGuid());
                player.StepFrame();
            }
            Assert.True(player.IsActive);
            Assert.Equal(0, player.CurrentFrame);
            var loop = player.Sample(Affine2D.Identity, PackedColour.White);
            Assert.Equal(records[0].Select(x => x.Draw).ToArray(),
                loop.DrawCommands.Select(d => new ResearchSpriteDraw(d.ClipName, d.WorldAffine, d.Colour)).ToArray());
        }
        foreach (var header in bindings.SectionHeaders)
            Assert.Equal(header.Value, model.SectionLayout.Single(s => s.Name == header.Key).RawHeaderValue);
        Assert.Equal(bytes, new BileStructuredRebuilder().Rebuild(model));
    }

    [Fact]
    public void EditedProjectRetainsStableIdentityAndRequiresExplicitOpaqueRebindForStructuralChanges()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wc4-bile-identity-stability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var created = CreateAtlas(dir);
            byte[] atlasXml = File.ReadAllBytes(created.Project.AtlasXml);
            byte[] atlasPng = File.ReadAllBytes(created.Project.AtlasPng);
            foreach (string image in created.Images) Assert.Equal(created.Png, File.ReadAllBytes(image));

            var project = InitialProject(created.Project);
            string projectPath = Path.Combine(dir, "identity.wc4anim.json");
            string initialHash = SpriteAuthoringService.Save(project, projectPath);
            var initial = SpriteAuthoringService.Open(projectPath);
            var initialAction = Assert.Single(initial.Actions);
            var initialBody = initialAction.Layers.Single(l => l.Id == BodyId);
            var initialArm = initialAction.Layers.Single(l => l.Id == ArmId);
            var initialTemporary = initialAction.Layers.Single(l => l.Id == TemporaryId);
            var initialBodyKey0 = initialBody.Keys.Single(k => k.Frame == 0);
            var initialBodyKey3 = initialBody.Keys.Single(k => k.Frame == 3);
            var initialArmKey0 = initialArm.Keys.Single(k => k.Frame == 0);
            var initialTemporaryKey = Assert.Single(initialTemporary.Keys);
            Assert.Equal(ActionId, initialAction.Id);
            Assert.Equal(BodyKey0Id, initialBodyKey0.Id);
            Assert.Equal(BodyKey3Id, initialBodyKey3.Id);
            Assert.Equal(ArmKey0Id, initialArmKey0.Id);
            Assert.Equal(TemporaryKeyId, initialTemporaryKey.Id);

            var oldBindings = ExplicitlyRebindCurrentRecords(initial, created.Atlas);
            string oldOutput = Path.Combine(dir, "before-edit.bin");
            ExportNew(oldOutput, initial, created.Atlas, created.Width, created.Height, oldBindings);
            byte[] oldBytes = File.ReadAllBytes(oldOutput);
            AssertExportBindingsAndPreview(oldBytes, oldOutput, initial, created.Atlas,
                created.Width, created.Height, oldBindings);

            // Actual authoring mutations: reorder, position edit, keyframe move,
            // key addition, key deletion, layer deletion and layer addition.
            var action = initialAction;
            var body = initialBody;
            var arm = initialArm;
            var temporary = initialTemporary;
            SpriteEditCommands.MoveLayer(action, arm, 1);
            SpriteTimelineAuthoringProject.SetKey(body,
                new(initialBodyKey0.Frame, initialBodyKey0.Pose with { X = 12, Y = 23 }));
            SpriteEditCommands.MoveKey(action, body, initialBodyKey3, 4);
            SpriteTimelineAuthoringProject.SetKey(body, new(2, new("body", X: 21, Y: 31)));
            var addedBodyKey = body.Keys.Single(k => k.Frame == 2);
            SpriteTimelineAuthoringProject.SetKey(body,
                new(2, addedBodyKey.Pose with { X = 22, Y = 32 }));
            SpriteEditCommands.DeleteKey(arm, 0);
            SpriteEditCommands.DeleteLayer(action, temporary);
            var spark = SpriteEditCommands.AddLayer(action, "spark", 2);
            spark.Name = "Spark";
            action.Name = "march_edited";

            string updatedHash = SpriteAuthoringService.Save(initial, projectPath, initialHash);
            var reopened = SpriteAuthoringService.Open(projectPath);
            var reopenedAction = Assert.Single(reopened.Actions);
            var reopenedBody = reopenedAction.Layers.Single(l => l.Id == BodyId);
            var reopenedArm = reopenedAction.Layers.Single(l => l.Id == ArmId);
            var reopenedSpark = Assert.Single(reopenedAction.Layers, l => l.Name == "Spark");
            Assert.Equal(ActionId, reopenedAction.Id);
            Assert.Equal(BodyId, reopenedBody.Id);
            Assert.Equal(ArmId, reopenedArm.Id);
            Assert.Equal(spark.Id, reopenedSpark.Id);
            Assert.DoesNotContain(reopenedAction.Layers, l => l.Id == TemporaryId);
            Assert.Equal(BodyKey0Id, reopenedBody.Keys.Single(k => k.Frame == 0).Id);
            Assert.Equal(BodyKey3Id, reopenedBody.Keys.Single(k => k.Frame == 4).Id);
            Assert.Equal(addedBodyKey.Id, reopenedBody.Keys.Single(k => k.Frame == 2).Id);
            Assert.DoesNotContain(reopenedArm.Keys, k => k.Id == ArmKey0Id);
            Assert.Equal(ArmKey4Id, reopenedArm.Keys.Single().Id);
            Assert.Equal(2, reopenedAction.Layers.IndexOf(reopenedSpark));
            Assert.NotEqual(initialHash, updatedHash);

            // The old binding set is now stale and incomplete. It must not
            // silently slide values by list order, frame number or draw slot.
            string refused = Path.Combine(dir, "refused.bin");
            var mismatch = Assert.Throws<InvalidDataException>(() =>
                ExportNew(refused, reopened, created.Atlas, created.Width, created.Height, oldBindings));
            Assert.Contains("BELE identity map mismatch", mismatch.Message);
            Assert.Contains("missing=", mismatch.Message);
            Assert.Contains("stale=", mismatch.Message);
            Assert.False(File.Exists(refused));

            // Duplicate explicit mappings are ambiguous even if their values differ.
            var firstBinding = oldBindings.Elements[0];
            var duplicateBinding = oldBindings with
            {
                Elements = oldBindings.Elements.Concat([
                    new KeyValuePair<DrawIdentity, ElementOpaqueWords>(firstBinding.Key,
                        new(firstBinding.Value.Bele24 ^ 0x00FF00FF, firstBinding.Value.Bele28 ^ 0x0000FFFF))
                ]).ToList()
            };
            Assert.Contains("Duplicate BELE binding identity",
                Assert.Throws<InvalidDataException>(() => CompileResearchOnly(
                    initial, created.Atlas, created.Width, created.Height, duplicateBinding)).Message);

            // Explicitly rebind the exact edited identities; this is a test
            // fixture operation, not a production UI or default initializer.
            var rebound = ExplicitlyRebindCurrentRecords(reopened, created.Atlas);
            string output = Path.Combine(dir, "after-edit.bin");
            ExportNew(output, reopened, created.Atlas, created.Width, created.Height, rebound);
            byte[] bytes = File.ReadAllBytes(output);
            Assert.Equal(bytes, CompileResearchOnly(reopened, created.Atlas, created.Width, created.Height, rebound));
            AssertExportBindingsAndPreview(bytes, output, reopened, created.Atlas,
                created.Width, created.Height, rebound);
            Assert.NotEqual(oldBytes, bytes);

            // Reordering layers again changes draw-slot order but not identity bindings.
            var beforeOrder = reopenedAction.Layers.Select(l => l.Id).ToArray();
            SpriteEditCommands.MoveLayer(reopenedAction, reopenedSpark, -1);
            Assert.NotEqual(beforeOrder, reopenedAction.Layers.Select(l => l.Id).ToArray());
            string movedHash = SpriteAuthoringService.Save(reopened, projectPath, updatedHash);
            var reordered = SpriteAuthoringService.Open(projectPath);
            var reorderedBytes = CompileResearchOnly(reordered, created.Atlas, created.Width, created.Height, rebound);
            Assert.NotEqual(bytes, reorderedBytes);
            AssertExportBindingsAndPreview(reorderedBytes, output, reordered, created.Atlas,
                created.Width, created.Height, rebound);
            Assert.NotEqual(updatedHash, movedHash);

            Assert.Equal(atlasXml, File.ReadAllBytes(created.Project.AtlasXml));
            Assert.Equal(atlasPng, File.ReadAllBytes(created.Project.AtlasPng));
            foreach (string image in created.Images) Assert.Equal(created.Png, File.ReadAllBytes(image));
            log.WriteLine($"Identity research export: bytes={bytes.Length}, sha256={Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}");
            log.WriteLine("Action/layer/key IDs survived save/reopen; frame move and X/Y edit retained key identity; layer/key additions/deletions and timeline expansion rejected stale raw bindings; explicit rebind restored export; layer reorder preserved all five opaque-field associations; production=NoGo");
        }
        finally { Directory.Delete(dir, true); }
    }

    // Adapter for this isolated research compiler only. It consumes the
    // very same bounded ledger parser and context matcher as WPF, and never
    // falls back to the old test's identity-only synthetic word generator.
    // The extra Raw30 and header words are explicit fixture inputs, outside
    // the five-word review schema. No production entry point uses this.
    private static string ReviewId(DrawIdentity id) =>
        FormattableString.Invariant($"element:{id.ActionId:N}/{id.LayerId:N}/{id.KeyId:N}/{id.SampleFrame}");

    private static string ReviewId(ClipIdentity id) => id.Kind == "action"
        ? $"clip:action:{id.ActionId:N}" : "clip:sprite:" + id.SpriteName + ".png";

    private static Bindings ReadReviewedBindings(
        SpriteTimelineAuthoringProject project, TextureAtlas atlas, string reviewPath,
        Dictionary<ClipIdentity, uint> explicitRaw30, Dictionary<string, uint> explicitHeaders)
    {
        var review = new OpaqueBindingReview(project);
        review.Load(reviewPath);
        if (!review.Complete)
            throw new InvalidDataException("Unreviewed or stale authored context; explicit rebind required.");
        var rows = review.Rows().ToDictionary(r => r.Identity, StringComparer.Ordinal);
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        uint[] Words(string id, int count)
        {
            if (!rows.TryGetValue(id, out var row) || row.State != "匹配" ||
                row.Previous is null || row.Previous.Words.Length != count || !consumed.Add(id))
                throw new InvalidDataException("Missing or ambiguous reviewed record: " + id);
            return row.Previous.Words.Select(w => Convert.ToUInt32(w, 16)).ToArray();
        }
        var nullWords = Words("element:null", 2);
        var draws = project.Actions.SelectMany(EnumerateFrameRecords).SelectMany(x => x)
            .Select(x => x.Identity).ToArray();
        var clips = atlas.Frames.Select(f => SpriteClip(f.Name[..^4]))
            .Concat(project.Actions.Select(a => ActionClip(a.Id))).ToArray();
        RequireExactIdentities(clips.ToHashSet(), explicitRaw30, "Explicit auxiliary Raw30");
        var elements = draws.Select(id =>
        {
            uint[] w = Words(ReviewId(id), 2);
            return new KeyValuePair<DrawIdentity, ElementOpaqueWords>(id, new(w[0], w[1]));
        }).ToList();
        var clipWords = clips.Select(id =>
        {
            uint[] w = Words(ReviewId(id), 3);
            return new KeyValuePair<ClipIdentity, ClipWords>(id, new(w[0], w[1], explicitRaw30[id], w[2]));
        }).ToList();
        if (consumed.Count != rows.Count)
            throw new InvalidDataException("Unused reviewed identity.");
        return new(elements, clipWords, new(nullWords[0], nullWords[1]), explicitHeaders);
    }

    [Fact]
    public void ReviewedSidecarIsRequiredAndUnchangedBmtiRecordsSurviveSameLayoutPoseEdit()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wc4-reviewed-bile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string P(string name) => Path.Combine(dir, name);
            var created = CreateAtlas(dir);
            var project = InitialProject(created.Project);
            // A second action is intentionally untouched by the first action's edit.
            project.Actions.Add(new SpriteAction
            {
                Id = Guid.Parse("10000000-0000-0000-0000-000000000002"),
                Name = "idle", FrameCount = 2,
                Layers = [new SpriteLayer
                {
                    Id = Guid.Parse("20000000-0000-0000-0000-000000000004"), Name = "Idle",
                    Keys = [new SpriteKey(0, new("body", X: -7, Y: 11))
                    { Id = Guid.Parse("30000000-0000-0000-0000-000000000006") }]
                }]
            });
            string beforeProject = P("before.wc4anim.json"), afterProject = P("after.wc4anim.json");
            SpriteAuthoringService.Save(project, beforeProject);
            var before = SpriteAuthoringService.Open(beforeProject);
            var initialPlan = SpriteAuthoringService.Plan(before);
            var fixture = ExplicitlyRebindCurrentRecords(before, created.Atlas);
            var aux = fixture.Clips.ToDictionary(p => p.Key, p => p.Value.Raw30);
            // The old test supplies explicit synthetic words; none is inferred
            // from the field name, donor, or current native record ordinal.
            var words = new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["element:null"] = [fixture.NullElement.Bele24.ToString("X8"), fixture.NullElement.Bele28.ToString("X8")]
            };
            foreach (var e in fixture.Elements)
                words.Add(ReviewId(e.Key), [e.Value.Bele24.ToString("X8"), e.Value.Bele28.ToString("X8")]);
            foreach (var c in fixture.Clips)
                words.Add(ReviewId(c.Key), [c.Value.Bmti10.ToString("X8"), c.Value.Bmti14.ToString("X8"), c.Value.Bmti34.ToString("X8")]);
            var review = new OpaqueBindingReview(before);
            Assert.Equal(words.Keys.Order(), review.Rows().Select(r => r.Identity).Order());
            foreach (var entry in words) review.Bind(entry.Key, entry.Value);
            Assert.True(review.Complete);
            string ledger = P("before.wc4raw.json");
            review.SaveNew(ledger);
            byte[] ledgerBytes = File.ReadAllBytes(ledger);
            byte[] beforeProjectBytes = File.ReadAllBytes(beforeProject);
            byte[] xml = File.ReadAllBytes(before.AtlasXml), png = File.ReadAllBytes(before.AtlasPng);

            // Read the saved sidecar at the compile boundary, not an in-memory
            // synthetic fallback. Atlas is independently verified for the test.
            byte[] ExportReviewed(string output, SpriteTimelineAuthoringProject p, string sidecar,
                Dictionary<ClipIdentity, uint>? auxiliary = null)
            {
                var (atlas, width, height) = SpriteAuthoringService.ReadVerifiedAtlas(p);
                var bound = ReadReviewedBindings(p, atlas, sidecar, auxiliary ?? aux, fixture.SectionHeaders);
                ExportNew(output, p, atlas, width, height, bound);
                byte[] bytes = File.ReadAllBytes(output);
                AssertExportBindingsAndPreview(bytes, output, p, atlas, width, height, bound);
                var model = BileStructuralModel.Import(new BileRawImageReader().Read(bytes, output));
                Assert.Equal(bound.NullElement.Bele24, model.Elements[0].Raw24);
                Assert.Equal(bound.NullElement.Bele28, model.Elements[0].Raw28);
                Assert.Equal(bytes, CompileResearchOnly(p, atlas, width, height, bound));
                return bytes;
            }

            string refused = P("refused.bin");
            Assert.Throws<FileNotFoundException>(() => ExportReviewed(refused, before, P("absent.wc4raw.json")));
            Assert.False(File.Exists(refused));
            var partial = new OpaqueBindingReview(before);
            partial.Bind("element:null", words["element:null"]);
            string partialPath = P("partial.wc4raw.json"); partial.SaveNew(partialPath);
            Assert.Throws<InvalidDataException>(() => ExportReviewed(refused, before, partialPath));
            Assert.False(File.Exists(refused));
            var missingAux = new Dictionary<ClipIdentity, uint>(aux);
            missingAux.Remove(aux.Keys.First());
            Assert.Throws<InvalidDataException>(() => ExportReviewed(refused, before, ledger, missingAux));
            Assert.False(File.Exists(refused));
            var duplicate = JsonNode.Parse(File.ReadAllText(ledger))!.AsObject();
            var entries = duplicate["Entries"]!.AsArray();
            entries.Add(entries[0]!.DeepClone());
            string duplicatePath = P("duplicate.wc4raw.json");
            File.WriteAllText(duplicatePath, duplicate.ToJsonString());
            Assert.Throws<InvalidDataException>(() => ExportReviewed(refused, before, duplicatePath));
            Assert.False(File.Exists(refused));

            byte[] baseline = ExportReviewed(P("before.bin"), before, ledger);
            var edited = SpriteAuthoringService.Open(beforeProject);
            var body = edited.Actions[0].Layers.Single(l => l.Id == BodyId);
            SpriteTimelineAuthoringProject.SetKey(body, new(0, body.Keys[0].Pose with { X = 13, Y = 21 }, true));
            SpriteAuthoringService.Save(edited, afterProject);
            var after = SpriteAuthoringService.Open(afterProject);
            byte[] afterProjectBytes = File.ReadAllBytes(afterProject);
            var newPlan = SpriteAuthoringService.Plan(after);
            // All record counts and identities are the same. Context still
            // changes, so mere identity match must not authorize reuse.
            Assert.Equal(initialPlan.Actions.Select(a => a.Frames.Select(f => f.Count).ToArray()).SelectMany(a => a),
                newPlan.Actions.Select(a => a.Frames.Select(f => f.Count).ToArray()).SelectMany(a => a));
            var diff = new OpaqueBindingReview(after);
            diff.Load(ledger);
            var rows = diff.Rows();
            Assert.Equal(words.Keys.Order(), rows.Select(r => r.Identity).Order());
            Assert.DoesNotContain(rows, r => r.State is "缺失" or "已移除");
            var changed = rows.Where(r => r.State == "内容变化").ToArray();
            var matched = rows.Where(r => r.State == "匹配").ToArray();
            Assert.Equal(18, changed.Length); // 17 visible draws + march clip
            Assert.Equal(8, matched.Length);  // null + four sprites + idle clip + two idle draws
            Assert.All(changed, r => Assert.Contains(ActionId.ToString("N"), r.Identity));
            Assert.All(matched, r => Assert.Equal(words[r.Identity], r.Previous!.Words));
            Assert.Throws<InvalidDataException>(() => ExportReviewed(refused, after, ledger));
            Assert.False(File.Exists(refused));

            // Explicit re-entry of the previous BMTI values is deliberate for
            // this fixed-layout test. Changed BELE values are distinct explicit
            // synthetic words so readback detects an accidental old-value fallback.
            int serial = 1;
            foreach (var row in changed)
            {
                string[] reentered = row.Current!.WordCount == 3
                    ? words[row.Identity].ToArray()
                    : [(0xCA000000u + (uint)serial).ToString("X8"), (0xCB000000u + (uint)serial++).ToString("X8")];
                diff.Bind(row.Identity, reentered);
            }
            Assert.True(diff.Complete);
            string finalLedger = P("after.wc4raw.json"); diff.SaveNew(finalLedger);
            byte[] finalLedgerBytes = File.ReadAllBytes(finalLedger);
            byte[] candidate = ExportReviewed(P("after.bin"), after, finalLedger);
            Assert.NotEqual(baseline, candidate);
            var reader = new BileRawImageReader();
            var oldImage = reader.Read(baseline, "<before>");
            var newImage = reader.Read(candidate, "<after>");
            Assert.Equal(1692, oldImage.Size);
            Assert.Equal(oldImage.Size, newImage.Size);
            Assert.Equal("5c0afb16ce12d8afb9062574b0abd18bdd6a1f042026f84d6598e04a095e5a5d", oldImage.Sha256);
            Assert.Equal("5650119b1f597f3f446347f1be7b47e658e253a4f9099f9062ddc2a1e7fddc03", newImage.Sha256);
            // Strong byte-level condition: exact same record counts/offsets
            // and unchanged BMTI full section, including all three opaque words.
            foreach (var s in oldImage.Sections)
            {
                var n = newImage.Sections.Single(x => x.Name == s.Name);
                Assert.Equal((s.Offset, s.Size, s.CountRaw), (n.Offset, n.Size, n.CountRaw));
                if (s.Name != "BELE")
                    Assert.Equal(baseline.AsSpan(s.Offset, s.Size).ToArray(),
                        candidate.AsSpan(n.Offset, n.Size).ToArray());
            }
            var bele = oldImage.Sections.Single(s => s.Name == "BELE");
            Assert.Equal(baseline.AsSpan(bele.Offset, bele.HeaderSize).ToArray(),
                candidate.AsSpan(bele.Offset, bele.HeaderSize).ToArray());
            var reopenedReview = new OpaqueBindingReview(after);
            reopenedReview.Load(finalLedger);
            Assert.True(reopenedReview.Complete);
            Assert.All(matched, r => Assert.Equal(words[r.Identity],
                reopenedReview.Rows().Single(x => x.Identity == r.Identity).Previous!.Words));

            // Actual structural change generates both stale and new identity
            // records. A same-name replacement layer cannot silently reuse words.
            var structural = SpriteAuthoringService.Open(afterProject);
            var removed = structural.Actions[0].Layers.Single(l => l.Id == TemporaryId);
            SpriteEditCommands.DeleteLayer(structural.Actions[0], removed);
            SpriteEditCommands.AddLayer(structural.Actions[0], "temporary", 1);
            var structuralDiff = new OpaqueBindingReview(structural);
            structuralDiff.Load(finalLedger);
            Assert.Contains(structuralDiff.Rows(), r => r.State == "已移除");
            Assert.Contains(structuralDiff.Rows(), r => r.State == "缺失");
            Assert.Throws<InvalidDataException>(() => ExportReviewed(refused, structural, finalLedger));
            Assert.False(File.Exists(refused));

            // A changed on-disk atlas is rejected before the binding adapter
            // or writer runs. Only an owned test input is modified/restored.
            try
            {
                File.AppendAllText(after.AtlasXml, " ");
                Assert.Throws<InvalidDataException>(() => ExportReviewed(refused, after, finalLedger));
                Assert.False(File.Exists(refused));
            }
            finally { File.WriteAllBytes(after.AtlasXml, xml); }
            Assert.Equal(beforeProjectBytes, File.ReadAllBytes(beforeProject));
            Assert.Equal(afterProjectBytes, File.ReadAllBytes(afterProject));
            Assert.Equal(ledgerBytes, File.ReadAllBytes(ledger));
            Assert.Equal(finalLedgerBytes, File.ReadAllBytes(finalLedger));
            Assert.Equal(xml, File.ReadAllBytes(after.AtlasXml));
            Assert.Equal(png, File.ReadAllBytes(after.AtlasPng));
            foreach (string input in created.Images) Assert.Equal(created.Png, File.ReadAllBytes(input));
            log.WriteLine($"Reviewed research round-trip: bytes={candidate.Length}, before={Convert.ToHexString(SHA256.HashData(baseline)).ToLowerInvariant()}, after={Convert.ToHexString(SHA256.HashData(candidate)).ToLowerInvariant()}");
            var bmti = newImage.Sections.Single(s => s.Name == "BMTI");
            log.WriteLine($"BMTI records={bmti.CountRaw}, sectionBytes={bmti.Size}, sha256={Convert.ToHexString(SHA256.HashData(candidate.AsSpan(bmti.Offset, bmti.Size))).ToLowerInvariant()}");
            log.WriteLine($"Review matched={matched.Length}, changed={changed.Length}; all BMTI section bytes unchanged; absent/partial/duplicate/stale/changed/aux/atlas inputs refused; production=NoGo");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void LegacyProjectsAcquireStableIdsAndClonesReceiveNewIdentities()
    {
        var action = new SpriteAction
        {
            Name = "legacy", FrameCount = 2,
            Layers = [new SpriteLayer { Name = "body", Keys = [new(0, new("body"))] }]
        };
        var project = new SpriteTimelineAuthoringProject { Actions = [action] };
        var json = JsonNode.Parse(project.Serialize())!.AsObject();
        json["Actions"]![0]!.AsObject().Remove("Id");
        json["Actions"]![0]!["Layers"]![0]!.AsObject()["Keys"]![0]!.AsObject().Remove("Id");
        var migrated = SpriteTimelineAuthoringProject.Deserialize(json.ToJsonString());
        var migratedAction = Assert.Single(migrated.Actions);
        var migratedLayer = Assert.Single(migratedAction.Layers);
        var migratedKey = Assert.Single(migratedLayer.Keys);
        Assert.NotEqual(Guid.Empty, migratedAction.Id);
        Assert.NotEqual(Guid.Empty, migratedLayer.Id);
        Assert.NotEqual(Guid.Empty, migratedKey.Id);
        string persisted = migrated.Serialize();
        var reopened = SpriteTimelineAuthoringProject.Deserialize(persisted);
        Assert.Equal(migratedAction.Id, reopened.Actions[0].Id);
        Assert.Equal(migratedLayer.Id, reopened.Actions[0].Layers[0].Id);
        Assert.Equal(migratedKey.Id, reopened.Actions[0].Layers[0].Keys[0].Id);

        var atlasAttrs = new Dictionary<string, string>().ToFrozenDictionary();
        var atlas = new TextureAtlas("atlas.xml", "atlas.png", "atlas.png",
            System.Collections.Immutable.ImmutableArray.Create(
                new AtlasFrame(0, "body.png", 0, 0, 2, 2, 0, 0, atlasAttrs)));
        var duplicateLayer = SpriteEditCommands.DuplicateLayer(reopened.Actions[0], reopened.Actions[0].Layers[0]);
        Assert.NotEqual(reopened.Actions[0].Layers[0].Id, duplicateLayer.Id);
        Assert.NotEqual(reopened.Actions[0].Layers[0].Keys[0].Id, duplicateLayer.Keys[0].Id);
        var duplicateAction = SpriteEditCommands.DuplicateAction(reopened, atlas, reopened.Actions[0]);
        Assert.NotEqual(reopened.Actions[0].Id, duplicateAction.Id);
        Assert.Equal(reopened.Actions[0].Layers[0].Id, duplicateAction.Layers[0].Id);
        string stable = reopened.Serialize();
        Assert.Equal(stable, reopened.Serialize()); // serialization does not mutate stable identities
    }

    [Fact]
    public void DuplicateAuthoringIdentityIsRejectedInsteadOfGuessing()
    {
        var project = new SpriteTimelineAuthoringProject
        {
            Actions =
            [
                new SpriteAction { Name = "a", Layers = [new SpriteLayer { Keys = [new(0, new("body")), new(1, new("body"))] }] },
                new SpriteAction { Name = "b" }
            ]
        };
        var action = project.Actions[0];
        action.Layers[0].Keys[1] = action.Layers[0].Keys[1] with { Id = action.Layers[0].Keys[0].Id };
        Assert.Throws<InvalidDataException>(() => project.Serialize());
        action.Layers[0].Keys[1] = action.Layers[0].Keys[1] with { Id = Guid.NewGuid() };
        project.Actions[1].Id = action.Id;
        Assert.Throws<InvalidDataException>(() => project.Serialize());
    }
}

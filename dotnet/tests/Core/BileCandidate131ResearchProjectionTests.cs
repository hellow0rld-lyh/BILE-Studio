// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Frozen;
using System.Collections.Immutable;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BileCandidate131ResearchProjectionTests
{
    private const uint Bele24 = 0x11223344;
    private const uint Bele28 = 0x55667788;
    private const uint Bmti10 = 0x10203040;
    private const uint Bmti14 = 0x50607080;
    private const uint Bmti34 = 0x90A0B0C0;

    private static BileStructuralModel CreateModel(int version = 4)
    {
        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
        var identity = Affine2D.Identity;
        var moved = identity with { TranslateX = 5, TranslateY = -3 };
        var sections = new[]
        {
            new BileStructuralSectionLayout("BELE", 0x11111111),
            new BileStructuralSectionLayout("BXDI", 0x22222222),
            new BileStructuralSectionLayout("BMRF", 0x33333333),
            new BileStructuralSectionLayout("BYAL", 0x44444444),
            new BileStructuralSectionLayout("BMTI", 0x55555555),
            new BileStructuralSectionLayout("BRTS", 0),
        };
        return new BileStructuralModel(version, 20, Bits(24), [], sections,
            new[]
            {
                new BileStructuralElement(identity, PackedColour.White, 0, 0, Bele24, Bele28),
                new BileStructuralElement(moved, PackedColour.White, 0, 0, 0xCAFEBABE, 0xDEADBEEF),
            },
            new[]
            {
                new BileStructuralChildReference(0, -1),
                new BileStructuralChildReference(0, 0),
                new BileStructuralChildReference(1, 0),
            },
            new[]
            {
                new BileStructuralKeySegment(0, 1, 0xA0A0A0A0),
                new BileStructuralKeySegment(0, 1, 0xB0B0B0B0),
                new BileStructuralKeySegment(1, 1, 0xC0C0C0C0),
            },
            new[]
            {
                new BileStructuralLayer(1, 0xD0D0D0D0),
                new BileStructuralLayer(2, 0xE0E0E0E0),
            },
            new[]
            {
                new BileStructuralClip(0, 0, "body", Bits(-6), Bits(-4), Bmti10, Bmti14,
                    1, 1, 1, 1, 1, 0xAABBCCDD, 0xABCDEF01, Bmti34),
                new BileStructuralClip(1, 5, "action", 0, 0, 0x31415926, 0x27182818,
                    0, 2, 1, 2, 2, 0xDDCCBBAA, 0x0BADF00D, 0x76543210),
            },
            "body\0action\0"u8.ToArray());
    }

    private static BileStructuralModel ChangeOpaqueWord(BileStructuralModel source, string field, uint value)
    {
        var elements = source.Elements.ToArray();
        var clips = source.Clips.ToArray();
        switch (field)
        {
            case "BELE+0x24": elements[0] = elements[0] with { Raw24 = value }; break;
            case "BELE+0x28": elements[0] = elements[0] with { Raw28 = value }; break;
            case "BMTI+0x10": clips[0] = clips[0] with { Raw10 = value }; break;
            case "BMTI+0x14": clips[0] = clips[0] with { Raw14 = value }; break;
            case "BMTI+0x34": clips[0] = clips[0] with { Raw34 = value }; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
        return new BileStructuralModel(source.Version, source.SectionOffset, source.FramesPerSecondBits,
            source.PrefixPadding, source.SectionLayout, elements, source.ChildReferences,
            source.KeySegments, source.Layers, clips, source.StringPool);
    }

    private static TextureAtlas Atlas() => new("synthetic.xml", "synthetic.png", "synthetic.png",
        ImmutableArray.Create(new AtlasFrame(0, "body.png", 0, 0, 12, 8, 0, 0,
            new Dictionary<string, string>().ToFrozenDictionary())));

    private static string Preview(byte[] bytes)
    {
        var image = new BileRawImageReader().Read(bytes, "<synthetic-candidate-131>");
        var player = new AnimationPlayer(image.SemanticDocument, Atlas(), "action");
        var sample = player.Sample(Affine2D.Identity, PackedColour.White);
        Assert.Empty(sample.Diagnostics);
        Assert.Single(sample.DrawCommands);
        return string.Join("\n", sample.DrawCommands.Select(draw => string.Join("|",
            draw.DrawIndex, draw.ClipName, draw.ClipIndex, draw.TexturePath, string.Join(",", draw.Path),
            draw.AtlasFrame.Name, draw.AtlasFrame.X, draw.AtlasFrame.Y, draw.AtlasFrame.Width, draw.AtlasFrame.Height,
            draw.LocalGeometry, draw.WorldAffine, draw.Colour.Raw,
            draw.ParentLayerIndex, draw.ParentSegmentIndex, draw.ParentElementIndex)));
    }

    private static BileStructuralModel Reopen(byte[] bytes)
    {
        var image = new BileRawImageReader().Read(bytes, "<synthetic-candidate-131>");
        return BileStructuralModel.Import(image);
    }

    [Fact]
    public void Candidate131ProjectionDerivesOnlyCumulativeBMTILayerStartsAndRoundTripsPreview()
    {
        var source = CreateModel();
        var originalStarts = source.Clips.Select(c => c.RawLayerStart).ToArray();
        var originalUnknown = (source.Elements[0].Raw24, source.Elements[0].Raw28,
            source.Clips[0].Raw10, source.Clips[0].Raw14, source.Clips[0].Raw34);
        var originalBytes = new BileStructuredRebuilder().Rebuild(source);
        var expectedPreview = Preview(originalBytes);

        var projected = BileCandidate131ResearchProjection.WithDerivedBMTILayerStarts(source);
        Assert.Equal(originalStarts, source.Clips.Select(c => c.RawLayerStart).ToArray());
        Assert.Equal(new uint[] { 0, 1 }, projected.Clips.Select(c => c.RawLayerStart).ToArray());
        Assert.Equal(originalUnknown, (projected.Elements[0].Raw24, projected.Elements[0].Raw28,
            projected.Clips[0].Raw10, projected.Clips[0].Raw14, projected.Clips[0].Raw34));
        Assert.Equal(source.SectionLayout, projected.SectionLayout);
        Assert.Equal(source.KeySegments, projected.KeySegments);
        Assert.Equal(source.Layers, projected.Layers);

        byte[] candidate = new BileStructuredRebuilder().Rebuild(projected);
        string root = Path.Combine(Path.GetTempPath(), "wc4-bile-layer-start-projection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "synthetic.bin");
            File.WriteAllBytes(path, candidate);
            var reopened = Reopen(File.ReadAllBytes(path));
            Assert.Equal(new uint[] { 0, 1 }, reopened.Clips.Select(c => c.RawLayerStart).ToArray());
            Assert.Equal(originalUnknown, (reopened.Elements[0].Raw24, reopened.Elements[0].Raw28,
                reopened.Clips[0].Raw10, reopened.Clips[0].Raw14, reopened.Clips[0].Raw34));
            Assert.Equal(expectedPreview, Preview(File.ReadAllBytes(path)));
            Assert.Equal(candidate, new BileStructuredRebuilder().Rebuild(reopened));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void EachOfFiveOpaqueWordsIsIndependentlyPreservedAcrossDonorFreeExportReopenAndPreview()
    {
        var baseline = CreateModel();
        var baselineBytes = new BileStructuredRebuilder().Rebuild(
            BileCandidate131ResearchProjection.WithDerivedBMTILayerStarts(baseline));
        var expectedPreview = Preview(baselineBytes);
        var rebuilder = new BileStructuredRebuilder();
        string root = Path.Combine(Path.GetTempPath(), "wc4-bile-opaque-matrix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string[] fields = ["BELE+0x24", "BELE+0x28", "BMTI+0x10", "BMTI+0x14", "BMTI+0x34"];
            uint[] values = [0, 0x11223344, 0xA5C39E71];
            int caseIndex = 0;
            foreach (string field in fields)
            foreach (uint value in values)
            {
                var model = ChangeOpaqueWord(CreateModel(), field, value);
                var projected = BileCandidate131ResearchProjection.WithDerivedBMTILayerStarts(model);
                byte[] output = rebuilder.Rebuild(projected);
                Assert.Equal(output, rebuilder.Rebuild(projected));
                string path = Path.Combine(root, $"case-{caseIndex++:00}.bin");
                File.WriteAllBytes(path, output);
                var reopened = Reopen(File.ReadAllBytes(path));
                Assert.Equal(new uint[] { 0, 1 }, reopened.Clips.Select(c => c.RawLayerStart).ToArray());
                Assert.Equal(value, field switch
                {
                    "BELE+0x24" => reopened.Elements[0].Raw24,
                    "BELE+0x28" => reopened.Elements[0].Raw28,
                    "BMTI+0x10" => reopened.Clips[0].Raw10,
                    "BMTI+0x14" => reopened.Clips[0].Raw14,
                    "BMTI+0x34" => reopened.Clips[0].Raw34,
                    _ => throw new ArgumentOutOfRangeException(nameof(field)),
                });
                var expectedWords = (Bele24, Bele28, Bmti10, Bmti14, Bmti34);
                expectedWords = field switch
                {
                    "BELE+0x24" => (value, Bele28, Bmti10, Bmti14, Bmti34),
                    "BELE+0x28" => (Bele24, value, Bmti10, Bmti14, Bmti34),
                    "BMTI+0x10" => (Bele24, Bele28, value, Bmti14, Bmti34),
                    "BMTI+0x14" => (Bele24, Bele28, Bmti10, value, Bmti34),
                    "BMTI+0x34" => (Bele24, Bele28, Bmti10, Bmti14, value),
                    _ => throw new ArgumentOutOfRangeException(nameof(field)),
                };
                Assert.Equal(expectedWords, (reopened.Elements[0].Raw24, reopened.Elements[0].Raw28,
                    reopened.Clips[0].Raw10, reopened.Clips[0].Raw14, reopened.Clips[0].Raw34));
                Assert.Equal(expectedPreview, Preview(File.ReadAllBytes(path)));
            }
            Assert.Equal(15, caseIndex);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CumulativeStartsChangeOnlyThreeIndexWordsAndPreserveBothPreviewFrames()
    {
        var source = CreateModel();
        var writer = new BileStructuredRebuilder();
        byte[] before = writer.Rebuild(source);
        var projected = BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(source);
        byte[] output = writer.Rebuild(projected);
        var image = new BileRawImageReader().Read(before, "<synthetic-source>");
        // Derive a separate byte oracle from the authored fixture's explicit counts.
        byte[] expected = before.ToArray();
        foreach (var (name, stride, offset, starts) in new[]
        {
            ("BMRF", 8, 4, new uint[] { 0, 1, 2 }),
            ("BYAL", 8, 4, new uint[] { 0, 1 }),
            ("BMTI", 56, 44, new uint[] { 0, 1 }),
        })
        {
            int payload = image.Sections.Single(s => s.Name == name).PayloadOffset;
            for (int i = 0; i < starts.Length; i++)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
                    expected.AsSpan(payload + i * stride + offset, 4), starts[i]);
        }
        Assert.Equal(expected, output);
        Assert.Equal(before, writer.Rebuild(source));
        Assert.Equal(output, writer.Rebuild(
            BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(projected)));

        string root = Path.Combine(Path.GetTempPath(), "wc4-bile-starts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "synthetic.bin");
            using (var stream = new FileStream(path, FileMode.CreateNew))
                stream.Write(output);
            byte[] reopened = File.ReadAllBytes(path);
            Assert.Equal(output, writer.Rebuild(Reopen(reopened)));
            foreach (byte[] bytes in new[] { before, reopened })
            {
                var document = new BileRawImageReader().Read(bytes, "<synthetic-preview>").SemanticDocument;
                var player = new AnimationPlayer(document, Atlas(), "action");
                for (int frame = 0; frame < 3; frame++)
                {
                    var sample = player.Sample(Affine2D.Identity, PackedColour.White);
                    Assert.Empty(sample.Diagnostics);
                    var draw = Assert.Single(sample.DrawCommands);
                    Assert.Equal("body", draw.ClipName);
                    Assert.Equal(frame == 1 ? 5f : 0f, draw.WorldAffine.TranslateX);
                    Assert.Equal(frame == 1 ? -3f : 0f, draw.WorldAffine.TranslateY);
                    Assert.Equal(-6f, draw.LocalGeometry.Left);
                    Assert.Equal(-4f, draw.LocalGeometry.Top);
                    player.StepFrame();
                }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CumulativeStartsUseCountsNotRecordOrdinalsAndDoNotResetAtClipBoundaries()
    {
        var source = CreateModel();
        // Body has no layers; action has two layers, the latter empty.
        // First segment has two references, the next has none.
        source.ChildReferences.RemoveAt(0);
        source.KeySegments.RemoveAt(0);
        source.KeySegments[0] = source.KeySegments[0] with { ChildCount = 2 };
        source.KeySegments[1] = source.KeySegments[1] with { ChildCount = 0 };
        source.Layers.RemoveAt(0);
        source.Layers.Add(new BileStructuralLayer(0, 0x12345678));
        source.Clips[0] = source.Clips[0] with
        {
            LayerCount = 0, TotalKeySegmentCount = 0, TotalChildReferenceCount = 0,
        };
        source.Clips[1] = source.Clips[1] with { LayerCount = 2 };
        var projected = BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(source);
        Assert.Equal(new uint[] { 0, 2 }, projected.KeySegments.Select(s => s.RawChildStart).ToArray());
        Assert.Equal(new uint[] { 0, 2 }, projected.Layers.Select(l => l.RawKeySegmentStart).ToArray());
        Assert.Equal(new uint[] { 0, 0 }, projected.Clips.Select(c => c.RawLayerStart).ToArray());
        Assert.Equal(0xB0B0B0B0u, source.KeySegments[0].RawChildStart);
        Assert.Equal(0x12345678u, source.Layers[1].RawKeySegmentStart);
    }

    [Fact]
    public void CumulativeStartsRejectInvalidClosure()
    {
        var source = CreateModel();
        source.KeySegments[0] = source.KeySegments[0] with { ChildCount = 2 };
        Assert.Throws<InvalidDataException>(() =>
            BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(source));
        Assert.Throws<InvalidDataException>(() =>
            BileCandidate131ResearchProjection.WithDerivedCumulativeStarts(CreateModel(version: 3)));
    }

    [Fact]
    public void Candidate131ProjectionRefusesUnqualifiedVersionThree()
    {
        Assert.Throws<InvalidDataException>(() =>
            BileCandidate131ResearchProjection.WithDerivedBMTILayerStarts(CreateModel(version: 3)));
    }
}

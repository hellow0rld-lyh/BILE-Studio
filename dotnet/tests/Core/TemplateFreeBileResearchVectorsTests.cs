// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Frozen;
using System.Collections.Immutable;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;
using Xunit;

namespace WC4.AnimationStudio.Tests;

/// <summary>
/// Synthetic, in-memory evidence only. No original resource or donor profile is read.
/// Raw words are deliberately varied test inputs, NOT native initialization defaults.
/// Never expose this model factory as a product export path.
/// </summary>
public sealed class TemplateFreeBileResearchVectorsTests
{
    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static BileStructuralModel CreateSyntheticModel(uint raw, float fps = 24)
    {
        var identity = Affine2D.Identity;
        var moved = identity with { TranslateX = 5, TranslateY = -3 };
        var white = PackedColour.White;
        // One static clip and one two-frame action, with a null closure on the leaf.
        // Counts, string offsets and cross-section starts are authored from scratch.
        return new BileStructuralModel(4, 20, Bits(fps), [],
            new[] { "BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS" }
                .Select(name => new BileStructuralSectionLayout(name, name == "BRTS" ? 0 : raw)),
            new BileStructuralElement[]
            {
                new(identity, white, 0, 0, raw, raw),
                new(moved, white, 0, 0, raw, raw),
            },
            new BileStructuralChildReference[] { new(0, -1), new(0, 0), new(1, 0) },
            new BileStructuralKeySegment[] { new(0, 1, raw), new(0, 1, raw), new(1, 1, raw) },
            new BileStructuralLayer[] { new(1, raw), new(2, raw) },
            new BileStructuralClip[]
            {
                new(0, 0, "body", Bits(-6), Bits(-4), raw, raw, 1, 1, 1, 1, 1, raw, raw, raw),
                new(1, 5, "action", 0, 0, raw, raw, 0, 2, 1, 2, 2, raw, raw, raw),
            },
            "body\0action\0"u8.ToArray());
    }

    [Theory]
    [InlineData(0u, 24f)]
    [InlineData(0x11223344u, 24f)]
    [InlineData(0u, 12f)]
    public void SyntheticStructureRebuildsAndReplaysWithoutReadingTemplate(uint raw, float fps)
    {
        var model = CreateSyntheticModel(raw, fps);
        var writer = new BileStructuredRebuilder();
        byte[] output = writer.Rebuild(model);
        Assert.Equal(output, writer.Rebuild(CreateSyntheticModel(raw, fps)));
        var readback = new BileRawImageReader().Read(output, "<synthetic-template-free>");
        Assert.Equal(output, writer.Rebuild(readback));
        var parsed = BileStructuralModel.Import(readback);
        Assert.Equal(fps, parsed.FramesPerSecond);
        Assert.All(parsed.Elements, e =>
        {
            Assert.Equal(raw, e.Raw24);
            Assert.Equal(raw, e.Raw28);
        });
        Assert.All(parsed.Clips, c =>
        {
            Assert.Equal(raw, c.Raw10);
            Assert.Equal(raw, c.Raw14);
            Assert.Equal(raw, c.Raw30);
            Assert.Equal(raw, c.Raw34);
        });
        Assert.All(parsed.KeySegments, s => Assert.Equal(raw, s.RawChildStart));
        Assert.All(parsed.Layers, l => Assert.Equal(raw, l.RawKeySegmentStart));
        Assert.All(parsed.Clips, c => Assert.Equal(raw, c.RawLayerStart));

        var atlas = new TextureAtlas("synthetic.xml", "synthetic.png", "synthetic.png",
            ImmutableArray.Create(new AtlasFrame(0, "body.png", 0, 0, 12, 8, 0, 0,
                new Dictionary<string, string>().ToFrozenDictionary())));
        var player = new AnimationPlayer(readback.SemanticDocument, atlas, "action");
        for (int frame = 0; frame < 2; frame++)
        {
            var sample = player.Sample(Affine2D.Identity, PackedColour.White);
            Assert.Empty(sample.Diagnostics);
            var draw = Assert.Single(sample.DrawCommands);
            Assert.Equal("body", draw.ClipName);
            Assert.Equal(frame == 0 ? 0f : 5f, draw.WorldAffine.TranslateX);
            Assert.Equal(frame == 0 ? 0f : -3f, draw.WorldAffine.TranslateY);
            Assert.Equal(PackedColour.White, draw.Colour);
            Assert.Equal(-6f, draw.LocalGeometry.Left);
            Assert.Equal(-4f, draw.LocalGeometry.Top);
            player.StepFrame();
        }
        Assert.Equal(0, player.CurrentFrame);
        Assert.True(player.IsActive);
    }

    [Theory]
    [InlineData("bad-reference")]
    [InlineData("bad-count")]
    [InlineData("bad-name-offset")]
    public void InvalidSyntheticStructureIsRejected(string fault)
    {
        var model = CreateSyntheticModel(0);
        switch (fault)
        {
            case "bad-reference":
                model.ChildReferences[1] = new(0, 2);
                break;
            case "bad-count":
                model.Layers[1] = model.Layers[1] with { KeySegmentCount = 3 };
                break;
            case "bad-name-offset":
                model.Clips[1] = model.Clips[1] with { StringOffset = 0 };
                break;
            default:
                throw new ArgumentException(nameof(fault));
        }
        Assert.Throws<InvalidDataException>(() => new BileStructuredRebuilder().Rebuild(model));
    }
}

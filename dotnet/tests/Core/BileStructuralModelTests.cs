// SPDX-License-Identifier: GPL-3.0-only

using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BileStructuralModelTests
{
    [Fact]
    public void ImportCapturesLayoutRecordsAndExactStringPool()
    {
        byte[] source = RawBileRoundTripTests.CreateFixture();
        BileRawImage image = new BileRawImageReader().Read(source, "model.bin");

        BileStructuralModel model = BileStructuralModel.Import(image);

        Assert.Equal(4, model.Version);
        Assert.Equal((ushort)20, model.SectionOffset);
        Assert.Equal(24f, model.FramesPerSecond);
        Assert.Empty(model.PrefixPadding);
        Assert.Equal(["BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS"],
            model.SectionLayout.Select(section => section.Name));
        Assert.Single(model.Elements);
        Assert.Single(model.ChildReferences);
        Assert.Single(model.KeySegments);
        Assert.Single(model.Layers);
        Assert.Single(model.Clips);
        Assert.Equal("root\0unused\0root\0"u8.ToArray(), model.StringPool);
        Assert.Equal(0xDEADBEEFu, model.Elements[0].Raw24);
        Assert.Equal(0xCAFEBABEu, model.Elements[0].Raw28);
        Assert.Equal(0x99AABBCCu, model.Clips[0].RawLayerStart);
        Assert.Equal(
            new BileStructuralClipRange(0, 0, 1, 0, 1, 0, 1),
            model.GetClipRange(0));
    }

    [Fact]
    public void ImportedModelRebuildsExactlyThroughTheStructuralWriter()
    {
        byte[] source = RawBileRoundTripTests.CreateFixture();
        BileStructuralModel model = BileStructuralModel.Import(
            new BileRawImageReader().Read(source, "model.bin"));

        byte[] rebuilt = new BileStructuredRebuilder().Rebuild(model, "model-rebuilt.bin");

        Assert.Equal(source, rebuilt);
    }

    [Fact]
    public void KnownFieldMutationProducesParserReadableStructuralOutput()
    {
        byte[] source = RawBileRoundTripTests.CreateFixture();
        BileStructuralModel model = BileStructuralModel.Import(
            new BileRawImageReader().Read(source, "model.bin"));
        BileStructuralElement original = model.Elements[0];
        model.Elements[0] = original with
        {
            LocalAffine = original.LocalAffine with { TranslateX = 2.0f },
        };

        byte[] rebuilt = new BileStructuredRebuilder().Rebuild(model, "model-mutated.bin");
        BileDocument parsed = new BileParser().Parse(rebuilt, "model-mutated.bin");

        Assert.NotEqual(source, rebuilt);
        Assert.Equal(2.0f, parsed.Elements[0].LocalAffine.TranslateX);
        Assert.Equal(original.Raw24, parsed.Elements[0].Raw24);
        Assert.Equal(original.Raw28, parsed.Elements[0].Raw28);
        Assert.Equal("root", parsed.Clips[0].Name);
    }

    [Fact]
    public void SegmentMarkerEqualToFrameCountRemainsAcceptedLikeTheOriginalCorpus()
    {
        BileStructuralModel model = BileStructuralModel.Import(
            new BileRawImageReader().Read(
                RawBileRoundTripTests.CreateFixture(),
                "marker-boundary.bin"));
        model.KeySegments[0] = model.KeySegments[0] with
        {
            FrameMarker = checked((ushort)model.Clips[0].FrameCount),
        };

        byte[] rebuilt = new BileStructuredRebuilder().Rebuild(model, "marker-boundary.bin");
        BileDocument parsed = new BileParser().Parse(rebuilt, "marker-boundary.bin");

        Assert.Equal((ushort)1, parsed.KeySegments[0].FrameMarker);
        Assert.Equal(1, parsed.Clips[0].FrameCount);
    }

    [Fact]
    public void InvalidCountLinkageFailsBeforeEncoding()
    {
        BileStructuralModel model = BileStructuralModel.Import(
            new BileRawImageReader().Read(
                RawBileRoundTripTests.CreateFixture(),
                "invalid-model.bin"));
        model.Layers[0] = model.Layers[0] with { KeySegmentCount = 2 };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new BileStructuredRebuilder().Rebuild(model, "invalid-model.bin"));

        Assert.Contains("segment total", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClipNameMustMatchItsStringPoolOffset()
    {
        BileStructuralModel model = BileStructuralModel.Import(
            new BileRawImageReader().Read(
                RawBileRoundTripTests.CreateFixture(),
                "invalid-name.bin"));
        model.Clips[0] = model.Clips[0] with { Name = "different" };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => model.Validate());

        Assert.Contains("does not match BRTS", exception.Message, StringComparison.Ordinal);
    }
}

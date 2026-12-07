// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BileStructuredRebuilderTests
{
    [Fact]
    public void RebuildReencodesAllFixedRecordsAndPreservesExactLayout()
    {
        byte[] source = RawBileRoundTripTests.CreateFixture();
        BileRawImage image = new BileRawImageReader().Read(source, "structured.bin");

        byte[] rebuilt = new BileStructuredRebuilder().Rebuild(image);

        Assert.Equal(source, rebuilt);
        BileDocument document = new BileParser().Parse(rebuilt, "rebuilt.bin");
        Assert.Single(document.Elements);
        Assert.Single(document.ChildReferences);
        Assert.Single(document.KeySegments);
        Assert.Single(document.Layers);
        Assert.Single(document.Clips);
        Assert.Equal(0xDEADBEEFu, document.Elements[0].Raw24);
        Assert.Equal(0xCAFEBABEu, document.Elements[0].Raw28);
        Assert.Equal(0x11223344u, document.KeySegments[0].RawChildStart);
        Assert.Equal(0x55667788u, document.Layers[0].RawKeySegmentStart);
        Assert.Equal(0x99AABBCCu, document.Clips[0].RawLayerStart);
    }

    [Fact]
    public void ValidateReportsParserValidatedExactIdentity()
    {
        BileRawImage image = new BileRawImageReader().Read(
            RawBileRoundTripTests.CreateFixture(),
            "structured.bin");

        BileStructuredRebuildResult result = new BileStructuredRebuilder().Validate(image);

        Assert.True(result.ParserValidated);
        Assert.True(result.ExactByteIdentity);
        Assert.Equal(result.InputSha256, result.OutputSha256);
        Assert.Equal(6, result.SectionCount);
        Assert.Equal(1, result.ElementCount);
        Assert.Equal(1, result.ChildReferenceCount);
        Assert.Equal(1, result.KeySegmentCount);
        Assert.Equal(1, result.LayerCount);
        Assert.Equal(1, result.ClipCount);
    }

    [Fact]
    public void RebuildPreservesNonCanonicalStringPoolLayoutWithoutRegeneratingIt()
    {
        byte[] source = RawBileRoundTripTests.CreateFixture();
        BileRawImage image = new BileRawImageReader().Read(source, "strings.bin");
        BileRawSection strings = image.Sections.Single(section => section.Name == "BRTS");

        byte[] rebuilt = new BileStructuredRebuilder().Rebuild(image);

        Assert.Equal(
            source.AsSpan(strings.PayloadOffset, strings.PayloadSize).ToArray(),
            rebuilt.AsSpan(strings.PayloadOffset, strings.PayloadSize).ToArray());
        Assert.Equal("root\0unused\0root\0"u8.ToArray(), rebuilt.AsSpan(strings.PayloadOffset).ToArray());
    }

    [Fact]
    public void RebuildEncodesSemanticElementValuesAtTheOriginalSectionLocation()
    {
        byte[] source = RawBileRoundTripTests.CreateFixture();
        BileRawImage image = new BileRawImageReader().Read(source, "semantic.bin");
        byte[] rebuilt = new BileStructuredRebuilder().Rebuild(image);
        BileRawSection bele = image.Sections.Single(section => section.Name == "BELE");

        Assert.Equal(
            BitConverter.SingleToInt32Bits(image.SemanticDocument.Elements[0].LocalAffine.A),
            BinaryPrimitives.ReadInt32LittleEndian(rebuilt.AsSpan(bele.PayloadOffset, 4)));
        Assert.Equal(
            image.SemanticDocument.Elements[0].Colour.Raw,
            BinaryPrimitives.ReadUInt32LittleEndian(rebuilt.AsSpan(bele.PayloadOffset + 24, 4)));
    }
}

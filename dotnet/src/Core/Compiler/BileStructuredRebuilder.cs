// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileStructuredRebuildResult(
    string SourcePath,
    string InputSha256,
    string OutputSha256,
    int Size,
    int SectionCount,
    int ElementCount,
    int ChildReferenceCount,
    int KeySegmentCount,
    int LayerCount,
    int ClipCount,
    bool ExactByteIdentity,
    bool ParserValidated);

/// <summary>
/// Encodes the mutable BILE structural model and validates the resulting file
/// through the recovered parser. This remains a BILE-specific compiler layer.
/// </summary>
public sealed class BileStructuredRebuilder
{
    private const int HeaderSize = 20;
    private const int FixedSectionHeaderSize = 16;
    private const int StringSectionHeaderSize = 12;

    private readonly BileParser _parser;

    public BileStructuredRebuilder()
        : this(new BileParser())
    {
    }

    public BileStructuredRebuilder(BileParser parser)
    {
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
    }

    public BileStructuredRebuildResult Validate(BileRawImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        byte[] rebuilt = Rebuild(image);
        BileDocument reparsed = _parser.Parse(rebuilt, image.SourcePath + "#structured-rebuild");
        string outputSha256 = Convert.ToHexString(SHA256.HashData(rebuilt)).ToLowerInvariant();
        return new BileStructuredRebuildResult(
            image.SourcePath,
            image.Sha256,
            outputSha256,
            rebuilt.Length,
            reparsed.SectionCount,
            reparsed.Elements.Length,
            reparsed.ChildReferences.Length,
            reparsed.KeySegments.Length,
            reparsed.Layers.Length,
            reparsed.Clips.Length,
            rebuilt.AsSpan().SequenceEqual(image.Bytes.AsSpan()),
            ParserValidated: true);
    }

    public byte[] Rebuild(BileRawImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.TrailingByteCount != 0)
        {
            throw new InvalidDataException(
                "Structured rebuild refuses trailing bytes outside the validated section chain.");
        }

        return Rebuild(BileStructuralModel.Import(image), image.SourcePath + "#structured-rebuild");
    }

    public byte[] Rebuild(BileStructuralModel model, string sourcePath = "<structural-model>")
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        model.Validate();

        List<byte[]> encodedSections = new(model.SectionLayout.Count);
        foreach (BileStructuralSectionLayout section in model.SectionLayout)
        {
            encodedSections.Add(section.Name switch
            {
                "BELE" => EncodeFixed(section, EncodeElements(model.Elements), model.Elements.Count),
                "BXDI" => EncodeFixed(section, EncodeChildren(model.ChildReferences), model.ChildReferences.Count),
                "BMRF" => EncodeFixed(section, EncodeSegments(model.KeySegments), model.KeySegments.Count),
                "BYAL" => EncodeFixed(section, EncodeLayers(model.Layers), model.Layers.Count),
                "BMTI" => EncodeFixed(section, EncodeClips(model.Clips), model.Clips.Count),
                "BRTS" => EncodeStrings(model.StringPool),
                _ => throw new InvalidDataException($"Unsupported BILE section '{section.Name}'."),
            });
        }

        int payloadSize = encodedSections.Sum(section => section.Length);
        byte[] output = new byte[checked(model.SectionOffset + payloadSize)];
        "BILE"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), checked((uint)model.Version));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), checked((uint)payloadSize));
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(12, 2), model.SectionOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(
            output.AsSpan(14, 2),
            checked((ushort)encodedSections.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16, 4), model.FramesPerSecondBits);
        model.PrefixPadding.CopyTo(output, HeaderSize);

        int cursor = model.SectionOffset;
        foreach (byte[] section in encodedSections)
        {
            section.CopyTo(output, cursor);
            cursor = checked(cursor + section.Length);
        }

        if (cursor != output.Length)
        {
            throw new InvalidDataException("Structured rebuild produced an inconsistent output length.");
        }

        _ = _parser.Parse(output, sourcePath);
        return output;
    }

    private static byte[] EncodeElements(IReadOnlyList<BileStructuralElement> elements)
    {
        byte[] output = new byte[checked(elements.Count * 44)];
        for (int index = 0; index < elements.Count; index++)
        {
            BileStructuralElement element = elements[index];
            int offset = index * 44;
            WriteSingle(output, offset, element.LocalAffine.A);
            WriteSingle(output, offset + 4, element.LocalAffine.B);
            WriteSingle(output, offset + 8, element.LocalAffine.C);
            WriteSingle(output, offset + 12, element.LocalAffine.D);
            WriteSingle(output, offset + 16, element.LocalAffine.TranslateX);
            WriteSingle(output, offset + 20, element.LocalAffine.TranslateY);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 24, 4), element.Colour.Raw);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 28, 4), element.InitialPhase);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 32, 4), element.PlaybackMode);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 36, 4), element.Raw24);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 40, 4), element.Raw28);
        }

        return output;
    }

    private static byte[] EncodeChildren(IReadOnlyList<BileStructuralChildReference> children)
    {
        byte[] output = new byte[checked(children.Count * 8)];
        for (int index = 0; index < children.Count; index++)
        {
            BileStructuralChildReference child = children[index];
            int offset = index * 8;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset, 4), child.ElementIndex);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 4, 4), child.ChildClipIndex);
        }

        return output;
    }

    private static byte[] EncodeSegments(IReadOnlyList<BileStructuralKeySegment> segments)
    {
        byte[] output = new byte[checked(segments.Count * 8)];
        for (int index = 0; index < segments.Count; index++)
        {
            BileStructuralKeySegment segment = segments[index];
            int offset = index * 8;
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset, 2), segment.FrameMarker);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset + 2, 2), segment.ChildCount);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 4, 4), segment.RawChildStart);
        }

        return output;
    }

    private static byte[] EncodeLayers(IReadOnlyList<BileStructuralLayer> layers)
    {
        byte[] output = new byte[checked(layers.Count * 8)];
        for (int index = 0; index < layers.Count; index++)
        {
            BileStructuralLayer layer = layers[index];
            int offset = index * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset, 4), layer.KeySegmentCount);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 4, 4), layer.RawKeySegmentStart);
        }

        return output;
    }

    private static byte[] EncodeClips(IReadOnlyList<BileStructuralClip> clips)
    {
        byte[] output = new byte[checked(clips.Count * 56)];
        for (int index = 0; index < clips.Count; index++)
        {
            BileStructuralClip clip = clips[index];
            int offset = index * 56;
            BinaryPrimitives.WriteUInt32LittleEndian(
                output.AsSpan(offset, 4),
                checked((uint)clip.AtlasImageIndex));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 4, 4), clip.StringOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 8, 4), clip.Raw08);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 12, 4), clip.Raw0C);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 16, 4), clip.Raw10);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 20, 4), clip.Raw14);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 24, 4), clip.StaticImageFlag);
            BinaryPrimitives.WriteUInt32LittleEndian(
                output.AsSpan(offset + 28, 4),
                checked((uint)clip.FrameCount));
            BinaryPrimitives.WriteUInt32LittleEndian(
                output.AsSpan(offset + 32, 4),
                checked((uint)clip.LayerCount));
            BinaryPrimitives.WriteUInt32LittleEndian(
                output.AsSpan(offset + 36, 4),
                checked((uint)clip.TotalKeySegmentCount));
            BinaryPrimitives.WriteUInt32LittleEndian(
                output.AsSpan(offset + 40, 4),
                checked((uint)clip.TotalChildReferenceCount));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 44, 4), clip.RawLayerStart);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 48, 4), clip.Raw30);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 52, 4), clip.Raw34);
        }

        return output;
    }

    private static byte[] EncodeFixed(
        BileStructuralSectionLayout section,
        byte[] payload,
        int count)
    {
        byte[] output = new byte[checked(FixedSectionHeaderSize + payload.Length)];
        Encoding.ASCII.GetBytes(section.Name).CopyTo(output, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), checked((uint)output.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), checked((uint)count));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), section.RawHeaderValue);
        payload.CopyTo(output, FixedSectionHeaderSize);
        return output;
    }

    private static byte[] EncodeStrings(byte[] stringPool)
    {
        byte[] output = new byte[checked(StringSectionHeaderSize + stringPool.Length)];
        "BRTS"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), checked((uint)output.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), 0);
        stringPool.CopyTo(output, StringSectionHeaderSize);
        return output;
    }

    private static void WriteSingle(byte[] output, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(
            output.AsSpan(offset, 4),
            BitConverter.SingleToInt32Bits(value));
}

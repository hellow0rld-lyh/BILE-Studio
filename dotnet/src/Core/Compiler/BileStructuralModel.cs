// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileStructuralSectionLayout(string Name, uint RawHeaderValue);

public sealed record BileStructuralElement(
    Affine2D LocalAffine,
    PackedColour Colour,
    int InitialPhase,
    int PlaybackMode,
    uint Raw24,
    uint Raw28);

public sealed record BileStructuralChildReference(int ElementIndex, int ChildClipIndex);

public sealed record BileStructuralKeySegment(
    ushort FrameMarker,
    ushort ChildCount,
    uint RawChildStart);

public sealed record BileStructuralLayer(
    uint KeySegmentCount,
    uint RawKeySegmentStart);

public sealed record BileStructuralClip(
    int AtlasImageIndex,
    uint StringOffset,
    string Name,
    uint Raw08,
    uint Raw0C,
    uint Raw10,
    uint Raw14,
    uint StaticImageFlag,
    int FrameCount,
    int LayerCount,
    int TotalKeySegmentCount,
    int TotalChildReferenceCount,
    uint RawLayerStart,
    uint Raw30,
    uint Raw34)
{
    public bool IsStaticImage => StaticImageFlag != 0;
}

public sealed record BileStructuralClipRange(
    int ClipIndex,
    int LayerStart,
    int LayerCount,
    int KeySegmentStart,
    int KeySegmentCount,
    int ChildReferenceStart,
    int ChildReferenceCount);

/// <summary>
/// Mutable BILE-specific structural model. It is a transitional compiler model,
/// not the final format-independent authoring model.
/// </summary>
public sealed class BileStructuralModel
{
    private static readonly HashSet<string> ExpectedSections =
        new(["BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS"], StringComparer.Ordinal);

    public BileStructuralModel(
        int version,
        ushort sectionOffset,
        uint framesPerSecondBits,
        byte[] prefixPadding,
        IEnumerable<BileStructuralSectionLayout> sectionLayout,
        IEnumerable<BileStructuralElement> elements,
        IEnumerable<BileStructuralChildReference> childReferences,
        IEnumerable<BileStructuralKeySegment> keySegments,
        IEnumerable<BileStructuralLayer> layers,
        IEnumerable<BileStructuralClip> clips,
        byte[] stringPool)
    {
        Version = version;
        SectionOffset = sectionOffset;
        FramesPerSecondBits = framesPerSecondBits;
        PrefixPadding = prefixPadding?.ToArray() ?? throw new ArgumentNullException(nameof(prefixPadding));
        SectionLayout = sectionLayout?.ToList() ?? throw new ArgumentNullException(nameof(sectionLayout));
        Elements = elements?.ToList() ?? throw new ArgumentNullException(nameof(elements));
        ChildReferences = childReferences?.ToList() ?? throw new ArgumentNullException(nameof(childReferences));
        KeySegments = keySegments?.ToList() ?? throw new ArgumentNullException(nameof(keySegments));
        Layers = layers?.ToList() ?? throw new ArgumentNullException(nameof(layers));
        Clips = clips?.ToList() ?? throw new ArgumentNullException(nameof(clips));
        StringPool = stringPool?.ToArray() ?? throw new ArgumentNullException(nameof(stringPool));
    }

    public int Version { get; set; }
    public ushort SectionOffset { get; set; }
    public uint FramesPerSecondBits { get; set; }
    public byte[] PrefixPadding { get; set; }
    public List<BileStructuralSectionLayout> SectionLayout { get; }
    public List<BileStructuralElement> Elements { get; }
    public List<BileStructuralChildReference> ChildReferences { get; }
    public List<BileStructuralKeySegment> KeySegments { get; }
    public List<BileStructuralLayer> Layers { get; }
    public List<BileStructuralClip> Clips { get; }
    public byte[] StringPool { get; set; }

    public float FramesPerSecond => BitConverter.Int32BitsToSingle(unchecked((int)FramesPerSecondBits));

    public static BileStructuralModel Import(BileRawImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        BileDocument document = image.SemanticDocument;
        BileRawSection strings = image.Sections.Single(section => section.Name == "BRTS");
        BileStructuralModel model = new(
            document.Version,
            image.Header.SectionOffsetRaw,
            image.Header.FramesPerSecondBits,
            image.Bytes.AsSpan(20, image.PrefixPaddingSize).ToArray(),
            image.Sections.Select(section => new BileStructuralSectionLayout(
                section.Name,
                section.RawHeaderValue)),
            document.Elements.Select(element => new BileStructuralElement(
                element.LocalAffine,
                element.Colour,
                element.InitialPhase,
                element.PlaybackMode,
                element.Raw24,
                element.Raw28)),
            document.ChildReferences.Select(child => new BileStructuralChildReference(
                child.ElementIndex,
                child.ChildClipIndex)),
            document.KeySegments.Select(segment => new BileStructuralKeySegment(
                segment.FrameMarker,
                segment.ChildCount,
                segment.RawChildStart)),
            document.Layers.Select(layer => new BileStructuralLayer(
                layer.KeySegmentCount,
                layer.RawKeySegmentStart)),
            document.Clips.Select(clip => new BileStructuralClip(
                clip.AtlasImageIndex,
                clip.StringOffset,
                clip.Name,
                clip.Raw08,
                clip.Raw0C,
                clip.Raw10,
                clip.Raw14,
                clip.StaticImageFlag,
                clip.FrameCount,
                clip.LayerCount,
                clip.TotalKeySegmentCount,
                clip.TotalChildReferenceCount,
                clip.RawLayerStart,
                clip.Raw30,
                clip.Raw34)),
            image.Bytes.AsSpan(strings.PayloadOffset, strings.PayloadSize).ToArray());
        model.Validate();
        return model;
    }

    public void Validate()
    {
        if (Version is not (3 or 4))
        {
            throw new InvalidDataException($"Unsupported BILE version {Version}.");
        }

        if (SectionOffset < 20 || PrefixPadding.Length != SectionOffset - 20)
        {
            throw new InvalidDataException(
                $"Section offset {SectionOffset} and prefix padding length {PrefixPadding.Length} disagree.");
        }

        float fps = FramesPerSecond;
        if (!float.IsFinite(fps) || fps <= 0 || fps > 10000)
        {
            throw new InvalidDataException($"Invalid BILE FPS {fps}.");
        }

        string[] names = SectionLayout.Select(section => section.Name).ToArray();
        if (names.Length != ExpectedSections.Count ||
            names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
            names.Any(name => !ExpectedSections.Contains(name)))
        {
            throw new InvalidDataException(
                $"Section layout must contain each BILE section exactly once: [{string.Join(',', names)}].");
        }

        BileStructuralSectionLayout stringsSection =
            SectionLayout.Single(section => section.Name == "BRTS");
        if (stringsSection.RawHeaderValue != 0)
        {
            throw new InvalidDataException("BRTS reserved header value must be zero.");
        }

        long layerTotal = Clips.Sum(clip => (long)clip.LayerCount);
        long segmentTotal = Layers.Sum(layer => (long)layer.KeySegmentCount);
        long childTotal = KeySegments.Sum(segment => (long)segment.ChildCount);
        if (layerTotal != Layers.Count)
        {
            throw new InvalidDataException($"BMTI layer total {layerTotal} != BYAL count {Layers.Count}.");
        }

        if (segmentTotal != KeySegments.Count)
        {
            throw new InvalidDataException($"BYAL segment total {segmentTotal} != BMRF count {KeySegments.Count}.");
        }

        if (childTotal != ChildReferences.Count)
        {
            throw new InvalidDataException($"BMRF child total {childTotal} != BXDI count {ChildReferences.Count}.");
        }

        IReadOnlyList<BileStructuralClipRange> ranges = ComputeClipRanges();
        HashSet<string> clipNames = new(StringComparer.Ordinal);
        foreach ((BileStructuralClip clip, int clipIndex) in Clips.Select((clip, index) => (clip, index)))
        {
            if (clip.FrameCount <= 0 || clip.LayerCount < 0 ||
                clip.TotalKeySegmentCount < 0 || clip.TotalChildReferenceCount < 0)
            {
                throw new InvalidDataException($"Clip {clipIndex} has invalid count fields.");
            }

            string decodedName = ReadUtf8CString(StringPool, clip.StringOffset, clipIndex);
            if (!string.Equals(decodedName, clip.Name, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Clip {clipIndex} name '{clip.Name}' does not match BRTS value '{decodedName}'.");
            }

            if (!clipNames.Add(clip.Name))
            {
                throw new InvalidDataException($"Duplicate clip name '{clip.Name}'.");
            }

            BileStructuralClipRange range = ranges[clipIndex];
            if (range.KeySegmentCount != clip.TotalKeySegmentCount ||
                range.ChildReferenceCount != clip.TotalChildReferenceCount)
            {
                throw new InvalidDataException(
                    $"Clip {clipIndex} declared segment/child totals {clip.TotalKeySegmentCount}/{clip.TotalChildReferenceCount} " +
                    $"!= computed {range.KeySegmentCount}/{range.ChildReferenceCount}.");
            }
        }

        foreach ((BileStructuralChildReference child, int index) in
                 ChildReferences.Select((child, index) => (child, index)))
        {
            if ((uint)child.ElementIndex >= (uint)Elements.Count)
            {
                throw new InvalidDataException(
                    $"BXDI {index} element index {child.ElementIndex} is outside [0,{Elements.Count - 1}].");
            }

            if (child.ChildClipIndex < -1 || child.ChildClipIndex >= Clips.Count)
            {
                throw new InvalidDataException(
                    $"BXDI {index} child clip index {child.ChildClipIndex} is outside [-1,{Clips.Count - 1}].");
            }
        }
    }

    public BileStructuralClipRange GetClipRange(int clipIndex)
    {
        if ((uint)clipIndex >= (uint)Clips.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(clipIndex),
                clipIndex,
                $"Clip index is outside [0,{Clips.Count - 1}].");
        }

        return ComputeClipRanges()[clipIndex];
    }

    public IReadOnlyList<BileStructuralClipRange> ComputeClipRanges()
    {
        List<BileStructuralClipRange> ranges = new(Clips.Count);
        int layerCursor = 0;
        int segmentCursor = 0;
        int childCursor = 0;
        for (int clipIndex = 0; clipIndex < Clips.Count; clipIndex++)
        {
            BileStructuralClip clip = Clips[clipIndex];
            if (clip.LayerCount < 0)
            {
                throw new InvalidDataException($"Clip {clipIndex} has negative layer count {clip.LayerCount}.");
            }

            int layerEnd = checked(layerCursor + clip.LayerCount);
            if (layerEnd > Layers.Count)
            {
                throw new InvalidDataException($"Clip {clipIndex} layer range exceeds BYAL.");
            }

            int segmentCount = 0;
            for (int layerIndex = layerCursor; layerIndex < layerEnd; layerIndex++)
            {
                segmentCount = checked(segmentCount + checked((int)Layers[layerIndex].KeySegmentCount));
            }

            int segmentEnd = checked(segmentCursor + segmentCount);
            if (segmentEnd > KeySegments.Count)
            {
                throw new InvalidDataException($"Clip {clipIndex} segment range exceeds BMRF.");
            }

            int childCount = 0;
            for (int segmentIndex = segmentCursor; segmentIndex < segmentEnd; segmentIndex++)
            {
                childCount = checked(childCount + KeySegments[segmentIndex].ChildCount);
            }

            int childEnd = checked(childCursor + childCount);
            if (childEnd > ChildReferences.Count)
            {
                throw new InvalidDataException($"Clip {clipIndex} child range exceeds BXDI.");
            }

            ranges.Add(new BileStructuralClipRange(
                clipIndex,
                layerCursor,
                clip.LayerCount,
                segmentCursor,
                segmentCount,
                childCursor,
                childCount));
            layerCursor = layerEnd;
            segmentCursor = segmentEnd;
            childCursor = childEnd;
        }

        if (layerCursor != Layers.Count || segmentCursor != KeySegments.Count ||
            childCursor != ChildReferences.Count)
        {
            throw new InvalidDataException(
                $"Computed structural ranges end at {layerCursor}/{segmentCursor}/{childCursor}, " +
                $"but section counts are {Layers.Count}/{KeySegments.Count}/{ChildReferences.Count}.");
        }

        return ranges;
    }

    private static string ReadUtf8CString(byte[] pool, uint rawOffset, int clipIndex)
    {
        int offset = checked((int)rawOffset);
        if ((uint)offset >= (uint)pool.Length)
        {
            throw new InvalidDataException(
                $"Clip {clipIndex} string offset {offset} is outside BRTS length {pool.Length}.");
        }

        int end = Array.IndexOf(pool, (byte)0, offset);
        if (end < 0)
        {
            throw new InvalidDataException($"Clip {clipIndex} name is not NUL terminated.");
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(pool, offset, end - offset);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"Clip {clipIndex} name is not valid UTF-8.", exception);
        }
    }
}

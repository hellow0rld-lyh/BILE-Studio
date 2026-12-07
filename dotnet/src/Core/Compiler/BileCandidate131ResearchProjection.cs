// SPDX-License-Identifier: GPL-3.0-only

namespace WC4.AnimationStudio.Compiler;

/// <summary>
/// Research-only candidate-1.31 projection. The exact non-stock candidate's
/// inner loader overwrites BMTI +0x2C, BYAL +0x04 and BMRF +0x04
/// with cumulative layer, segment and child starts. Existing-BILE rebuilds must still preserve their raw word;
/// this projection is only for independently authored synthetic v4 vectors.
/// It does not qualify any opaque record word or expose a production writer.
/// </summary>
internal static class BileCandidate131ResearchProjection
{
    public static BileStructuralModel WithDerivedCumulativeStarts(BileStructuralModel source)
    {
        // Reuse the existing v4-only validation and layer-start projection.
        var projected = WithDerivedBMTILayerStarts(source);
        uint segmentStart = 0;
        for (int i = 0; i < projected.Layers.Count; i++)
        {
            var layer = projected.Layers[i];
            projected.Layers[i] = layer with { RawKeySegmentStart = segmentStart };
            segmentStart = checked(segmentStart + layer.KeySegmentCount);
        }

        uint childStart = 0;
        for (int i = 0; i < projected.KeySegments.Count; i++)
        {
            var segment = projected.KeySegments[i];
            projected.KeySegments[i] = segment with { RawChildStart = childStart };
            childStart = checked(childStart + segment.ChildCount);
        }

        if (segmentStart != (uint)projected.KeySegments.Count ||
            childStart != (uint)projected.ChildReferences.Count)
            throw new InvalidDataException("Cumulative starts do not close over the structural counts.");

        projected.Validate();
        return projected;
    }

    public static BileStructuralModel WithDerivedBMTILayerStarts(BileStructuralModel source)
    {
        ArgumentNullException.ThrowIfNull(source);
        source.Validate();
        if (source.Version != 4)
            throw new InvalidDataException("Candidate-1.31 static evidence only qualifies BILE v4.");

        IReadOnlyList<BileStructuralClipRange> ranges = source.ComputeClipRanges();
        BileStructuralClip[] clips = source.Clips
            .Select((clip, index) => clip with { RawLayerStart = checked((uint)ranges[index].LayerStart) })
            .ToArray();
        var projected = new BileStructuralModel(
            source.Version,
            source.SectionOffset,
            source.FramesPerSecondBits,
            source.PrefixPadding,
            source.SectionLayout,
            source.Elements,
            source.ChildReferences,
            source.KeySegments,
            source.Layers,
            clips,
            source.StringPool);
        projected.Validate();
        return projected;
    }
}

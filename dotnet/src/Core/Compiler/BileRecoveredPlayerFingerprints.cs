// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileRecoveredPlayerFingerprints(
    string ValidationMode,
    bool Succeeded,
    string ClipGraphHash,
    string FrameStateHash,
    string PartStateHash,
    string DrawCommandHash,
    string DiagnosticHash,
    int ClipCount,
    int SampledFrameCount,
    int PartStateCount,
    int DrawCommandCount,
    int DiagnosticCount,
    string? FailureReason);

public sealed class BileRecoveredPlayerFingerprintService
{
    private static readonly FrozenDictionary<string, string> EmptyAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal);

    public BileRecoveredPlayerFingerprints Compute(BileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            TextureAtlas atlas = CreateSyntheticAtlasForValidation(document);
            using CanonicalHashBuilder graph = new();
            using CanonicalHashBuilder frames = new();
            using CanonicalHashBuilder parts = new();
            using CanonicalHashBuilder draws = new();
            using CanonicalHashBuilder diagnostics = new();

            WriteClipGraph(graph, document);
            int sampledFrameCount = 0;
            int partStateCount = 0;
            int drawCommandCount = 0;
            int diagnosticCount = 0;
            foreach (BileClip clip in document.Clips.OrderBy(clip => clip.Index))
            {
                AnimationPlayer player = new(document, atlas, clip.Name, AnimationPlaybackMode.Loop);
                for (int frame = 0; frame < clip.FrameCount; frame++)
                {
                    player.SeekFrame(frame);
                    AnimationSample sample = player.Sample(Affine2D.Identity, PackedColour.White);
                    sampledFrameCount++;
                    WriteFrameState(frames, clip, sample.State);
                    foreach (AnimationPartState part in sample.Parts)
                    {
                        partStateCount++;
                        WritePartState(parts, clip, part);
                    }

                    foreach (AnimationDrawCommand draw in sample.DrawCommands)
                    {
                        drawCommandCount++;
                        WriteDrawCommand(draws, clip, draw);
                    }

                    foreach (AnimationDiagnostic diagnostic in sample.Diagnostics)
                    {
                        diagnosticCount++;
                        WriteDiagnostic(diagnostics, clip, frame, diagnostic);
                    }
                }
            }

            return new BileRecoveredPlayerFingerprints(
                "RecoveredAnimationPlayer/SyntheticAtlas/AllClipsAllFrames/v1",
                Succeeded: true,
                graph.GetHash(),
                frames.GetHash(),
                parts.GetHash(),
                draws.GetHash(),
                diagnostics.GetHash(),
                document.Clips.Length,
                sampledFrameCount,
                partStateCount,
                drawCommandCount,
                diagnosticCount,
                FailureReason: null);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException)
        {
            string failure = $"{exception.GetType().Name}: {exception.Message}";
            string failureHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(failure))).ToLowerInvariant();
            return new BileRecoveredPlayerFingerprints(
                "RecoveredAnimationPlayer/SyntheticAtlas/AllClipsAllFrames/v1",
                Succeeded: false,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                failureHash,
                document.Clips.Length,
                0,
                0,
                0,
                1,
                failure);
        }
    }

    public static TextureAtlas CreateSyntheticAtlasForValidation(BileDocument document)
    {
        if (document.Clips.Length > 100_000)
        {
            throw new InvalidDataException($"Synthetic atlas frame count {document.Clips.Length} is not safe.");
        }

        ImmutableArray<AtlasFrame>.Builder builder = ImmutableArray.CreateBuilder<AtlasFrame>(document.Clips.Length);
        for (int index = 0; index < document.Clips.Length; index++)
        {
            BileClip clip = document.Clips[index];
            builder.Add(new AtlasFrame(
                index,
                clip.IsStaticImage ? clip.Name + ".png" : $"synthetic_{index}",
                X: index,
                Y: 0,
                Width: 1,
                Height: 1,
                ReferenceX: 0.0f,
                ReferenceY: 0.0f,
                EmptyAttributes));
        }

        return new TextureAtlas(
            "<synthetic-atlas>",
            "synthetic.png",
            "<synthetic-texture>",
            builder.MoveToImmutable());
    }

    private static void WriteClipGraph(CanonicalHashBuilder hash, BileDocument document)
    {
        hash.Add("BileClipGraph/v1");
        hash.Add(document.Version);
        hash.AddSingle(document.FramesPerSecond);
        hash.Add(document.Clips.Length);
        foreach (BileClip clip in document.Clips.OrderBy(clip => clip.Index))
        {
            hash.Add(clip.Index);
            hash.Add(clip.Name);
            hash.Add(clip.AtlasImageIndex);
            hash.Add(clip.IsStaticImage);
            if (clip.IsStaticImage)
            {
                hash.AddSingle(clip.LocalOffsetX);
                hash.AddSingle(clip.LocalOffsetY);
            }
            hash.Add(clip.FrameCount);
            hash.Add(clip.LayerCount);
            hash.Add(clip.TotalKeySegmentCount);
            hash.Add(clip.TotalChildReferenceCount);
            hash.Add(clip.ComputedLayerStart);
            for (int layerOffset = 0; layerOffset < clip.LayerCount; layerOffset++)
            {
                BileLayer layer = document.Layers[clip.ComputedLayerStart + layerOffset];
                hash.Add(layer.Index);
                hash.Add(layer.KeySegmentCount);
                hash.Add(layer.ComputedKeySegmentStart);
                for (int segmentOffset = 0; segmentOffset < layer.KeySegmentCount; segmentOffset++)
                {
                    BileKeySegment segment = document.KeySegments[layer.ComputedKeySegmentStart + segmentOffset];
                    hash.Add(segment.Index);
                    hash.Add(segment.FrameMarker);
                    hash.Add(segment.ChildCount);
                    hash.Add(segment.ComputedChildStart);
                    for (int childOffset = 0; childOffset < segment.ChildCount; childOffset++)
                    {
                        BileChildReference child = document.ChildReferences[segment.ComputedChildStart + childOffset];
                        hash.Add(child.Index);
                        hash.Add(child.ElementIndex);
                        hash.Add(child.ChildClipIndex);
                        BileElement element = document.Elements[child.ElementIndex];
                        hash.Add(element.Index);
                        hash.AddAffine(element.LocalAffine);
                        hash.Add(element.Colour.Raw);
                        hash.Add(element.InitialPhase);
                        hash.Add(element.PlaybackMode);
                    }
                }
            }
        }
    }

    private static void WriteFrameState(CanonicalHashBuilder hash, BileClip clip, AnimationPlaybackState state)
    {
        hash.Add(clip.Index);
        hash.Add(state.CurrentFrame);
        hash.Add(state.FrameCount);
        hash.AddSingle(state.FramesPerSecond);
        hash.Add(state.IsActive);
        hash.Add((int)state.Mode);
        hash.AddDouble(state.SubFrameAccumulatorSeconds);
    }

    private static void WritePartState(CanonicalHashBuilder hash, BileClip clip, AnimationPartState part)
    {
        hash.Add(clip.Index);
        hash.Add(part.Path);
        hash.Add(part.ParentClipName);
        hash.Add(part.ParentFrame);
        hash.Add(part.LayerIndex);
        hash.Add(part.LayerFrame);
        hash.Add(part.SegmentIndex);
        hash.Add(part.FrameMarker);
        hash.Add(part.ChildReferenceIndex);
        hash.Add(part.ElementIndex);
        hash.Add(part.ChildClipName ?? string.Empty);
        hash.AddAffine(part.LocalAffine);
        hash.AddAffine(part.WorldAffine);
        hash.Add(part.LocalColour.Raw);
        hash.Add(part.WorldColour.Raw);
        hash.Add(part.InitialPhase);
        hash.Add(part.PlaybackMode);
        hash.AddNullable(part.ChildFrame);
        hash.AddNullable(part.ChildActive);
    }

    private static void WriteDrawCommand(CanonicalHashBuilder hash, BileClip clip, AnimationDrawCommand draw)
    {
        hash.Add(clip.Index);
        hash.Add(draw.DrawIndex);
        hash.Add(draw.FormationInstanceIndex);
        hash.Add((int)draw.FormationSlotKind);
        hash.Add(draw.FormationSlotIndex);
        hash.Add(draw.TexturePath);
        hash.Add(draw.Path);
        hash.Add(draw.ClipName);
        hash.Add(draw.ClipIndex);
        hash.Add(draw.RawAtlasImageIndex);
        hash.Add(draw.AtlasFrameIndex);
        hash.Add(draw.AtlasFrame.Index);
        hash.AddSingle(draw.LocalGeometry.BileOffsetX);
        hash.AddSingle(draw.LocalGeometry.BileOffsetY);
        hash.AddSingle(draw.LocalGeometry.SpriteReferenceX);
        hash.AddSingle(draw.LocalGeometry.SpriteReferenceY);
        hash.AddSingle(draw.LocalGeometry.Left);
        hash.AddSingle(draw.LocalGeometry.Top);
        hash.AddSingle(draw.LocalGeometry.Right);
        hash.AddSingle(draw.LocalGeometry.Bottom);
        hash.AddAffine(draw.BileWorldAffine);
        hash.AddAffine(draw.RootAffine);
        hash.AddAffine(draw.WorldAffine);
        hash.Add(draw.Colour.Raw);
        hash.Add(draw.ParentLayerIndex);
        hash.Add(draw.ParentSegmentIndex);
        hash.Add(draw.ParentElementIndex);
    }

    private static void WriteDiagnostic(
        CanonicalHashBuilder hash,
        BileClip clip,
        int frame,
        AnimationDiagnostic diagnostic)
    {
        hash.Add(clip.Index);
        hash.Add(frame);
        hash.Add(diagnostic.Code);
        hash.Add((int)diagnostic.Severity);
        hash.Add(diagnostic.Message);
        hash.Add(diagnostic.Context ?? string.Empty);
    }

    private sealed class CanonicalHashBuilder : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private bool _completed;

        public void Add(bool value) => Add(value ? 1 : 0);

        public void Add(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            _hash.AppendData(bytes);
        }

        public void Add(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            _hash.AppendData(bytes);
        }

        public void Add(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            Add(bytes.Length);
            _hash.AppendData(bytes);
        }

        public void Add(ImmutableArray<int> values)
        {
            Add(values.Length);
            foreach (int value in values)
            {
                Add(value);
            }
        }

        public void AddSingle(float value) => Add(unchecked((uint)BitConverter.SingleToInt32Bits(value)));

        public void AddDouble(double value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
            _hash.AppendData(bytes);
        }

        public void AddAffine(Affine2D affine)
        {
            AddSingle(affine.A);
            AddSingle(affine.B);
            AddSingle(affine.C);
            AddSingle(affine.D);
            AddSingle(affine.TranslateX);
            AddSingle(affine.TranslateY);
        }

        public void AddNullable(int? value)
        {
            Add(value.HasValue);
            if (value.HasValue)
            {
                Add(value.Value);
            }
        }

        public void AddNullable(bool? value)
        {
            Add(value.HasValue);
            if (value.HasValue)
            {
                Add(value.Value);
            }
        }

        public string GetHash()
        {
            if (_completed)
            {
                throw new InvalidOperationException("Hash has already been finalized.");
            }

            _completed = true;
            return Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
        }

        public void Dispose() => _hash.Dispose();
    }
}

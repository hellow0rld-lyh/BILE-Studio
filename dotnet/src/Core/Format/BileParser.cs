// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace WC4.Runtime.AnimationData;

public sealed class BileFormatException : IOException
{
    public BileFormatException(string message)
        : base(message)
    {
    }

    public BileFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class BileParser
{
    private const int HeaderSize = 20;
    private const int FixedSectionHeaderSize = 16;
    private const int StringSectionHeaderSize = 12;

    private static readonly FrozenDictionary<string, int> RecordSizes =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["BELE"] = 44,
            ["BXDI"] = 8,
            ["BMRF"] = 8,
            ["BYAL"] = 8,
            ["BMTI"] = 56,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> ExpectedSections =
        new[] { "BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS" }
            .ToFrozenSet(StringComparer.Ordinal);

    public BileDocument ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes = File.ReadAllBytes(path);
        return Parse(bytes, path);
    }

    public BileDocument Parse(ReadOnlySpan<byte> data, string sourcePath = "<memory>")
    {
        if (data.Length < HeaderSize)
        {
            throw Error(sourcePath, "file is shorter than the 20-byte BILE header");
        }

        if (!data[..4].SequenceEqual("BILE"u8))
        {
            throw Error(sourcePath, $"magic is {Convert.ToHexString(data[..4])}, expected BILE");
        }

        int version = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]));
        int payloadSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]));
        int sectionOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[12..14]);
        int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(data[14..16]);
        float fps = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data[16..20]));

        if (version is not (3 or 4))
        {
            throw Error(sourcePath, $"unsupported version {version}");
        }

        if (sectionOffset < HeaderSize || sectionOffset > data.Length)
        {
            throw Error(sourcePath, $"section offset {sectionOffset} is outside the file");
        }

        if (payloadSize != data.Length - sectionOffset)
        {
            throw Error(sourcePath, $"payload size {payloadSize} != file size minus section offset {data.Length - sectionOffset}");
        }

        if (sectionCount <= 0 || sectionCount > 1024)
        {
            throw Error(sourcePath, $"unsafe section count {sectionCount}");
        }

        if (!float.IsFinite(fps) || fps <= 0 || fps > 10000)
        {
            throw Error(sourcePath, $"invalid FPS {fps}");
        }

        (Dictionary<string, BileSection> sections, int finalOffset) = ParseSections(data, sourcePath, sectionOffset, sectionCount);
        if (finalOffset != data.Length)
        {
            throw Error(sourcePath, $"section chain ends at {finalOffset}, file ends at {data.Length}");
        }

        string[] missing = ExpectedSections.Where(name => !sections.ContainsKey(name)).ToArray();
        string[] extra = sections.Keys.Where(name => !ExpectedSections.Contains(name)).ToArray();
        if (missing.Length != 0 || extra.Length != 0)
        {
            throw Error(sourcePath, $"missing sections=[{string.Join(',', missing)}], unexpected sections=[{string.Join(',', extra)}]");
        }

        ImmutableArray<BileElement> elements = ParseElements(data, sections["BELE"]);
        ImmutableArray<BileChildReference> children = ParseChildren(data, sections["BXDI"]);
        ImmutableArray<BileKeySegment> segments = ParseSegments(data, sections["BMRF"]);
        ImmutableArray<BileLayer> layers = ParseLayers(data, sections["BYAL"]);
        BileSection stringsSection = sections["BRTS"];
        ReadOnlySpan<byte> stringPool = data.Slice(stringsSection.PayloadOffset, stringsSection.PayloadSize);
        ImmutableArray<BileClip> clips = ParseClips(data, sections["BMTI"], stringPool, sourcePath);

        ValidateRelationships(sourcePath, elements, children, segments, layers, clips);
        ValidateUniqueClipNames(sourcePath, clips);
        ImmutableArray<ImmutableArray<int>> cycles = FindCycles(clips, layers, segments, children);

        return new BileDocument(
            sourcePath,
            data.Length,
            Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
            version,
            payloadSize,
            sectionOffset,
            sectionCount,
            fps,
            sections.ToFrozenDictionary(StringComparer.Ordinal),
            elements,
            children,
            segments,
            layers,
            clips,
            cycles);
    }

    private static (Dictionary<string, BileSection> Sections, int FinalOffset) ParseSections(
        ReadOnlySpan<byte> data,
        string source,
        int sectionOffset,
        int sectionCount)
    {
        Dictionary<string, BileSection> sections = new(StringComparer.Ordinal);
        int offset = sectionOffset;
        for (int index = 0; index < sectionCount; index++)
        {
            EnsureRange(data, offset, 12, source, $"section {index} header");
            string name;
            try
            {
                name = Encoding.ASCII.GetString(data.Slice(offset, 4));
            }
            catch (DecoderFallbackException exception)
            {
                throw new BileFormatException($"{source}: section {index} has invalid ASCII magic", exception);
            }

            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4)));
            int count = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 8, 4)));
            if (size < 12 || (long)offset + size > data.Length)
            {
                throw Error(source, $"section {name} size {size} at {offset} exceeds file bounds");
            }

            if (sections.ContainsKey(name))
            {
                throw Error(source, $"duplicate section {name}");
            }

            int headerSize;
            uint rawHeaderValue;
            int? recordSize;
            if (string.Equals(name, "BRTS", StringComparison.Ordinal))
            {
                headerSize = StringSectionHeaderSize;
                rawHeaderValue = checked((uint)count);
                recordSize = null;
                if (count != 0)
                {
                    throw Error(source, $"BRTS reserved field is {count}, expected zero");
                }
            }
            else
            {
                EnsureRange(data, offset, FixedSectionHeaderSize, source, $"fixed section {name} header");
                headerSize = FixedSectionHeaderSize;
                rawHeaderValue = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 12, 4));
                if (!RecordSizes.TryGetValue(name, out int width))
                {
                    throw Error(source, $"unknown fixed section {name}");
                }

                recordSize = width;
                long expectedPayload = (long)count * width;
                int actualPayload = size - headerSize;
                if (expectedPayload != actualPayload)
                {
                    throw Error(source, $"section {name} payload {actualPayload} != count*record {expectedPayload}");
                }
            }

            sections.Add(
                name,
                new BileSection(
                    name,
                    offset,
                    size,
                    count,
                    rawHeaderValue,
                    headerSize,
                    offset + headerSize,
                    size - headerSize,
                    recordSize));
            offset = checked(offset + size);
        }

        return (sections, offset);
    }

    private static ImmutableArray<BileElement> ParseElements(ReadOnlySpan<byte> data, BileSection section)
    {
        ImmutableArray<BileElement>.Builder output = ImmutableArray.CreateBuilder<BileElement>(section.Count);
        for (int index = 0; index < section.Count; index++)
        {
            int offset = checked(section.PayloadOffset + index * 44);
            output.Add(new BileElement(
                index,
                new Affine2D(
                    ReadSingle(data, offset),
                    ReadSingle(data, offset + 4),
                    ReadSingle(data, offset + 8),
                    ReadSingle(data, offset + 12),
                    ReadSingle(data, offset + 16),
                    ReadSingle(data, offset + 20)),
                PackedColour.FromRaw(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 24, 4))),
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 28, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 32, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 36, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 40, 4)),
                offset));
        }

        return output.MoveToImmutable();
    }

    private static ImmutableArray<BileChildReference> ParseChildren(ReadOnlySpan<byte> data, BileSection section)
    {
        ImmutableArray<BileChildReference>.Builder output = ImmutableArray.CreateBuilder<BileChildReference>(section.Count);
        for (int index = 0; index < section.Count; index++)
        {
            int offset = checked(section.PayloadOffset + index * 8);
            output.Add(new BileChildReference(
                index,
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4)),
                offset));
        }

        return output.MoveToImmutable();
    }

    private static ImmutableArray<BileKeySegment> ParseSegments(ReadOnlySpan<byte> data, BileSection section)
    {
        ImmutableArray<BileKeySegment>.Builder output = ImmutableArray.CreateBuilder<BileKeySegment>(section.Count);
        int childCursor = 0;
        for (int index = 0; index < section.Count; index++)
        {
            int offset = checked(section.PayloadOffset + index * 8);
            ushort marker = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
            ushort childCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + 2, 2));
            output.Add(new BileKeySegment(
                index,
                marker,
                childCount,
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4)),
                childCursor,
                offset));
            childCursor = checked(childCursor + childCount);
        }

        return output.MoveToImmutable();
    }

    private static ImmutableArray<BileLayer> ParseLayers(ReadOnlySpan<byte> data, BileSection section)
    {
        ImmutableArray<BileLayer>.Builder output = ImmutableArray.CreateBuilder<BileLayer>(section.Count);
        int segmentCursor = 0;
        for (int index = 0; index < section.Count; index++)
        {
            int offset = checked(section.PayloadOffset + index * 8);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            output.Add(new BileLayer(
                index,
                count,
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4)),
                segmentCursor,
                offset));
            segmentCursor = checked(segmentCursor + checked((int)count));
        }

        return output.MoveToImmutable();
    }

    private static ImmutableArray<BileClip> ParseClips(
        ReadOnlySpan<byte> data,
        BileSection section,
        ReadOnlySpan<byte> stringPool,
        string source)
    {
        ImmutableArray<BileClip>.Builder output = ImmutableArray.CreateBuilder<BileClip>(section.Count);
        int layerCursor = 0;
        for (int index = 0; index < section.Count; index++)
        {
            int offset = checked(section.PayloadOffset + index * 56);
            uint stringOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            string name = ReadUtf8CString(stringPool, stringOffset, source, index);
            int frameCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 28, 4)));
            int layerCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 32, 4)));
            output.Add(new BileClip(
                index,
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4))),
                stringOffset,
                name,
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 8, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 12, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 16, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 20, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 24, 4)),
                frameCount,
                layerCount,
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 36, 4))),
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 40, 4))),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 44, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 48, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 52, 4)),
                layerCursor,
                offset));
            layerCursor = checked(layerCursor + layerCount);
        }

        return output.MoveToImmutable();
    }

    private static string ReadUtf8CString(ReadOnlySpan<byte> pool, uint rawOffset, string source, int clipIndex)
    {
        int offset = checked((int)rawOffset);
        if ((uint)offset >= (uint)pool.Length)
        {
            throw Error(source, $"clip {clipIndex} string offset {offset} is outside BRTS");
        }

        int end = pool[offset..].IndexOf((byte)0);
        if (end < 0)
        {
            throw Error(source, $"clip {clipIndex} name is not NUL terminated");
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(pool.Slice(offset, end));
        }
        catch (DecoderFallbackException exception)
        {
            throw new BileFormatException($"{source}: clip {clipIndex} name is not valid UTF-8", exception);
        }
    }

    private static void ValidateRelationships(
        string source,
        ImmutableArray<BileElement> elements,
        ImmutableArray<BileChildReference> children,
        ImmutableArray<BileKeySegment> segments,
        ImmutableArray<BileLayer> layers,
        ImmutableArray<BileClip> clips)
    {
        long layerTotal = clips.Sum(clip => (long)clip.LayerCount);
        long segmentTotal = layers.Sum(layer => layer.KeySegmentCount);
        long childTotal = segments.Sum(segment => (long)segment.ChildCount);
        if (layerTotal != layers.Length)
        {
            throw Error(source, $"BMTI layer total {layerTotal} != BYAL count {layers.Length}");
        }

        if (segmentTotal != segments.Length)
        {
            throw Error(source, $"BYAL segment total {segmentTotal} != BMRF count {segments.Length}");
        }

        if (childTotal != children.Length)
        {
            throw Error(source, $"BMRF child total {childTotal} != BXDI count {children.Length}");
        }

        foreach (BileClip clip in clips)
        {
            if (clip.FrameCount <= 0)
            {
                throw Error(source, $"clip {clip.Index} has non-positive frame count {clip.FrameCount}");
            }

            int layerEnd = checked(clip.ComputedLayerStart + clip.LayerCount);
            if (layerEnd > layers.Length)
            {
                throw Error(source, $"clip {clip.Index} layer range exceeds BYAL");
            }

            int computedSegments = 0;
            int computedChildren = 0;
            foreach (BileLayer layer in layers.AsSpan(clip.ComputedLayerStart, clip.LayerCount))
            {
                int segmentCount = checked((int)layer.KeySegmentCount);
                int segmentEnd = checked(layer.ComputedKeySegmentStart + segmentCount);
                if (segmentEnd > segments.Length)
                {
                    throw Error(source, $"layer {layer.Index} segment range exceeds BMRF");
                }

                computedSegments = checked(computedSegments + segmentCount);
                foreach (BileKeySegment segment in segments.AsSpan(layer.ComputedKeySegmentStart, segmentCount))
                {
                    int childEnd = checked(segment.ComputedChildStart + segment.ChildCount);
                    if (childEnd > children.Length)
                    {
                        throw Error(source, $"segment {segment.Index} child range exceeds BXDI");
                    }

                    computedChildren = checked(computedChildren + segment.ChildCount);
                }
            }

            if (computedSegments != clip.TotalKeySegmentCount)
            {
                throw Error(source, $"clip {clip.Index} declares {clip.TotalKeySegmentCount} BMRF, computed {computedSegments}");
            }

            if (computedChildren != clip.TotalChildReferenceCount)
            {
                throw Error(source, $"clip {clip.Index} declares {clip.TotalChildReferenceCount} BXDI, computed {computedChildren}");
            }
        }

        foreach (BileChildReference child in children)
        {
            if ((uint)child.ElementIndex >= (uint)elements.Length)
            {
                throw Error(source, $"BXDI {child.Index} element index {child.ElementIndex} outside BELE count {elements.Length}");
            }

            if (child.ChildClipIndex != -1 && (uint)child.ChildClipIndex >= (uint)clips.Length)
            {
                throw Error(source, $"BXDI {child.Index} clip index {child.ChildClipIndex} outside [-1,{clips.Length - 1}]");
            }
        }
    }

    private static void ValidateUniqueClipNames(string source, ImmutableArray<BileClip> clips)
    {
        string[] duplicates = clips
            .GroupBy(clip => clip.Name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length != 0)
        {
            throw Error(source, $"duplicate clip names: {string.Join(", ", duplicates)}");
        }
    }

    private static ImmutableArray<ImmutableArray<int>> FindCycles(
        ImmutableArray<BileClip> clips,
        ImmutableArray<BileLayer> layers,
        ImmutableArray<BileKeySegment> segments,
        ImmutableArray<BileChildReference> children)
    {
        HashSet<int>[] adjacency = Enumerable.Range(0, clips.Length).Select(_ => new HashSet<int>()).ToArray();
        foreach (BileClip clip in clips)
        {
            foreach (BileLayer layer in layers.AsSpan(clip.ComputedLayerStart, clip.LayerCount))
            {
                int count = checked((int)layer.KeySegmentCount);
                foreach (BileKeySegment segment in segments.AsSpan(layer.ComputedKeySegmentStart, count))
                {
                    foreach (BileChildReference child in children.AsSpan(segment.ComputedChildStart, segment.ChildCount))
                    {
                        if (child.ChildClipIndex >= 0)
                        {
                            adjacency[clip.Index].Add(child.ChildClipIndex);
                        }
                    }
                }
            }
        }

        int[] state = new int[clips.Length];
        List<int> stack = [];
        Dictionary<int, int> stackPositions = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        ImmutableArray<ImmutableArray<int>>.Builder cycles = ImmutableArray.CreateBuilder<ImmutableArray<int>>();

        void Visit(int node)
        {
            state[node] = 1;
            stackPositions[node] = stack.Count;
            stack.Add(node);
            foreach (int target in adjacency[node].Order())
            {
                if (state[target] == 0)
                {
                    Visit(target);
                }
                else if (state[target] == 1)
                {
                    int start = stackPositions[target];
                    int[] cycle = stack.Skip(start).Append(target).ToArray();
                    string key = string.Join(',', cycle);
                    if (seen.Add(key))
                    {
                        cycles.Add(cycle.ToImmutableArray());
                    }
                }
            }

            stack.RemoveAt(stack.Count - 1);
            stackPositions.Remove(node);
            state[node] = 2;
        }

        for (int node = 0; node < clips.Length; node++)
        {
            if (state[node] == 0)
            {
                Visit(node);
            }
        }

        return cycles.ToImmutable();
    }

    private static float ReadSingle(ReadOnlySpan<byte> data, int offset) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)));

    private static void EnsureRange(ReadOnlySpan<byte> data, int offset, int count, string source, string context)
    {
        if (offset < 0 || count < 0 || (long)offset + count > data.Length)
        {
            throw Error(source, $"{context} exceeds file bounds");
        }
    }

    private static BileFormatException Error(string source, string message) =>
        new($"{source}: {message}");
}

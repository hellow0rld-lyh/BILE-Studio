// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public enum BileWriteMode
{
    PreserveExact = 0,
}

public sealed record BileRawHeader(
    ImmutableArray<byte> Bytes,
    uint VersionRaw,
    uint PayloadSizeRaw,
    ushort SectionOffsetRaw,
    ushort SectionCountRaw,
    uint FramesPerSecondBits);

public sealed record BileRawSection(
    int Index,
    string Name,
    int Offset,
    int Size,
    uint CountRaw,
    uint RawHeaderValue,
    int HeaderSize,
    int PayloadOffset,
    int PayloadSize,
    ImmutableArray<byte> HeaderBytes);

public sealed class BileRawImage
{
    private readonly ImmutableArray<byte> _bytes;

    internal BileRawImage(
        string sourcePath,
        ImmutableArray<byte> bytes,
        string sha256,
        BileRawHeader header,
        ImmutableArray<BileRawSection> sections,
        int prefixPaddingSize,
        int trailingByteCount,
        BileDocument semanticDocument)
    {
        SourcePath = sourcePath;
        _bytes = bytes;
        Sha256 = sha256;
        Header = header;
        Sections = sections;
        PrefixPaddingSize = prefixPaddingSize;
        TrailingByteCount = trailingByteCount;
        SemanticDocument = semanticDocument;
    }

    public string SourcePath { get; }
    public int Size => _bytes.Length;
    public string Sha256 { get; }
    public BileRawHeader Header { get; }
    public ImmutableArray<BileRawSection> Sections { get; }
    public int PrefixPaddingSize { get; }
    public int TrailingByteCount { get; }
    public BileDocument SemanticDocument { get; }

    public ImmutableArray<byte> Bytes => _bytes;

    public byte[] ToArray() => _bytes.ToArray();
}

public sealed class BileRawImageReader
{
    private const int HeaderSize = 20;
    private readonly BileParser _semanticParser;

    public BileRawImageReader()
        : this(new BileParser())
    {
    }

    public BileRawImageReader(BileParser semanticParser)
    {
        _semanticParser = semanticParser ?? throw new ArgumentNullException(nameof(semanticParser));
    }

    public BileRawImage ReadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes = File.ReadAllBytes(path);
        return Read(bytes, path);
    }

    public BileRawImage Read(ReadOnlySpan<byte> data, string sourcePath = "<memory>")
    {
        if (data.Length < HeaderSize)
        {
            throw new BileFormatException($"{sourcePath}: file is shorter than the 20-byte BILE header");
        }

        if (!data[..4].SequenceEqual("BILE"u8))
        {
            throw new BileFormatException($"{sourcePath}: magic is {Convert.ToHexString(data[..4])}, expected BILE");
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]);
        ushort sectionOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[12..14]);
        ushort sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(data[14..16]);
        uint fpsBits = BinaryPrimitives.ReadUInt32LittleEndian(data[16..20]);

        if (sectionOffset < HeaderSize || sectionOffset > data.Length)
        {
            throw new BileFormatException($"{sourcePath}: section offset {sectionOffset} is outside the file");
        }

        ImmutableArray<BileRawSection>.Builder sections = ImmutableArray.CreateBuilder<BileRawSection>(sectionCount);
        int offset = sectionOffset;
        for (int index = 0; index < sectionCount; index++)
        {
            EnsureRange(data, offset, 12, sourcePath, $"section {index} header");
            string name = Encoding.ASCII.GetString(data.Slice(offset, 4));
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4)));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 8, 4));
            int headerSize = string.Equals(name, "BRTS", StringComparison.Ordinal) ? 12 : 16;
            EnsureRange(data, offset, headerSize, sourcePath, $"section {index} header");
            if (size < headerSize || (long)offset + size > data.Length)
            {
                throw new BileFormatException($"{sourcePath}: section {name} size {size} at {offset} exceeds file bounds");
            }

            uint rawHeaderValue = headerSize == 16
                ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 12, 4))
                : count;
            sections.Add(new BileRawSection(
                index,
                name,
                offset,
                size,
                count,
                rawHeaderValue,
                headerSize,
                offset + headerSize,
                size - headerSize,
                ImmutableArray.CreateRange(data.Slice(offset, headerSize).ToArray())));
            offset = checked(offset + size);
        }

        int trailingByteCount = data.Length - offset;
        if (trailingByteCount < 0)
        {
            throw new BileFormatException($"{sourcePath}: section chain exceeds file bounds");
        }

        byte[] ownedBytes = data.ToArray();
        BileDocument semanticDocument = _semanticParser.Parse(ownedBytes, sourcePath);
        string sha256 = Convert.ToHexString(SHA256.HashData(ownedBytes)).ToLowerInvariant();
        return new BileRawImage(
            sourcePath,
            ImmutableArray.CreateRange(ownedBytes),
            sha256,
            new BileRawHeader(
                ImmutableArray.CreateRange(ownedBytes.AsSpan(0, HeaderSize).ToArray()),
                version,
                payloadSize,
                sectionOffset,
                sectionCount,
                fpsBits),
            sections.MoveToImmutable(),
            sectionOffset - HeaderSize,
            trailingByteCount,
            semanticDocument);
    }

    private static void EnsureRange(ReadOnlySpan<byte> data, int offset, int length, string source, string description)
    {
        if (offset < 0 || length < 0 || (long)offset + length > data.Length)
        {
            throw new BileFormatException($"{source}: {description} range [{offset},{(long)offset + length}) exceeds file size {data.Length}");
        }
    }
}

public sealed record BileRoundTripResult(
    string InputPath,
    string OutputPath,
    string InputSha256,
    string OutputSha256,
    int Size,
    int Version,
    int SectionCount,
    int RecordCount,
    bool ExactByteIdentity,
    BileWriteMode Mode);

public sealed record BileBinaryComparison(
    string LeftPath,
    string RightPath,
    string LeftSha256,
    string RightSha256,
    long LeftSize,
    long RightSize,
    bool ExactByteIdentity,
    long ChangedByteCount,
    long? FirstChangedOffset);

public sealed class BileExactRoundTripService
{
    private readonly BileRawImageReader _reader;
    private readonly BileParser _semanticParser;

    public BileExactRoundTripService()
        : this(new BileRawImageReader(), new BileParser())
    {
    }

    public BileExactRoundTripService(BileRawImageReader reader, BileParser semanticParser)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _semanticParser = semanticParser ?? throw new ArgumentNullException(nameof(semanticParser));
    }

    public BileRoundTripResult RoundTrip(string inputPath, string outputPath, BileWriteMode mode = BileWriteMode.PreserveExact)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        BileRawImage image = _reader.ReadFile(inputPath);
        return Write(image, outputPath, mode);
    }

    public BileRoundTripResult ValidateRoundTrip(string inputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        string temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-roundtrip",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);
        try
        {
            return RoundTrip(inputPath, Path.Combine(temporaryDirectory, "roundtrip.bin"));
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    public BileRoundTripResult Write(BileRawImage image, string outputPath, BileWriteMode mode = BileWriteMode.PreserveExact)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (mode != BileWriteMode.PreserveExact)
        {
            throw new NotSupportedException($"Unsupported BILE write mode {mode}.");
        }

        string inputFullPath = Path.GetFullPath(image.SourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(image.SourcePath, "<memory>", StringComparison.Ordinal) &&
            string.Equals(inputFullPath, outputFullPath, pathComparison))
        {
            throw new IOException("PreserveExact refuses to overwrite the input BILE in place.");
        }

        string? directory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Output directory does not exist: {directory}");
        }

        string temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, image.ToArray());
            byte[] writtenBytes = File.ReadAllBytes(temporaryPath);
            string outputSha256 = Convert.ToHexString(SHA256.HashData(writtenBytes)).ToLowerInvariant();
            bool exact = writtenBytes.AsSpan().SequenceEqual(image.Bytes.AsSpan());
            if (!exact || !string.Equals(outputSha256, image.Sha256, StringComparison.Ordinal))
            {
                throw new IOException("PreserveExact verification failed before publishing the output.");
            }

            BileDocument outputDocument = _semanticParser.Parse(writtenBytes, temporaryPath);
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            int recordCount = outputDocument.Sections.Values.Sum(section => section.Count);
            return new BileRoundTripResult(
                image.SourcePath,
                outputFullPath,
                image.Sha256,
                outputSha256,
                writtenBytes.Length,
                outputDocument.Version,
                outputDocument.SectionCount,
                recordCount,
                ExactByteIdentity: true,
                mode);
        }
        catch
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }
    }

    public BileBinaryComparison Compare(string leftPath, string rightPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightPath);
        byte[] left = File.ReadAllBytes(leftPath);
        byte[] right = File.ReadAllBytes(rightPath);
        string leftHash = Convert.ToHexString(SHA256.HashData(left)).ToLowerInvariant();
        string rightHash = Convert.ToHexString(SHA256.HashData(right)).ToLowerInvariant();
        long commonLength = Math.Min(left.LongLength, right.LongLength);
        long changed = Math.Abs(left.LongLength - right.LongLength);
        long? first = left.LongLength == right.LongLength ? null : commonLength;
        for (long index = 0; index < commonLength; index++)
        {
            if (left[index] == right[index])
            {
                continue;
            }

            changed++;
            first ??= index;
        }

        return new BileBinaryComparison(
            Path.GetFullPath(leftPath),
            Path.GetFullPath(rightPath),
            leftHash,
            rightHash,
            left.LongLength,
            right.LongLength,
            changed == 0,
            changed,
            first);
    }
}

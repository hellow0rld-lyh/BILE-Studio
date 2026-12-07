// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileFieldMutationRequest(
    string SectionName,
    int RecordIndex,
    int FieldOffset,
    int Width,
    uint ExpectedOldValue,
    uint NewValue);

public sealed record BileFieldMutationResult(
    string InputPath,
    string OutputPath,
    string InputSha256,
    string OutputSha256,
    string SectionName,
    int RecordIndex,
    int RecordSize,
    int FieldOffset,
    int FieldFileOffset,
    int Width,
    uint OldValue,
    uint NewValue,
    ImmutableArray<int> ExpectedChangedOffsets,
    ImmutableArray<int> ActualChangedOffsets,
    bool ChangedByteSetMatches,
    bool StructuralValidationSucceeded,
    string RecoveredPlayerEffect,
    BileRecoveredPlayerFingerprints OriginalPlayerFingerprints,
    BileRecoveredPlayerFingerprints MutatedPlayerFingerprints);

public sealed class BileFieldMutationService
{
    private static readonly FrozenDictionary<string, int> RecordSizes =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["BELE"] = 44,
            ["BXDI"] = 8,
            ["BMRF"] = 8,
            ["BYAL"] = 8,
            ["BMTI"] = 56,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> SupportedSections =
        new[] { "BELE", "BXDI", "BMRF", "BYAL", "BMTI", "BRTS" }
            .ToFrozenSet(StringComparer.Ordinal);

    private readonly BileRawImageReader _reader;
    private readonly BileRecoveredPlayerFingerprintService _fingerprintService;

    public BileFieldMutationService()
        : this(new BileRawImageReader(), new BileRecoveredPlayerFingerprintService())
    {
    }

    public BileFieldMutationService(
        BileRawImageReader reader,
        BileRecoveredPlayerFingerprintService fingerprintService)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _fingerprintService = fingerprintService ?? throw new ArgumentNullException(nameof(fingerprintService));
    }

    public BileFieldMutationResult PatchField(
        string inputPath,
        string outputPath,
        BileFieldMutationRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        string inputFullPath = Path.GetFullPath(inputPath);
        string outputFullPath = Path.GetFullPath(outputPath);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(inputFullPath, outputFullPath, pathComparison))
        {
            throw new IOException("Field mutation refuses to overwrite the input BILE in place.");
        }

        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
        {
            throw new DirectoryNotFoundException($"Output directory does not exist: {outputDirectory}");
        }

        BileRawImage inputImage = _reader.ReadFile(inputFullPath);
        BileRawSection section = inputImage.Sections.SingleOrDefault(section =>
            string.Equals(section.Name, request.SectionName, StringComparison.Ordinal))
            ?? throw new ArgumentException($"BILE section '{request.SectionName}' does not exist.", nameof(request));
        int recordSize;
        int targetBaseOffset;
        string targetKind;
        if (request.RecordIndex == -1)
        {
            recordSize = section.HeaderSize;
            targetBaseOffset = section.Offset;
            targetKind = "section header";
        }
        else
        {
            if (!RecordSizes.TryGetValue(request.SectionName, out recordSize))
            {
                throw new ArgumentException(
                    $"Section {request.SectionName} supports header mutation only; use record-index=-1.",
                    nameof(request));
            }

            if (section.PayloadSize != checked((int)section.CountRaw * recordSize))
            {
                throw new InvalidDataException(
                    $"Section {section.Name} payload size {section.PayloadSize} does not equal count {section.CountRaw} * record size {recordSize}.");
            }

            if ((uint)request.RecordIndex >= section.CountRaw)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    request.RecordIndex,
                    $"Record index must be -1 for the header or in [0,{section.CountRaw - 1}] for section {section.Name}.");
            }

            targetBaseOffset = checked(section.PayloadOffset + request.RecordIndex * recordSize);
            targetKind = "record";
        }

        if (request.FieldOffset < 0 || request.FieldOffset + request.Width > recordSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"Field range [{request.FieldOffset},{request.FieldOffset + request.Width}) exceeds {section.Name} {targetKind} size {recordSize}.");
        }

        int fieldFileOffset = checked(targetBaseOffset + request.FieldOffset);
        byte[] mutatedBytes = inputImage.ToArray();
        uint actualOldValue = ReadValue(mutatedBytes.AsSpan(fieldFileOffset, request.Width), request.Width);
        if (actualOldValue != request.ExpectedOldValue)
        {
            throw new InvalidDataException(
                $"Expected {section.Name}[{request.RecordIndex}]+0x{request.FieldOffset:X} to be {FormatValue(request.ExpectedOldValue, request.Width)}, " +
                $"but the file contains {FormatValue(actualOldValue, request.Width)}.");
        }

        if (actualOldValue == request.NewValue)
        {
            throw new ArgumentException("New value must differ from the current value.", nameof(request));
        }

        byte[] oldFieldBytes = mutatedBytes.AsSpan(fieldFileOffset, request.Width).ToArray();
        WriteValue(mutatedBytes.AsSpan(fieldFileOffset, request.Width), request.Width, request.NewValue);
        byte[] newFieldBytes = mutatedBytes.AsSpan(fieldFileOffset, request.Width).ToArray();
        ImmutableArray<int> expectedChangedOffsets = Enumerable.Range(0, request.Width)
            .Where(index => oldFieldBytes[index] != newFieldBytes[index])
            .Select(index => fieldFileOffset + index)
            .ToImmutableArray();
        if (expectedChangedOffsets.IsEmpty)
        {
            throw new InvalidOperationException("Mutation produced no changed bytes.");
        }

        ImmutableArray<int> actualChangedOffsets = FindChangedOffsets(inputImage.Bytes.AsSpan(), mutatedBytes);
        if (!expectedChangedOffsets.SequenceEqual(actualChangedOffsets))
        {
            throw new InvalidOperationException(
                $"Mutation escaped its field boundary. Expected [{string.Join(',', expectedChangedOffsets)}], " +
                $"actual [{string.Join(',', actualChangedOffsets)}].");
        }

        BileRawImage mutatedImage = _reader.Read(mutatedBytes, outputFullPath);
        BileRecoveredPlayerFingerprints originalFingerprints =
            _fingerprintService.Compute(inputImage.SemanticDocument);
        BileRecoveredPlayerFingerprints mutatedFingerprints =
            _fingerprintService.Compute(mutatedImage.SemanticDocument);
        string playerEffect = ClassifyPlayerEffect(originalFingerprints, mutatedFingerprints);

        string outputSha256 = Convert.ToHexString(SHA256.HashData(mutatedBytes)).ToLowerInvariant();
        string temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, mutatedBytes);
            byte[] publishedBytes = File.ReadAllBytes(temporaryPath);
            if (!publishedBytes.AsSpan().SequenceEqual(mutatedBytes))
            {
                throw new IOException("Temporary mutation output failed byte verification.");
            }

            string publishedHash = Convert.ToHexString(SHA256.HashData(publishedBytes)).ToLowerInvariant();
            if (!string.Equals(publishedHash, outputSha256, StringComparison.Ordinal))
            {
                throw new IOException("Temporary mutation output failed SHA-256 verification.");
            }

            _ = _reader.Read(publishedBytes, temporaryPath);
            File.Move(temporaryPath, outputFullPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }

        return new BileFieldMutationResult(
            inputFullPath,
            outputFullPath,
            inputImage.Sha256,
            outputSha256,
            section.Name,
            request.RecordIndex,
            recordSize,
            request.FieldOffset,
            fieldFileOffset,
            request.Width,
            actualOldValue,
            request.NewValue,
            expectedChangedOffsets,
            actualChangedOffsets,
            ChangedByteSetMatches: true,
            StructuralValidationSucceeded: true,
            playerEffect,
            originalFingerprints,
            mutatedFingerprints);
    }

    private static void ValidateRequest(BileFieldMutationRequest request)
    {
        if (!SupportedSections.Contains(request.SectionName))
        {
            throw new ArgumentException(
                $"Section must be one of: {string.Join(", ", SupportedSections.Order(StringComparer.Ordinal))}.",
                nameof(request));
        }

        if (request.RecordIndex < -1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Record index must be -1 for a section header or non-negative for a record.");
        }

        if (request.Width is not (1 or 2 or 4))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Field width must be 1, 2, or 4 bytes.");
        }

        uint maximum = request.Width switch
        {
            1 => byte.MaxValue,
            2 => ushort.MaxValue,
            _ => uint.MaxValue,
        };
        if (request.ExpectedOldValue > maximum || request.NewValue > maximum)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"Values must fit in the selected {request.Width}-byte field.");
        }
    }

    private static uint ReadValue(ReadOnlySpan<byte> source, int width) => width switch
    {
        1 => source[0],
        2 => BinaryPrimitives.ReadUInt16LittleEndian(source),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(source),
        _ => throw new ArgumentOutOfRangeException(nameof(width)),
    };

    private static void WriteValue(Span<byte> destination, int width, uint value)
    {
        switch (width)
        {
            case 1:
                destination[0] = checked((byte)value);
                break;
            case 2:
                BinaryPrimitives.WriteUInt16LittleEndian(destination, checked((ushort)value));
                break;
            case 4:
                BinaryPrimitives.WriteUInt32LittleEndian(destination, value);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(width));
        }
    }

    private static ImmutableArray<int> FindChangedOffsets(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            throw new InvalidOperationException("Single-field mutation must not change file size.");
        }

        ImmutableArray<int>.Builder builder = ImmutableArray.CreateBuilder<int>();
        for (int index = 0; index < left.Length; index++)
        {
            if (left[index] != right[index])
            {
                builder.Add(index);
            }
        }

        return builder.ToImmutable();
    }

    private static string ClassifyPlayerEffect(
        BileRecoveredPlayerFingerprints original,
        BileRecoveredPlayerFingerprints mutated)
    {
        if (!original.Succeeded || !mutated.Succeeded)
        {
            return "RecoveredPlayerValidationFailed";
        }

        bool equal =
            original.ClipGraphHash == mutated.ClipGraphHash &&
            original.FrameStateHash == mutated.FrameStateHash &&
            original.PartStateHash == mutated.PartStateHash &&
            original.DrawCommandHash == mutated.DrawCommandHash &&
            original.DiagnosticHash == mutated.DiagnosticHash;
        return equal
            ? "NoObservedEffectInRecoveredPlayer"
            : "ObservedEffectInRecoveredPlayer";
    }

    private static string FormatValue(uint value, int width) =>
        "0x" + value.ToString($"X{width * 2}", CultureInfo.InvariantCulture);
}

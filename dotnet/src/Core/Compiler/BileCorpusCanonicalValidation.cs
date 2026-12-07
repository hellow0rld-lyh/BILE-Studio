// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileCorpusCanonicalFileResult(
    string ResourcePath,
    string Status,
    string? SourceSha256,
    long? Size,
    int? Version,
    float? FramesPerSecond,
    int? SectionCount,
    int? ElementCount,
    int? ChildReferenceCount,
    int? KeySegmentCount,
    int? LayerCount,
    int? ClipCount,
    bool? ExactRoundTripSucceeded,
    string? RoundTripOutputSha256,
    long? ChangedByteCount,
    bool? RecoveredPlayerSucceeded,
    string? ClipGraphHash,
    string? FrameStateHash,
    string? PartStateHash,
    string? DrawCommandHash,
    string? DiagnosticHash,
    int? SampledFrameCount,
    int? PartStateCount,
    int? DrawCommandCount,
    int? DiagnosticCount,
    string? FailureCategory,
    string? FailureMessage);

public sealed record BileCorpusCanonicalValidationResult(
    string SourceRootName,
    string ReportDirectory,
    int BinFileCount,
    int ValidBileFileCount,
    int NonBileFileCount,
    int CanonicalSucceeded,
    int CanonicalFailed,
    int ExactRoundTripSucceeded,
    int RecoveredPlayerSucceeded,
    string CorpusCanonicalSha256,
    IReadOnlyList<BileCorpusCanonicalFileResult> Files);

public sealed class BileCorpusCanonicalValidationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly string[] CsvHeader =
    [
        "resource_path",
        "status",
        "source_sha256",
        "size",
        "version",
        "frames_per_second",
        "section_count",
        "element_count",
        "child_reference_count",
        "key_segment_count",
        "layer_count",
        "clip_count",
        "exact_roundtrip_succeeded",
        "roundtrip_output_sha256",
        "changed_byte_count",
        "recovered_player_succeeded",
        "clip_graph_hash",
        "frame_state_hash",
        "part_state_hash",
        "draw_command_hash",
        "diagnostic_hash",
        "sampled_frame_count",
        "part_state_count",
        "draw_command_count",
        "diagnostic_count",
        "failure_category",
        "failure_message",
    ];

    private readonly BileRawImageReader _reader;
    private readonly BileExactRoundTripService _roundTripService;
    private readonly BileRecoveredPlayerFingerprintService _fingerprintService;

    public BileCorpusCanonicalValidationService()
        : this(
            new BileRawImageReader(),
            new BileExactRoundTripService(),
            new BileRecoveredPlayerFingerprintService())
    {
    }

    public BileCorpusCanonicalValidationService(
        BileRawImageReader reader,
        BileExactRoundTripService roundTripService,
        BileRecoveredPlayerFingerprintService fingerprintService)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _roundTripService = roundTripService ?? throw new ArgumentNullException(nameof(roundTripService));
        _fingerprintService = fingerprintService ?? throw new ArgumentNullException(nameof(fingerprintService));
    }

    public BileCorpusCanonicalValidationResult Generate(string assetsRoot, string reportDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetsRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(reportDirectory);
        string root = Path.GetFullPath(assetsRoot);
        string output = Path.GetFullPath(reportDirectory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"BILE asset root does not exist: {root}");
        }

        Directory.CreateDirectory(output);
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-corpus-canonical",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        List<BileCorpusCanonicalFileResult> files = [];
        int binFileCount = 0;
        int validBileFileCount = 0;
        int nonBileFileCount = 0;
        try
        {
            foreach (string path in Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories)
                         .OrderBy(path => NormalizeRelativePath(Path.GetRelativePath(root, path)), StringComparer.Ordinal))
            {
                binFileCount++;
                string resourcePath = NormalizeRelativePath(Path.GetRelativePath(root, path));
                if (!HasBileMagic(path))
                {
                    nonBileFileCount++;
                    files.Add(new BileCorpusCanonicalFileResult(
                        resourcePath,
                        "NonBile",
                        null,
                        new FileInfo(path).Length,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        "MagicMismatch",
                        "The .bin file does not begin with BILE magic."));
                    continue;
                }

                validBileFileCount++;
                string temporaryOutput = Path.Combine(
                    temporaryRoot,
                    $"{validBileFileCount:D4}-{Path.GetFileName(path)}");
                try
                {
                    BileRawImage image = _reader.ReadFile(path);
                    BileRoundTripResult roundTrip = _roundTripService.RoundTrip(path, temporaryOutput);
                    BileBinaryComparison comparison = _roundTripService.Compare(path, temporaryOutput);
                    BileRecoveredPlayerFingerprints fingerprints =
                        _fingerprintService.Compute(image.SemanticDocument);
                    bool succeeded = roundTrip.ExactByteIdentity &&
                                     comparison.ExactByteIdentity &&
                                     comparison.ChangedByteCount == 0 &&
                                     fingerprints.Succeeded;
                    files.Add(new BileCorpusCanonicalFileResult(
                        resourcePath,
                        succeeded ? "CanonicalSucceeded" : "CanonicalFailed",
                        image.Sha256,
                        image.Size,
                        image.SemanticDocument.Version,
                        image.SemanticDocument.FramesPerSecond,
                        image.SemanticDocument.SectionCount,
                        image.SemanticDocument.Elements.Length,
                        image.SemanticDocument.ChildReferences.Length,
                        image.SemanticDocument.KeySegments.Length,
                        image.SemanticDocument.Layers.Length,
                        image.SemanticDocument.Clips.Length,
                        roundTrip.ExactByteIdentity && comparison.ExactByteIdentity,
                        roundTrip.OutputSha256,
                        comparison.ChangedByteCount,
                        fingerprints.Succeeded,
                        fingerprints.ClipGraphHash,
                        fingerprints.FrameStateHash,
                        fingerprints.PartStateHash,
                        fingerprints.DrawCommandHash,
                        fingerprints.DiagnosticHash,
                        fingerprints.SampledFrameCount,
                        fingerprints.PartStateCount,
                        fingerprints.DrawCommandCount,
                        fingerprints.DiagnosticCount,
                        succeeded ? null : "CanonicalGateFailed",
                        succeeded ? null : SanitizeFailure(
                            fingerprints.FailureReason ?? "Exact round-trip or recovered-player gate failed.",
                            root,
                            path,
                            resourcePath)));
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException)
                {
                    files.Add(new BileCorpusCanonicalFileResult(
                        resourcePath,
                        "CanonicalFailed",
                        TryHashFile(path),
                        new FileInfo(path).Length,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        false,
                        null,
                        null,
                        false,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        exception.GetType().Name,
                        SanitizeFailure(exception.Message, root, path, resourcePath)));
                }
                finally
                {
                    if (File.Exists(temporaryOutput))
                    {
                        File.Delete(temporaryOutput);
                    }
                }
            }
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                Directory.Delete(temporaryRoot, recursive: true);
            }
        }

        int canonicalSucceeded = files.Count(file => file.Status == "CanonicalSucceeded");
        int canonicalFailed = files.Count(file => file.Status == "CanonicalFailed");
        int exactRoundTripSucceeded = files.Count(file => file.ExactRoundTripSucceeded == true);
        int recoveredPlayerSucceeded = files.Count(file => file.RecoveredPlayerSucceeded == true);
        string corpusCanonicalSha256 = ComputeCorpusCanonicalSha256(files);
        Dictionary<string, object?> report = new(StringComparer.Ordinal)
        {
            ["format"] = "BileCorpusCanonicalValidation/v1",
            ["classification"] = "Repository Canonical / Hashes and Counts Only / No Original Payload",
            ["sourceRootName"] = Path.GetFileName(
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            ["summary"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["binFileCount"] = binFileCount,
                ["validBileFileCount"] = validBileFileCount,
                ["nonBileFileCount"] = nonBileFileCount,
                ["canonicalSucceeded"] = canonicalSucceeded,
                ["canonicalFailed"] = canonicalFailed,
                ["exactRoundTripSucceeded"] = exactRoundTripSucceeded,
                ["recoveredPlayerSucceeded"] = recoveredPlayerSucceeded,
                ["corpusCanonicalSha256"] = corpusCanonicalSha256,
            },
            ["files"] = files,
        };
        WriteJsonAtomically(Path.Combine(output, "canonical.json"), report);
        WriteCsvAtomically(Path.Combine(output, "canonical.csv"), files);

        return new BileCorpusCanonicalValidationResult(
            (string)report["sourceRootName"]!,
            output,
            binFileCount,
            validBileFileCount,
            nonBileFileCount,
            canonicalSucceeded,
            canonicalFailed,
            exactRoundTripSucceeded,
            recoveredPlayerSucceeded,
            corpusCanonicalSha256,
            files);
    }

    private static bool HasBileMagic(string path)
    {
        using FileStream stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4 && magic.SequenceEqual("BILE"u8);
    }

    private static string ComputeCorpusCanonicalSha256(
        IEnumerable<BileCorpusCanonicalFileResult> files)
    {
        StringBuilder builder = new();
        foreach (BileCorpusCanonicalFileResult file in files)
        {
            builder.Append(file.ResourcePath).Append('\t')
                .Append(file.Status).Append('\t')
                .Append(file.SourceSha256).Append('\t')
                .Append(file.Size?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.Version?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.FramesPerSecond?.ToString("R", CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.RoundTripOutputSha256).Append('\t')
                .Append(file.ClipGraphHash).Append('\t')
                .Append(file.FrameStateHash).Append('\t')
                .Append(file.PartStateHash).Append('\t')
                .Append(file.DrawCommandHash).Append('\t')
                .Append(file.DiagnosticHash).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }

    private static void WriteJsonAtomically(string path, object value)
    {
        string temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine,
                new UTF8Encoding(false));
            _ = JsonDocument.Parse(File.ReadAllBytes(temporaryPath));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void WriteCsvAtomically(
        string path,
        IReadOnlyList<BileCorpusCanonicalFileResult> files)
    {
        StringBuilder builder = new();
        builder.AppendLine(string.Join(',', CsvHeader));
        foreach (BileCorpusCanonicalFileResult file in files)
        {
            string?[] values =
            [
                file.ResourcePath,
                file.Status,
                file.SourceSha256,
                Format(file.Size),
                Format(file.Version),
                file.FramesPerSecond?.ToString("R", CultureInfo.InvariantCulture),
                Format(file.SectionCount),
                Format(file.ElementCount),
                Format(file.ChildReferenceCount),
                Format(file.KeySegmentCount),
                Format(file.LayerCount),
                Format(file.ClipCount),
                Format(file.ExactRoundTripSucceeded),
                file.RoundTripOutputSha256,
                Format(file.ChangedByteCount),
                Format(file.RecoveredPlayerSucceeded),
                file.ClipGraphHash,
                file.FrameStateHash,
                file.PartStateHash,
                file.DrawCommandHash,
                file.DiagnosticHash,
                Format(file.SampledFrameCount),
                Format(file.PartStateCount),
                Format(file.DrawCommandCount),
                Format(file.DiagnosticCount),
                file.FailureCategory,
                file.FailureMessage,
            ];
            builder.AppendLine(string.Join(',', values.Select(EscapeCsv)));
        }

        string temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, builder.ToString(), new UTF8Encoding(false));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string EscapeCsv(string? value)
    {
        string text = value ?? string.Empty;
        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? $"\"{text.Replace("\"", "\"\"")}\""
            : text;
    }

    private static string? Format<T>(T? value) where T : struct =>
        value?.ToString();

    private static string SanitizeFailure(
        string message,
        string root,
        string path,
        string resourcePath) =>
        message
            .Replace(path, resourcePath, StringComparison.OrdinalIgnoreCase)
            .Replace(root, ".", StringComparison.OrdinalIgnoreCase)
            .Replace('\\', '/');

    private static string? TryHashFile(string path)
    {
        try
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/');
}

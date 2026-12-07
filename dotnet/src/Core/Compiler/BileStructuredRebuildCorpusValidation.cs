// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileStructuredRebuildCorpusFileResult(
    string ResourcePath,
    string Status,
    string? SourceSha256,
    string? RebuiltSha256,
    long Size,
    int? Version,
    float? FramesPerSecond,
    int? SectionCount,
    int? ElementCount,
    int? ChildReferenceCount,
    int? KeySegmentCount,
    int? LayerCount,
    int? ClipCount,
    bool? ParserValidated,
    bool? ExactByteIdentity,
    string? FailureCategory,
    string? FailureMessage);

public sealed record BileStructuredRebuildCorpusValidationResult(
    string SourceRootName,
    string ReportDirectory,
    int BinFileCount,
    int ValidBileFileCount,
    int NonBileFileCount,
    int RebuildSucceeded,
    int RebuildFailed,
    int ExactByteIdentitySucceeded,
    string CorpusCanonicalSha256,
    IReadOnlyList<BileStructuredRebuildCorpusFileResult> Files);

public sealed class BileStructuredRebuildCorpusValidationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly BileRawImageReader _reader;
    private readonly BileStructuredRebuilder _rebuilder;

    public BileStructuredRebuildCorpusValidationService()
        : this(new BileRawImageReader(), new BileStructuredRebuilder())
    {
    }

    public BileStructuredRebuildCorpusValidationService(
        BileRawImageReader reader,
        BileStructuredRebuilder rebuilder)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _rebuilder = rebuilder ?? throw new ArgumentNullException(nameof(rebuilder));
    }

    public BileStructuredRebuildCorpusValidationResult Generate(
        string assetsRoot,
        string reportDirectory)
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
        List<BileStructuredRebuildCorpusFileResult> files = [];
        int binFileCount = 0;
        int validBileFileCount = 0;
        int nonBileFileCount = 0;
        foreach (string path in Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories)
                     .OrderBy(path => NormalizeRelativePath(Path.GetRelativePath(root, path)), StringComparer.Ordinal))
        {
            binFileCount++;
            string resourcePath = NormalizeRelativePath(Path.GetRelativePath(root, path));
            long size = new FileInfo(path).Length;
            if (!HasBileMagic(path))
            {
                nonBileFileCount++;
                files.Add(new BileStructuredRebuildCorpusFileResult(
                    resourcePath,
                    "NonBile",
                    null,
                    null,
                    size,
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
            try
            {
                BileRawImage image = _reader.ReadFile(path);
                BileStructuredRebuildResult result = _rebuilder.Validate(image);
                bool succeeded = result.ParserValidated && result.ExactByteIdentity;
                files.Add(new BileStructuredRebuildCorpusFileResult(
                    resourcePath,
                    succeeded ? "RebuildSucceeded" : "RebuildFailed",
                    result.InputSha256,
                    result.OutputSha256,
                    result.Size,
                    image.SemanticDocument.Version,
                    image.SemanticDocument.FramesPerSecond,
                    result.SectionCount,
                    result.ElementCount,
                    result.ChildReferenceCount,
                    result.KeySegmentCount,
                    result.LayerCount,
                    result.ClipCount,
                    result.ParserValidated,
                    result.ExactByteIdentity,
                    succeeded ? null : "StructuredRebuildGateFailed",
                    succeeded ? null : "Parser validation or exact byte identity failed."));
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or ArgumentException or OverflowException)
            {
                files.Add(new BileStructuredRebuildCorpusFileResult(
                    resourcePath,
                    "RebuildFailed",
                    TryHashFile(path),
                    null,
                    size,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    false,
                    false,
                    exception.GetType().Name,
                    SanitizeFailure(exception.Message, root, path, resourcePath)));
            }
        }

        int succeededCount = files.Count(file => file.Status == "RebuildSucceeded");
        int failedCount = files.Count(file => file.Status == "RebuildFailed");
        int exactCount = files.Count(file => file.ExactByteIdentity == true);
        string corpusHash = ComputeCorpusCanonicalSha256(files);
        string sourceRootName = Path.GetFileName(
            root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Dictionary<string, object?> report = new(StringComparer.Ordinal)
        {
            ["format"] = "BileStructuredRebuildCorpusValidation/v1",
            ["classification"] = "Repository Canonical / Hashes and Counts Only / No Original Payload",
            ["sourceRootName"] = sourceRootName,
            ["summary"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["binFileCount"] = binFileCount,
                ["validBileFileCount"] = validBileFileCount,
                ["nonBileFileCount"] = nonBileFileCount,
                ["rebuildSucceeded"] = succeededCount,
                ["rebuildFailed"] = failedCount,
                ["exactByteIdentitySucceeded"] = exactCount,
                ["corpusCanonicalSha256"] = corpusHash,
            },
            ["files"] = files,
        };
        WriteJsonAtomically(Path.Combine(output, "canonical.json"), report);
        WriteCsvAtomically(Path.Combine(output, "canonical.csv"), files);
        return new BileStructuredRebuildCorpusValidationResult(
            sourceRootName,
            output,
            binFileCount,
            validBileFileCount,
            nonBileFileCount,
            succeededCount,
            failedCount,
            exactCount,
            corpusHash,
            files);
    }

    private static bool HasBileMagic(string path)
    {
        using FileStream stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4 && magic.SequenceEqual("BILE"u8);
    }

    private static string ComputeCorpusCanonicalSha256(
        IEnumerable<BileStructuredRebuildCorpusFileResult> files)
    {
        StringBuilder builder = new();
        foreach (BileStructuredRebuildCorpusFileResult file in files)
        {
            builder.Append(file.ResourcePath).Append('\t')
                .Append(file.Status).Append('\t')
                .Append(file.SourceSha256).Append('\t')
                .Append(file.RebuiltSha256).Append('\t')
                .Append(file.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.Version?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.FramesPerSecond?.ToString("R", CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.ElementCount?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.ChildReferenceCount?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.KeySegmentCount?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.LayerCount?.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file.ClipCount?.ToString(CultureInfo.InvariantCulture)).Append('\n');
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
        IReadOnlyList<BileStructuredRebuildCorpusFileResult> files)
    {
        StringBuilder builder = new();
        builder.AppendLine("resource_path,status,source_sha256,rebuilt_sha256,size,version,frames_per_second,section_count,element_count,child_reference_count,key_segment_count,layer_count,clip_count,parser_validated,exact_byte_identity,failure_category,failure_message");
        foreach (BileStructuredRebuildCorpusFileResult file in files)
        {
            string?[] values =
            [
                file.ResourcePath,
                file.Status,
                file.SourceSha256,
                file.RebuiltSha256,
                file.Size.ToString(CultureInfo.InvariantCulture),
                file.Version?.ToString(CultureInfo.InvariantCulture),
                file.FramesPerSecond?.ToString("R", CultureInfo.InvariantCulture),
                file.SectionCount?.ToString(CultureInfo.InvariantCulture),
                file.ElementCount?.ToString(CultureInfo.InvariantCulture),
                file.ChildReferenceCount?.ToString(CultureInfo.InvariantCulture),
                file.KeySegmentCount?.ToString(CultureInfo.InvariantCulture),
                file.LayerCount?.ToString(CultureInfo.InvariantCulture),
                file.ClipCount?.ToString(CultureInfo.InvariantCulture),
                file.ParserValidated?.ToString(CultureInfo.InvariantCulture),
                file.ExactByteIdentity?.ToString(CultureInfo.InvariantCulture),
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
        return text.IndexOfAny([',', '"', '\r', '\n']) < 0
            ? text
            : '"' + text.Replace("\"", "\"\"") + '"';
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/');

    private static string? TryHashFile(string path)
    {
        try
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeFailure(
        string message,
        string root,
        string fullPath,
        string resourcePath) =>
        message.Replace(fullPath, resourcePath, StringComparison.OrdinalIgnoreCase)
            .Replace(root, "<assets-root>", StringComparison.OrdinalIgnoreCase);
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using WC4.AnimationStudio.ProjectModel;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileProjectImportResult(
    string SourcePath,
    string SourceSha256,
    string ProjectDirectory,
    string ManifestPath,
    string RecordIdentityPath,
    int RecordIdentityCount,
    int MotionCount,
    bool OriginalPayloadCopied,
    AnimationStudioProjectOrigin Origin,
    AnimationStudioCompileStrategy CompileStrategy,
    AnimationStudioProjectValidationState ValidationState);

public sealed class BileProjectImportService
{
    private readonly BileRawImageReader _reader;
    private readonly AnimationStudioProjectManifestStore _manifestStore;
    private readonly AnimationStudioRecordIdentityIndexStore _identityStore;

    public BileProjectImportService()
        : this(
            new BileRawImageReader(),
            new AnimationStudioProjectManifestStore(),
            new AnimationStudioRecordIdentityIndexStore())
    {
    }

    public BileProjectImportService(
        BileRawImageReader reader,
        AnimationStudioProjectManifestStore manifestStore,
        AnimationStudioRecordIdentityIndexStore identityStore)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _manifestStore = manifestStore ?? throw new ArgumentNullException(nameof(manifestStore));
        _identityStore = identityStore ?? throw new ArgumentNullException(nameof(identityStore));
    }

    public BileProjectImportResult Import(string bilePath, string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        string sourceFullPath = Path.GetFullPath(bilePath);
        string projectFullPath = Path.GetFullPath(projectDirectory);
        if (!File.Exists(sourceFullPath))
        {
            throw new FileNotFoundException("Source BILE does not exist.", sourceFullPath);
        }

        if (Directory.Exists(projectFullPath) || File.Exists(projectFullPath))
        {
            throw new IOException($"Project destination already exists: {projectFullPath}");
        }

        BileRawImage image = _reader.ReadFile(sourceFullPath);
        string? parentDirectory = Path.GetDirectoryName(projectFullPath);
        if (string.IsNullOrEmpty(parentDirectory) || !Directory.Exists(parentDirectory))
        {
            throw new DirectoryNotFoundException($"Project parent directory does not exist: {parentDirectory}");
        }

        string temporaryDirectory = Path.Combine(
            parentDirectory,
            $".{Path.GetFileName(projectFullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            CreateProjectDirectories(temporaryDirectory);
            AnimationStudioRecordIdentityIndex identityIndex = BuildIdentityIndex(image);
            string identityRelativePath = NormalizeRelativePath(Path.Combine(
                AnimationStudioProjectLayout.MetadataDirectoryName,
                AnimationStudioProjectLayout.RecordIdentityFileName));
            string identityPath = Path.Combine(temporaryDirectory, identityRelativePath);
            _identityStore.Save(identityPath, identityIndex);

            string originalFileName = Path.GetFileName(sourceFullPath);
            string reservedRawPath = NormalizeRelativePath(Path.Combine(
                AnimationStudioProjectLayout.RawDirectoryName,
                originalFileName));
            AnimationStudioProjectManifest manifest = new()
            {
                ProjectId = CreateProjectId(Path.GetFileNameWithoutExtension(originalFileName)),
                DisplayName = Path.GetFileNameWithoutExtension(originalFileName),
                Origin = AnimationStudioProjectOrigin.ImportedOriginal,
                CompileStrategy = AnimationStudioCompileStrategy.PreserveExact,
                ValidationState = AnimationStudioProjectValidationState.ImportedUnmodified,
                Source = new AnimationStudioSourceReference
                {
                    BilePath = reservedRawPath,
                    OriginalFileName = originalFileName,
                    BileSha256 = image.Sha256,
                    RawPayloadState = AnimationStudioRawPayloadState.ExternalReferenceRequired,
                },
                RecordIdentityIndexPath = identityRelativePath,
                RecordIdentityCount = identityIndex.Entries.Count,
                Motions = image.SemanticDocument.Clips
                    .Select(clip => clip.Name)
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["bileVersion"] = image.SemanticDocument.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["framesPerSecond"] = image.SemanticDocument.FramesPerSecond.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                    ["sectionCount"] = image.SemanticDocument.SectionCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["sourcePayloadCopied"] = "false",
                    ["rawUnknownStrategy"] = "PreserveRaw",
                },
            };
            string manifestPath = Path.Combine(
                temporaryDirectory,
                AnimationStudioProjectLayout.ManifestFileName);
            _manifestStore.Save(manifestPath, manifest);
            WriteRawBoundaryReadme(temporaryDirectory, manifest);

            AnimationStudioProjectManifest validatedManifest = _manifestStore.Load(manifestPath);
            AnimationStudioRecordIdentityIndex validatedIndex = _identityStore.Load(identityPath);
            if (validatedIndex.Entries.Count != validatedManifest.RecordIdentityCount ||
                !string.Equals(
                    validatedIndex.SourceBileSha256,
                    validatedManifest.Source?.BileSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Imported project manifest and record identity index disagree.");
            }

            Directory.Move(temporaryDirectory, projectFullPath);
            return new BileProjectImportResult(
                sourceFullPath,
                image.Sha256,
                projectFullPath,
                Path.Combine(projectFullPath, AnimationStudioProjectLayout.ManifestFileName),
                Path.Combine(projectFullPath, identityRelativePath),
                validatedIndex.Entries.Count,
                validatedManifest.Motions.Count,
                OriginalPayloadCopied: false,
                validatedManifest.Origin,
                validatedManifest.CompileStrategy,
                validatedManifest.ValidationState);
        }
        catch
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }

            throw;
        }
    }

    private static AnimationStudioRecordIdentityIndex BuildIdentityIndex(BileRawImage image)
    {
        List<AnimationStudioRecordIdentity> entries =
        [
            CreateIdentity(
                image,
                AnimationStudioRecordIdentityKind.SectionHeader,
                "BILE",
                -1,
                0,
                image.Header.Bytes.Length),
        ];

        if (image.PrefixPaddingSize > 0)
        {
            entries.Add(CreateIdentity(
                image,
                AnimationStudioRecordIdentityKind.PrefixPadding,
                "BILE",
                -2,
                image.Header.Bytes.Length,
                image.PrefixPaddingSize));
        }

        foreach (BileRawSection section in image.Sections)
        {
            entries.Add(CreateIdentity(
                image,
                AnimationStudioRecordIdentityKind.SectionHeader,
                section.Name,
                -1,
                section.Offset,
                section.HeaderSize));
            if (section.Name == "BRTS")
            {
                if (section.PayloadSize > 0)
                {
                    entries.Add(CreateIdentity(
                        image,
                        AnimationStudioRecordIdentityKind.StringPool,
                        section.Name,
                        0,
                        section.PayloadOffset,
                        section.PayloadSize));
                }

                continue;
            }

            int recordSize = section.RecordSizeOrThrow();
            if (section.PayloadSize != checked((int)section.CountRaw * recordSize))
            {
                throw new InvalidDataException(
                    $"Section {section.Name} payload size does not match its record count and size.");
            }

            for (int recordIndex = 0; recordIndex < section.CountRaw; recordIndex++)
            {
                entries.Add(CreateIdentity(
                    image,
                    AnimationStudioRecordIdentityKind.Record,
                    section.Name,
                    recordIndex,
                    section.PayloadOffset + recordIndex * recordSize,
                    recordSize));
            }
        }

        if (image.TrailingByteCount > 0)
        {
            entries.Add(CreateIdentity(
                image,
                AnimationStudioRecordIdentityKind.TrailingBytes,
                "BILE",
                -3,
                image.Size - image.TrailingByteCount,
                image.TrailingByteCount));
        }

        return new AnimationStudioRecordIdentityIndex
        {
            SourceBileSha256 = image.Sha256,
            Entries = entries,
        };
    }

    private static AnimationStudioRecordIdentity CreateIdentity(
        BileRawImage image,
        AnimationStudioRecordIdentityKind kind,
        string sectionName,
        int recordIndex,
        int fileOffset,
        int size)
    {
        ReadOnlySpan<byte> bytes = image.Bytes.AsSpan(fileOffset, size);
        return new AnimationStudioRecordIdentity
        {
            Kind = kind,
            SectionName = sectionName,
            RecordIndex = recordIndex,
            FileOffset = fileOffset,
            Size = size,
            RawSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
        };
    }

    private static void CreateProjectDirectories(string projectDirectory)
    {
        Directory.CreateDirectory(projectDirectory);
        Directory.CreateDirectory(Path.Combine(projectDirectory, AnimationStudioProjectLayout.AssetsDirectoryName));
        Directory.CreateDirectory(Path.Combine(projectDirectory, AnimationStudioProjectLayout.MotionsDirectoryName));
        Directory.CreateDirectory(Path.Combine(projectDirectory, AnimationStudioProjectLayout.MetadataDirectoryName));
        Directory.CreateDirectory(Path.Combine(projectDirectory, AnimationStudioProjectLayout.RawDirectoryName));
    }

    private static void WriteRawBoundaryReadme(
        string projectDirectory,
        AnimationStudioProjectManifest manifest)
    {
        string path = Path.Combine(
            projectDirectory,
            AnimationStudioProjectLayout.RawDirectoryName,
            "README.md");
        string content = $"""
            # Raw source boundary

            The imported original BILE payload was not copied into this project.

            Expected logical path: `{manifest.Source!.BilePath}`
            Original file name: `{manifest.Source.OriginalFileName}`
            Source SHA-256: `{manifest.Source.BileSha256}`
            Raw payload state: `{manifest.Source.RawPayloadState}`

            Supply the hash-matched external source explicitly to a future compiler operation.
            Do not commit original game assets into the WC4 repository.
            """;
        File.WriteAllText(path, content + Environment.NewLine, new UTF8Encoding(false));
    }

    private static string CreateProjectId(string sourceName)
    {
        StringBuilder builder = new();
        foreach (char character in sourceName)
        {
            if (char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                builder.Append('-');
            }
        }

        string value = builder.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(value) ? "imported-animation" : value;
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/');
}

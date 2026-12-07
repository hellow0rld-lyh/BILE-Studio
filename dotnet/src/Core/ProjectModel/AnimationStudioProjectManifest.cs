// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WC4.AnimationStudio.ProjectModel;

public static class AnimationStudioProjectLayout
{
    public const string ManifestFileName = "project.json";
    public const string AssetsDirectoryName = "assets";
    public const string MotionsDirectoryName = "motions";
    public const string MetadataDirectoryName = "metadata";
    public const string RawDirectoryName = "raw";
    public const string RecordIdentityFileName = "record-identities.json";
    public const string EditSetFileName = "edit-set.json";
}

public enum AnimationStudioProjectOrigin
{
    ImportedOriginal = 0,
    ImportedModified = 1,
    SyntheticFixture = 2,
    NewUnsupported = 3,
}

public enum AnimationStudioRawPayloadState
{
    ExternalReferenceRequired = 0,
    ProjectRelativeRawCopy = 1,
    SyntheticFixture = 2,
    Unavailable = 3,
}

public enum AnimationStudioCompileStrategy
{
    PreserveExact = 0,
    ExistingBileKnownFieldEdit = 1,
    CopyFromPrototype = 2,
    NewBileGeneration = 3,
}

public enum AnimationStudioProjectValidationState
{
    ImportedUnmodified = 0,
    RepositoryValidated = 1,
    OriginalValidated = 2,
    Unsupported = 3,
}

public sealed record AnimationStudioSourceReference
{
    public required string BilePath { get; init; }
    public required string OriginalFileName { get; init; }
    public string? BileSha256 { get; init; }
    public AnimationStudioRawPayloadState RawPayloadState { get; init; } =
        AnimationStudioRawPayloadState.ExternalReferenceRequired;
    public string? AtlasPath { get; init; }
    public string? TexturePath { get; init; }
}

public sealed record AnimationStudioProjectManifest
{
    public const int CurrentFormatVersion = 2;

    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public required string ProjectId { get; init; }
    public required string DisplayName { get; init; }
    public AnimationStudioProjectOrigin Origin { get; init; } = AnimationStudioProjectOrigin.NewUnsupported;
    public AnimationStudioCompileStrategy CompileStrategy { get; init; } =
        AnimationStudioCompileStrategy.NewBileGeneration;
    public AnimationStudioProjectValidationState ValidationState { get; init; } =
        AnimationStudioProjectValidationState.Unsupported;
    public AnimationStudioSourceReference? Source { get; init; }
    public string? RecordIdentityIndexPath { get; init; }
    public int RecordIdentityCount { get; init; }
    public string? EditSetPath { get; init; }
    public string? EditSetSha256 { get; init; }
    public int EditOperationCount { get; init; }
    public List<string> Motions { get; init; } = [];
    public Dictionary<string, string> Metadata { get; init; } = new(StringComparer.Ordinal);
}

public sealed record AnimationStudioProjectValidationResult(IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static partial class AnimationStudioProjectValidator
{
    public static AnimationStudioProjectValidationResult Validate(AnimationStudioProjectManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        List<string> errors = [];

        if (manifest.FormatVersion != AnimationStudioProjectManifest.CurrentFormatVersion)
        {
            errors.Add($"Unsupported project format version {manifest.FormatVersion}; expected {AnimationStudioProjectManifest.CurrentFormatVersion}.");
        }

        if (string.IsNullOrWhiteSpace(manifest.ProjectId) || !ProjectIdPattern().IsMatch(manifest.ProjectId))
        {
            errors.Add("ProjectId must contain only letters, digits, '.', '_' or '-'.");
        }

        if (string.IsNullOrWhiteSpace(manifest.DisplayName))
        {
            errors.Add("DisplayName is required.");
        }

        if (manifest.Source is not null)
        {
            ValidateRelativePath(manifest.Source.BilePath, "Source.BilePath", required: true, errors);
            ValidateRelativePath(manifest.Source.AtlasPath, "Source.AtlasPath", required: false, errors);
            ValidateRelativePath(manifest.Source.TexturePath, "Source.TexturePath", required: false, errors);

            if (string.IsNullOrWhiteSpace(manifest.Source.OriginalFileName) ||
                !string.Equals(
                    manifest.Source.OriginalFileName,
                    Path.GetFileName(manifest.Source.OriginalFileName),
                    StringComparison.Ordinal))
            {
                errors.Add("Source.OriginalFileName must be one file name without directory components.");
            }

            if (manifest.Source.BileSha256 is not null && !Sha256Pattern().IsMatch(manifest.Source.BileSha256))
            {
                errors.Add("Source.BileSha256 must be a 64-character hexadecimal SHA-256 value.");
            }
        }

        ValidateRelativePath(
            manifest.RecordIdentityIndexPath,
            "RecordIdentityIndexPath",
            required: manifest.Origin != AnimationStudioProjectOrigin.NewUnsupported,
            errors);
        if (manifest.RecordIdentityCount < 0)
        {
            errors.Add("RecordIdentityCount must not be negative.");
        }

        ValidateRelativePath(
            manifest.EditSetPath,
            "EditSetPath",
            required: manifest.CompileStrategy == AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit,
            errors);
        if (manifest.EditOperationCount < 0)
        {
            errors.Add("EditOperationCount must not be negative.");
        }

        if (manifest.CompileStrategy == AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit)
        {
            if (string.IsNullOrWhiteSpace(manifest.EditSetSha256) ||
                !Sha256Pattern().IsMatch(manifest.EditSetSha256))
            {
                errors.Add("ExistingBileKnownFieldEdit projects require EditSetSha256.");
            }

            if (manifest.EditOperationCount <= 0)
            {
                errors.Add("ExistingBileKnownFieldEdit projects require at least one edit operation.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(manifest.EditSetPath) ||
                 !string.IsNullOrWhiteSpace(manifest.EditSetSha256) ||
                 manifest.EditOperationCount != 0)
        {
            errors.Add("Only ExistingBileKnownFieldEdit projects may declare an edit set.");
        }

        ValidateOriginAndCompilation(manifest, errors);

        HashSet<string> motionNames = new(StringComparer.Ordinal);
        for (int index = 0; index < manifest.Motions.Count; index++)
        {
            string name = manifest.Motions[index];
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add($"Motions[{index}] must not be empty.");
            }
            else if (!motionNames.Add(name))
            {
                errors.Add($"Duplicate motion name '{name}'.");
            }
        }

        return new AnimationStudioProjectValidationResult(errors);
    }

    private static void ValidateOriginAndCompilation(
        AnimationStudioProjectManifest manifest,
        List<string> errors)
    {
        switch (manifest.Origin)
        {
            case AnimationStudioProjectOrigin.ImportedOriginal:
                RequireSourceHashAndIdentities(manifest, errors);
                if (manifest.CompileStrategy != AnimationStudioCompileStrategy.PreserveExact)
                {
                    errors.Add("ImportedOriginal projects must use PreserveExact compile strategy.");
                }

                if (manifest.ValidationState is not (
                    AnimationStudioProjectValidationState.ImportedUnmodified or
                    AnimationStudioProjectValidationState.RepositoryValidated or
                    AnimationStudioProjectValidationState.OriginalValidated))
                {
                    errors.Add("ImportedOriginal validation state must describe an imported or validated source.");
                }

                break;
            case AnimationStudioProjectOrigin.ImportedModified:
                RequireSourceHashAndIdentities(manifest, errors);
                if (manifest.CompileStrategy != AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit)
                {
                    errors.Add("ImportedModified projects must use ExistingBileKnownFieldEdit compile strategy.");
                }

                if (manifest.ValidationState is not (
                    AnimationStudioProjectValidationState.RepositoryValidated or
                    AnimationStudioProjectValidationState.OriginalValidated))
                {
                    errors.Add("ImportedModified validation state must be RepositoryValidated or OriginalValidated.");
                }

                break;
            case AnimationStudioProjectOrigin.SyntheticFixture:
                if (manifest.Source is null)
                {
                    errors.Add("SyntheticFixture projects require a source descriptor.");
                }

                if (manifest.Source?.RawPayloadState != AnimationStudioRawPayloadState.SyntheticFixture)
                {
                    errors.Add("SyntheticFixture projects must declare SyntheticFixture raw payload state.");
                }

                if (manifest.CompileStrategy is not (
                    AnimationStudioCompileStrategy.PreserveExact or
                    AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit))
                {
                    errors.Add("SyntheticFixture projects cannot use prototype or new-generation compile strategies.");
                }

                break;
            case AnimationStudioProjectOrigin.NewUnsupported:
                if (manifest.CompileStrategy != AnimationStudioCompileStrategy.NewBileGeneration)
                {
                    errors.Add("NewUnsupported projects must use NewBileGeneration compile strategy.");
                }

                if (manifest.ValidationState != AnimationStudioProjectValidationState.Unsupported)
                {
                    errors.Add("NewUnsupported projects must remain Unsupported.");
                }

                break;
            default:
                errors.Add($"Unsupported project origin {manifest.Origin}.");
                break;
        }

        if (manifest.CompileStrategy is AnimationStudioCompileStrategy.CopyFromPrototype or
            AnimationStudioCompileStrategy.NewBileGeneration &&
            manifest.ValidationState != AnimationStudioProjectValidationState.Unsupported)
        {
            errors.Add("Prototype clone and new BILE generation strategies must remain Unsupported.");
        }
    }

    private static void RequireSourceHashAndIdentities(
        AnimationStudioProjectManifest manifest,
        List<string> errors)
    {
        if (manifest.Source is null)
        {
            errors.Add($"{manifest.Origin} projects require a source descriptor.");
            return;
        }

        if (string.IsNullOrWhiteSpace(manifest.Source.BileSha256))
        {
            errors.Add($"{manifest.Origin} projects require Source.BileSha256.");
        }

        if (string.IsNullOrWhiteSpace(manifest.RecordIdentityIndexPath) ||
            manifest.RecordIdentityCount <= 0)
        {
            errors.Add($"{manifest.Origin} projects require a non-empty record identity index.");
        }
    }

    private static void ValidateRelativePath(string? value, string fieldName, bool required, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required)
            {
                errors.Add($"{fieldName} is required.");
            }

            return;
        }

        if (Path.IsPathRooted(value))
        {
            errors.Add($"{fieldName} must be relative to the project directory.");
            return;
        }

        string normalized = value.Replace('\\', '/');
        if (normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == ".."))
        {
            errors.Add($"{fieldName} must not escape the project directory.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectIdPattern();

    [GeneratedRegex("^[0-9A-Fa-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();
}

public sealed class AnimationStudioProjectManifestStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public AnimationStudioProjectManifest Load(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        string json = File.ReadAllText(manifestPath);
        AnimationStudioProjectManifest manifest = JsonSerializer.Deserialize<AnimationStudioProjectManifest>(json, JsonOptions)
            ?? throw new InvalidDataException($"Project manifest '{manifestPath}' is empty.");
        AnimationStudioProjectValidationResult validation = AnimationStudioProjectValidator.Validate(manifest);
        if (!validation.IsValid)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, validation.Errors));
        }

        return manifest;
    }

    public void Save(string manifestPath, AnimationStudioProjectManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentNullException.ThrowIfNull(manifest);
        AnimationStudioProjectValidationResult validation = AnimationStudioProjectValidator.Validate(manifest);
        if (!validation.IsValid)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, validation.Errors));
        }

        string? directory = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions) + Environment.NewLine);
    }
}

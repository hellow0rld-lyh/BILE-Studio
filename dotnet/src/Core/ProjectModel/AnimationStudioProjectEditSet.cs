// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WC4.AnimationStudio.ProjectModel;

public enum AnimationStudioProjectEditKind
{
    BeleAffineComponent = 0,
    BeleColour = 1,
    BeleInitialPhase = 2,
    BelePlaybackMode = 3,
    BmrfFrameMarker = 4,
    BxdiElementReference = 5,
    BxdiChildClipReference = 6,
}

public sealed record AnimationStudioProjectEditOperation
{
    public required string OperationId { get; init; }
    public required AnimationStudioProjectEditKind Kind { get; init; }
    public required string ContractVersion { get; init; }
    public required string SectionName { get; init; }
    public required int RecordIndex { get; init; }
    public required int FieldOffset { get; init; }
    public required int Width { get; init; }
    public required uint ExpectedOldValue { get; init; }
    public required uint NewValue { get; init; }
    public required string BaseRecordRawSha256 { get; init; }
    public string Status { get; init; } = "Conditional";
    public bool RequiresRecoveredPlayerValidation { get; init; } = true;
    public bool RequiresOriginalGameValidation { get; init; } = true;
    public List<string> ValidationNotes { get; init; } = [];
}

public sealed record AnimationStudioProjectEditSet
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public required string SourceBileSha256 { get; init; }
    public required string RecordIdentityIndexSha256 { get; init; }
    public List<AnimationStudioProjectEditOperation> Operations { get; init; } = [];
}

public sealed partial class AnimationStudioProjectEditSetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public AnimationStudioProjectEditSet Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        AnimationStudioProjectEditSet editSet =
            JsonSerializer.Deserialize<AnimationStudioProjectEditSet>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"Project edit set '{path}' is empty.");
        Validate(editSet);
        return editSet;
    }

    public void Save(string path, AnimationStudioProjectEditSet editSet)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(editSet);
        Validate(editSet);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, JsonSerializer.Serialize(editSet, JsonOptions) + Environment.NewLine);
    }

    public static void Validate(AnimationStudioProjectEditSet editSet)
    {
        ArgumentNullException.ThrowIfNull(editSet);
        if (editSet.FormatVersion != AnimationStudioProjectEditSet.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"Unsupported project edit-set version {editSet.FormatVersion}.");
        }

        ValidateSha256(editSet.SourceBileSha256, "SourceBileSha256");
        ValidateSha256(editSet.RecordIdentityIndexSha256, "RecordIdentityIndexSha256");
        if (editSet.Operations.Count == 0)
        {
            throw new InvalidDataException("Project edit set must contain at least one operation.");
        }

        HashSet<string> operationIds = new(StringComparer.Ordinal);
        HashSet<(string SectionName, int RecordIndex, int FieldOffset, int Width)> targets = [];
        foreach (AnimationStudioProjectEditOperation operation in editSet.Operations)
        {
            if (string.IsNullOrWhiteSpace(operation.OperationId) ||
                !OperationIdPattern().IsMatch(operation.OperationId))
            {
                throw new InvalidDataException(
                    "Edit operation ID must contain only letters, digits, '.', '_' or '-'.");
            }

            if (!operationIds.Add(operation.OperationId))
            {
                throw new InvalidDataException($"Duplicate edit operation ID '{operation.OperationId}'.");
            }

            if (operation.ContractVersion != "ExistingBileSafeEditContract/v1")
            {
                throw new InvalidDataException(
                    $"Unsupported edit contract version '{operation.ContractVersion}'.");
            }

            if (string.IsNullOrWhiteSpace(operation.SectionName) || operation.RecordIndex < 0 ||
                operation.FieldOffset < 0 || operation.Width is not (1 or 2 or 4))
            {
                throw new InvalidDataException("Edit operation target is invalid.");
            }

            if (!targets.Add((operation.SectionName, operation.RecordIndex, operation.FieldOffset, operation.Width)))
            {
                throw new InvalidDataException(
                    $"Duplicate edit target {operation.SectionName}[{operation.RecordIndex}]+0x{operation.FieldOffset:X}.");
            }

            uint maxValue = operation.Width switch
            {
                1 => byte.MaxValue,
                2 => ushort.MaxValue,
                4 => uint.MaxValue,
                _ => throw new InvalidOperationException(),
            };
            if (operation.ExpectedOldValue > maxValue || operation.NewValue > maxValue)
            {
                throw new InvalidDataException(
                    $"Edit values do not fit width {operation.Width} for operation '{operation.OperationId}'.");
            }

            if (operation.ExpectedOldValue == operation.NewValue)
            {
                throw new InvalidDataException(
                    $"Edit operation '{operation.OperationId}' does not change its target value.");
            }

            ValidateSha256(operation.BaseRecordRawSha256, "BaseRecordRawSha256");
            if (!string.Equals(operation.Status, "Conditional", StringComparison.Ordinal) ||
                !operation.RequiresRecoveredPlayerValidation ||
                !operation.RequiresOriginalGameValidation)
            {
                throw new InvalidDataException(
                    $"Edit operation '{operation.OperationId}' must remain Conditional and require both validation gates.");
            }
        }
    }

    private static void ValidateSha256(string value, string name)
    {
        if (value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException($"{name} must be a 64-character hexadecimal SHA-256 value.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationIdPattern();
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;

namespace WC4.AnimationStudio.ProjectModel;

public enum AnimationStudioRecordIdentityKind
{
    SectionHeader = 0,
    Record = 1,
    StringPool = 2,
    PrefixPadding = 3,
    TrailingBytes = 4,
}

public sealed record AnimationStudioRecordIdentity
{
    public required AnimationStudioRecordIdentityKind Kind { get; init; }
    public required string SectionName { get; init; }
    public required int RecordIndex { get; init; }
    public required int FileOffset { get; init; }
    public required int Size { get; init; }
    public required string RawSha256 { get; init; }
}

public sealed record AnimationStudioRecordIdentityIndex
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public required string SourceBileSha256 { get; init; }
    public List<AnimationStudioRecordIdentity> Entries { get; init; } = [];
}

public sealed class AnimationStudioRecordIdentityIndexStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public AnimationStudioRecordIdentityIndex Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        AnimationStudioRecordIdentityIndex index =
            JsonSerializer.Deserialize<AnimationStudioRecordIdentityIndex>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"Record identity index '{path}' is empty.");
        Validate(index);
        return index;
    }

    public void Save(string path, AnimationStudioRecordIdentityIndex index)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(index);
        Validate(index);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, JsonSerializer.Serialize(index, JsonOptions) + Environment.NewLine);
    }

    private static void Validate(AnimationStudioRecordIdentityIndex index)
    {
        if (index.FormatVersion != AnimationStudioRecordIdentityIndex.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"Unsupported record identity index version {index.FormatVersion}.");
        }

        if (index.SourceBileSha256.Length != 64 ||
            !index.SourceBileSha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("SourceBileSha256 must be a 64-character hexadecimal value.");
        }

        HashSet<(AnimationStudioRecordIdentityKind Kind, string SectionName, int RecordIndex)> keys = [];
        foreach (AnimationStudioRecordIdentity entry in index.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.SectionName))
            {
                throw new InvalidDataException("Record identity SectionName is required.");
            }

            if (entry.FileOffset < 0 || entry.Size <= 0)
            {
                throw new InvalidDataException("Record identity offset and size must be positive file ranges.");
            }

            if (entry.RawSha256.Length != 64 || !entry.RawSha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Record identity RawSha256 must be a 64-character hexadecimal value.");
            }

            if (!keys.Add((entry.Kind, entry.SectionName, entry.RecordIndex)))
            {
                throw new InvalidDataException(
                    $"Duplicate record identity {entry.Kind}/{entry.SectionName}/{entry.RecordIndex}.");
            }
        }
    }
}

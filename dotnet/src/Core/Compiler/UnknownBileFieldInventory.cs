// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text;
using System.Text.Json;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileUnknownFieldInventoryResult(
    string SourceRootName,
    string ReportDirectory,
    int BinFileCount,
    int ValidBileFileCount,
    int NonBileFileCount,
    int ElementRecordCount,
    int ClipRecordCount,
    int FixedSectionCount);

public sealed class BileUnknownFieldInventoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly string[] ObservationCsvHeader =
    [
        "resource_path",
        "record_index",
        "file_offset",
        "field_offset",
        "raw_value_hex",
        "raw_value_uint32",
        "clip_name",
        "clip_kind",
        "playback_mode",
        "initial_phase",
        "affine_identity",
        "colour_identity",
        "child_clip_kind",
        "usage_count",
        "atlas_image_index",
        "frame_count",
        "layer_count",
        "total_key_segment_count",
        "total_child_reference_count",
        "name_has_colour_token",
    ];

    private readonly BileRawImageReader _reader;

    public BileUnknownFieldInventoryService()
        : this(new BileRawImageReader())
    {
    }

    public BileUnknownFieldInventoryService(BileRawImageReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public BileUnknownFieldInventoryResult Generate(string assetsRoot, string reportDirectory)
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
        List<FieldObservation> observations = [];
        List<SectionHeaderObservation> sectionHeaders = [];
        int binFileCount = 0;
        int validBileFileCount = 0;
        int nonBileFileCount = 0;
        int elementRecordCount = 0;
        int clipRecordCount = 0;

        foreach (string path in Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            binFileCount++;
            using FileStream stream = File.OpenRead(path);
            byte[] magic = new byte[4];
            int read = stream.Read(magic);
            if (read != 4 || !magic.AsSpan().SequenceEqual("BILE"u8))
            {
                nonBileFileCount++;
                continue;
            }

            BileRawImage image = _reader.ReadFile(path);
            BileDocument document = image.SemanticDocument;
            validBileFileCount++;
            elementRecordCount += document.Elements.Length;
            clipRecordCount += document.Clips.Length;
            string resourcePath = NormalizeRelativePath(Path.GetRelativePath(root, path));

            foreach (BileRawSection section in image.Sections.Where(section => section.HeaderSize == 16))
            {
                sectionHeaders.Add(new SectionHeaderObservation(
                    resourcePath,
                    section.Index,
                    section.Name,
                    section.Offset + 12,
                    section.RawHeaderValue));
                observations.Add(new FieldObservation(
                    "FixedSection+0x0C",
                    resourcePath,
                    section.Index,
                    section.Offset + 12,
                    section.RawHeaderValue,
                    null,
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["sectionName"] = section.Name,
                    }));
            }

            Dictionary<int, List<BileChildReference>> usages = document.ChildReferences
                .GroupBy(reference => reference.ElementIndex)
                .ToDictionary(group => group.Key, group => group.ToList());
            foreach (BileElement element in document.Elements)
            {
                List<BileChildReference> elementUsages = usages.GetValueOrDefault(element.Index) ?? [];
                string childKind = ClassifyChildKinds(elementUsages, document.Clips);
                Dictionary<string, string> dimensions = new(StringComparer.Ordinal)
                {
                    ["playbackMode"] = element.PlaybackMode.ToString(CultureInfo.InvariantCulture),
                    ["initialPhase"] = element.InitialPhase.ToString(CultureInfo.InvariantCulture),
                    ["affineIdentity"] = IsIdentity(element.LocalAffine) ? "true" : "false",
                    ["colourIdentity"] = element.Colour.Raw == 0xFFFFFFFFu ? "true" : "false",
                    ["childClipKind"] = childKind,
                    ["usageCount"] = elementUsages.Count.ToString(CultureInfo.InvariantCulture),
                };
                observations.Add(new FieldObservation(
                    "BELE+0x24",
                    resourcePath,
                    element.Index,
                    element.FileOffset + 36,
                    element.Raw24,
                    null,
                    null,
                    dimensions));
                observations.Add(new FieldObservation(
                    "BELE+0x28",
                    resourcePath,
                    element.Index,
                    element.FileOffset + 40,
                    element.Raw28,
                    null,
                    null,
                    dimensions));
            }

            foreach (BileClip clip in document.Clips)
            {
                string clipKind = clip.IsStaticImage ? "Static" : "Hierarchical";
                bool hasColourToken = clip.Name.Contains("colour", StringComparison.OrdinalIgnoreCase) ||
                                      clip.Name.Contains("color", StringComparison.OrdinalIgnoreCase);
                Dictionary<string, string> dimensions = new(StringComparer.Ordinal)
                {
                    ["clipKind"] = clipKind,
                    ["resourceBasename"] = Path.GetFileNameWithoutExtension(resourcePath),
                    ["frameCount"] = clip.FrameCount.ToString(CultureInfo.InvariantCulture),
                    ["layerCount"] = clip.LayerCount.ToString(CultureInfo.InvariantCulture),
                    ["totalKeySegmentCount"] = clip.TotalKeySegmentCount.ToString(CultureInfo.InvariantCulture),
                    ["totalChildReferenceCount"] = clip.TotalChildReferenceCount.ToString(CultureInfo.InvariantCulture),
                    ["atlasImageIndex"] = clip.AtlasImageIndex.ToString(CultureInfo.InvariantCulture),
                    ["nameHasColourToken"] = hasColourToken ? "true" : "false",
                };
                AddClipObservation(observations, "BMTI+0x10", resourcePath, clip, clip.FileOffset + 16, clip.Raw10, clipKind, dimensions);
                AddClipObservation(observations, "BMTI+0x14", resourcePath, clip, clip.FileOffset + 20, clip.Raw14, clipKind, dimensions);
                AddClipObservation(observations, "BMTI+0x30", resourcePath, clip, clip.FileOffset + 48, clip.Raw30, clipKind, dimensions);
                AddClipObservation(observations, "BMTI+0x34", resourcePath, clip, clip.FileOffset + 52, clip.Raw34, clipKind, dimensions);
            }
        }

        WriteSectionHeaderCsv(Path.Combine(output, "section_header_raw_matrix.csv"), sectionHeaders);
        WriteObservationCsv(Path.Combine(output, "bele_raw24_matrix.csv"), observations, "BELE+0x24");
        WriteObservationCsv(Path.Combine(output, "bele_raw28_matrix.csv"), observations, "BELE+0x28");
        WriteObservationCsv(Path.Combine(output, "bmti_raw10_matrix.csv"), observations, "BMTI+0x10");
        WriteObservationCsv(Path.Combine(output, "bmti_raw14_matrix.csv"), observations, "BMTI+0x14");
        WriteObservationCsv(Path.Combine(output, "bmti_raw30_matrix.csv"), observations, "BMTI+0x30");
        WriteObservationCsv(Path.Combine(output, "bmti_raw34_matrix.csv"), observations, "BMTI+0x34");

        Dictionary<string, object?> corpus = new(StringComparer.Ordinal)
        {
            ["sourceRootName"] = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            ["binFileCount"] = binFileCount,
            ["validBileFileCount"] = validBileFileCount,
            ["nonBileFileCount"] = nonBileFileCount,
            ["elementRecordCount"] = elementRecordCount,
            ["clipRecordCount"] = clipRecordCount,
            ["fixedSectionCount"] = sectionHeaders.Count,
            ["paddingGapTrailerStatus"] = "CurrentCorpusAbsent",
        };
        Dictionary<string, object?> summary = new(StringComparer.Ordinal)
        {
            ["schemaVersion"] = 2,
            ["classification"] = "Research Probe / Evidence Only / No Original Payload",
            ["corpus"] = corpus,
            ["fields"] = observations
                .GroupBy(observation => observation.FieldKey, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => BuildFieldStatistics(group), StringComparer.Ordinal),
        };
        WriteJson(Path.Combine(output, "summary.json"), summary);

        Dictionary<string, object?> correlations = new(StringComparer.Ordinal)
        {
            ["schemaVersion"] = 2,
            ["classification"] = "Research Probe / Evidence Only / No Semantic Naming From Correlation Alone",
            ["fields"] = observations
                .GroupBy(observation => observation.FieldKey, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => BuildCorrelations(group), StringComparer.Ordinal),
        };
        WriteJson(Path.Combine(output, "correlations.json"), correlations);

        return new BileUnknownFieldInventoryResult(
            (string)corpus["sourceRootName"]!,
            output,
            binFileCount,
            validBileFileCount,
            nonBileFileCount,
            elementRecordCount,
            clipRecordCount,
            sectionHeaders.Count);
    }

    private static void AddClipObservation(
        List<FieldObservation> output,
        string fieldKey,
        string resourcePath,
        BileClip clip,
        int fileOffset,
        uint value,
        string clipKind,
        Dictionary<string, string> dimensions)
    {
        output.Add(new FieldObservation(
            fieldKey,
            resourcePath,
            clip.Index,
            fileOffset,
            value,
            clip.Name,
            clipKind,
            dimensions));
    }

    private static string ClassifyChildKinds(
        IReadOnlyList<BileChildReference> usages,
        IReadOnlyList<BileClip> clips)
    {
        if (usages.Count == 0)
        {
            return "Unreferenced";
        }

        string[] kinds = usages
            .Select(reference => reference.ChildClipIndex < 0
                ? "Null"
                : clips[reference.ChildClipIndex].IsStaticImage ? "Static" : "Hierarchical")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        return string.Join('+', kinds);
    }

    private static bool IsIdentity(Affine2D affine) =>
        affine.A == 1.0f && affine.B == 0.0f &&
        affine.C == 0.0f && affine.D == 1.0f &&
        affine.TranslateX == 0.0f && affine.TranslateY == 0.0f;

    private static Dictionary<string, object?> BuildFieldStatistics(IEnumerable<FieldObservation> source)
    {
        FieldObservation[] values = source.ToArray();
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["totalRecordCount"] = values.Length,
            ["zeroValueCount"] = values.Count(value => value.Value == 0),
            ["nonZeroValueCount"] = values.Count(value => value.Value != 0),
            ["uniqueValueCount"] = values.Select(value => value.Value).Distinct().Count(),
            ["mostCommonValues"] = TopValues(values),
            ["byFile"] = values
                .GroupBy(value => value.ResourcePath, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["resourcePath"] = group.Key,
                    ["recordCount"] = group.Count(),
                    ["zeroValueCount"] = group.Count(value => value.Value == 0),
                    ["nonZeroValueCount"] = group.Count(value => value.Value != 0),
                    ["uniqueValueCount"] = group.Select(value => value.Value).Distinct().Count(),
                    ["mostCommonValues"] = TopValues(group),
                })
                .ToArray(),
        };
    }

    private static Dictionary<string, object?> BuildCorrelations(IEnumerable<FieldObservation> source)
    {
        FieldObservation[] values = source.ToArray();
        string[] dimensionNames = values
            .SelectMany(value => value.Dimensions.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        Dictionary<string, object?> byDimension = new(StringComparer.Ordinal);
        foreach (string dimensionName in dimensionNames)
        {
            byDimension[dimensionName] = values
                .Where(value => value.Dimensions.ContainsKey(dimensionName))
                .GroupBy(value => value.Dimensions[dimensionName], StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["group"] = group.Key,
                    ["recordCount"] = group.Count(),
                    ["zeroValueCount"] = group.Count(value => value.Value == 0),
                    ["uniqueValueCount"] = group.Select(value => value.Value).Distinct().Count(),
                    ["mostCommonValues"] = TopValues(group),
                })
                .ToArray();
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dimensions"] = byDimension,
            ["interpretationRule"] = "Correlation does not establish field semantics.",
        };
    }

    private static Dictionary<string, object?>[] TopValues(IEnumerable<FieldObservation> source) =>
        source.GroupBy(value => value.Value)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key)
            .Take(20)
            .Select(group => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["valueHex"] = FormatHex(group.Key),
                ["valueUInt32"] = group.Key,
                ["count"] = group.Count(),
            })
            .ToArray();

    private static void WriteSectionHeaderCsv(string path, IEnumerable<SectionHeaderObservation> rows)
    {
        using StreamWriter writer = CreateCsvWriter(path);
        WriteCsvRow(writer,
        [
            "resource_path",
            "section_order",
            "section_name",
            "field_file_offset",
            "raw_value_hex",
            "raw_value_uint32",
        ]);
        foreach (SectionHeaderObservation row in rows)
        {
            WriteCsvRow(writer,
            [
                row.ResourcePath,
                row.SectionOrder.ToString(CultureInfo.InvariantCulture),
                row.SectionName,
                row.FileOffset.ToString(CultureInfo.InvariantCulture),
                FormatHex(row.Value),
                row.Value.ToString(CultureInfo.InvariantCulture),
            ]);
        }
    }

    private static void WriteObservationCsv(string path, IEnumerable<FieldObservation> rows, string fieldKey)
    {
        using StreamWriter writer = CreateCsvWriter(path);
        WriteCsvRow(writer, ObservationCsvHeader);
        foreach (FieldObservation row in rows.Where(row => row.FieldKey == fieldKey))
        {
            string Dimension(string name) => row.Dimensions.GetValueOrDefault(name, string.Empty);
            WriteCsvRow(writer,
            [
                row.ResourcePath,
                row.RecordIndex.ToString(CultureInfo.InvariantCulture),
                row.FileOffset.ToString(CultureInfo.InvariantCulture),
                fieldKey[(fieldKey.IndexOf('+') + 1)..],
                FormatHex(row.Value),
                row.Value.ToString(CultureInfo.InvariantCulture),
                row.ClipName ?? string.Empty,
                row.ClipKind ?? string.Empty,
                Dimension("playbackMode"),
                Dimension("initialPhase"),
                Dimension("affineIdentity"),
                Dimension("colourIdentity"),
                Dimension("childClipKind"),
                Dimension("usageCount"),
                Dimension("atlasImageIndex"),
                Dimension("frameCount"),
                Dimension("layerCount"),
                Dimension("totalKeySegmentCount"),
                Dimension("totalChildReferenceCount"),
                Dimension("nameHasColourToken"),
            ]);
        }
    }

    private static StreamWriter CreateCsvWriter(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteCsvRow(TextWriter writer, IEnumerable<string> values) =>
        writer.WriteLine(string.Join(',', values.Select(EscapeCsv)));

    private static string EscapeCsv(string value)
    {
        if (!value.Contains(',', StringComparison.Ordinal) &&
            !value.Contains('"', StringComparison.Ordinal) &&
            !value.Contains('\r', StringComparison.Ordinal) &&
            !value.Contains('\n', StringComparison.Ordinal))
        {
            return value;
        }

        return '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
    }

    private static void WriteJson(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine, new UTF8Encoding(false));
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/');

    private static string FormatHex(uint value) => $"0x{value:x8}";

    private sealed record FieldObservation(
        string FieldKey,
        string ResourcePath,
        int RecordIndex,
        int FileOffset,
        uint Value,
        string? ClipName,
        string? ClipKind,
        IReadOnlyDictionary<string, string> Dimensions);

    private sealed record SectionHeaderObservation(
        string ResourcePath,
        int SectionOrder,
        string SectionName,
        int FileOffset,
        uint Value);
}

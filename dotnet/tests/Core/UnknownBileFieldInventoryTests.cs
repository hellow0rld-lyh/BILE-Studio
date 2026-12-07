// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Text.Json;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class UnknownBileFieldInventoryTests
{
    private static readonly string[] ExpectedReportFiles =
    [
        "summary.json",
        "correlations.json",
        "section_header_raw_matrix.csv",
        "bele_raw24_matrix.csv",
        "bele_raw28_matrix.csv",
        "bmti_raw10_matrix.csv",
        "bmti_raw14_matrix.csv",
        "bmti_raw30_matrix.csv",
        "bmti_raw34_matrix.csv",
    ];

    [Fact]
    public void InventoryGeneratesPayloadFreeMatricesAndGroupedStatistics()
    {
        string directory = CreateTemporaryDirectory();
        string assetsRoot = Path.Combine(directory, "assets");
        string reportDirectory = Path.Combine(directory, "reports");
        Directory.CreateDirectory(assetsRoot);
        try
        {
            byte[] first = RawBileRoundTripTests.CreateFixture();
            byte[] second = first.ToArray();
            BileRawImage secondImage = new BileRawImageReader().Read(second, "second.bin");
            int beleOffset = secondImage.SemanticDocument.Elements[0].FileOffset;
            int bmtiOffset = secondImage.SemanticDocument.Clips[0].FileOffset;
            int fixedHeaderOffset = secondImage.Sections.Single(section => section.Name == "BMTI").Offset + 12;
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(beleOffset + 36, 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(beleOffset + 40, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(bmtiOffset + 16, 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(bmtiOffset + 20, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(bmtiOffset + 48, 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(bmtiOffset + 52, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(fixedHeaderOffset, 4), 0);

            File.WriteAllBytes(Path.Combine(assetsRoot, "first.bin"), first);
            File.WriteAllBytes(Path.Combine(assetsRoot, "second.bin"), second);
            File.WriteAllBytes(Path.Combine(assetsRoot, "not_bile.bin"), "YSAE"u8.ToArray());

            BileUnknownFieldInventoryResult result =
                new BileUnknownFieldInventoryService().Generate(assetsRoot, reportDirectory);

            Assert.Equal(3, result.BinFileCount);
            Assert.Equal(2, result.ValidBileFileCount);
            Assert.Equal(1, result.NonBileFileCount);
            Assert.Equal(2, result.ElementRecordCount);
            Assert.Equal(2, result.ClipRecordCount);
            Assert.Equal(10, result.FixedSectionCount);
            Assert.Equal(ExpectedReportFiles.Order(), Directory.EnumerateFiles(reportDirectory)
                .Select(Path.GetFileName)
                .Order()
                .Cast<string>());

            using JsonDocument summary = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(reportDirectory, "summary.json")));
            JsonElement root = summary.RootElement;
            Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("CurrentCorpusAbsent",
                root.GetProperty("corpus").GetProperty("paddingGapTrailerStatus").GetString());
            Assert.Equal(2,
                root.GetProperty("fields").GetProperty("BELE+0x24").GetProperty("totalRecordCount").GetInt32());
            Assert.Equal(1,
                root.GetProperty("fields").GetProperty("BELE+0x24").GetProperty("zeroValueCount").GetInt32());
            Assert.Equal(2,
                root.GetProperty("fields").GetProperty("BMTI+0x34").GetProperty("uniqueValueCount").GetInt32());

            string beleMatrix = File.ReadAllText(Path.Combine(reportDirectory, "bele_raw24_matrix.csv"));
            Assert.Contains("raw_value_hex", beleMatrix, StringComparison.Ordinal);
            Assert.DoesNotContain("raw_hex", beleMatrix, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexString(first), beleMatrix, StringComparison.OrdinalIgnoreCase);

            using JsonDocument correlations = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(reportDirectory, "correlations.json")));
            Assert.Equal(
                "Correlation does not establish field semantics.",
                correlations.RootElement
                    .GetProperty("fields")
                    .GetProperty("BMTI+0x30")
                    .GetProperty("interpretationRule")
                    .GetString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void InventoryCliReportsCorpusCounts()
    {
        string directory = CreateTemporaryDirectory();
        string assetsRoot = Path.Combine(directory, "assets");
        string reportDirectory = Path.Combine(directory, "reports");
        Directory.CreateDirectory(assetsRoot);
        try
        {
            File.WriteAllBytes(Path.Combine(assetsRoot, "fixture.bin"), RawBileRoundTripTests.CreateFixture());
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["inventory-unknowns", assetsRoot, reportDirectory],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Valid BILE/non-BILE: 1/0", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("BELE/BMTI records: 1/1", output.ToString(), StringComparison.Ordinal);
            Assert.All(ExpectedReportFiles, file => Assert.True(File.Exists(Path.Combine(reportDirectory, file))));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-inventory-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

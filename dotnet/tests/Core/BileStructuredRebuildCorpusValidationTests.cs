// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BileStructuredRebuildCorpusValidationTests
{
    [Fact]
    public void GenerateProducesDeterministicPayloadFreeStructuredRebuildReports()
    {
        string directory = CreateTemporaryDirectory();
        string assetsRoot = Path.Combine(directory, "assets");
        string reportOne = Path.Combine(directory, "report-one");
        string reportTwo = Path.Combine(directory, "report-two");
        try
        {
            Directory.CreateDirectory(Path.Combine(assetsRoot, "nested"));
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(Path.Combine(assetsRoot, "a.bin"), fixture);
            File.WriteAllBytes(Path.Combine(assetsRoot, "nested", "b.bin"), fixture);
            File.WriteAllBytes(Path.Combine(assetsRoot, "not-bile.bin"), [1, 2, 3, 4]);

            BileStructuredRebuildCorpusValidationService service = new();
            BileStructuredRebuildCorpusValidationResult first = service.Generate(assetsRoot, reportOne);
            BileStructuredRebuildCorpusValidationResult second = service.Generate(assetsRoot, reportTwo);

            Assert.Equal(3, first.BinFileCount);
            Assert.Equal(2, first.ValidBileFileCount);
            Assert.Equal(1, first.NonBileFileCount);
            Assert.Equal(2, first.RebuildSucceeded);
            Assert.Equal(0, first.RebuildFailed);
            Assert.Equal(2, first.ExactByteIdentitySucceeded);
            Assert.Equal(first.CorpusCanonicalSha256, second.CorpusCanonicalSha256);
            Assert.Equal(["a.bin", "nested/b.bin", "not-bile.bin"], first.Files.Select(file => file.ResourcePath));
            Assert.All(first.Files.Where(file => file.Status == "RebuildSucceeded"), file =>
            {
                Assert.True(file.ParserValidated);
                Assert.True(file.ExactByteIdentity);
                Assert.Equal(file.SourceSha256, file.RebuiltSha256);
            });

            string jsonOne = File.ReadAllText(Path.Combine(reportOne, "canonical.json"));
            string jsonTwo = File.ReadAllText(Path.Combine(reportTwo, "canonical.json"));
            string csvOne = File.ReadAllText(Path.Combine(reportOne, "canonical.csv"));
            string csvTwo = File.ReadAllText(Path.Combine(reportTwo, "canonical.csv"));
            Assert.Equal(jsonOne, jsonTwo);
            Assert.Equal(csvOne, csvTwo);
            _ = JsonDocument.Parse(jsonOne);
            Assert.DoesNotContain(directory, jsonOne, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(directory, csvOne, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToHexString(fixture), jsonOne, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToHexString(fixture), csvOne, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StructuredRebuildCorpusCliReportsGateSummary()
    {
        string directory = CreateTemporaryDirectory();
        string assetsRoot = Path.Combine(directory, "assets");
        string report = Path.Combine(directory, "report");
        try
        {
            Directory.CreateDirectory(assetsRoot);
            File.WriteAllBytes(Path.Combine(assetsRoot, "sample.bin"), RawBileRoundTripTests.CreateFixture());
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["structured-rebuild-corpus", assetsRoot, report],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Valid BILE/non-BILE: 1/0", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Structured rebuild succeeded/failed: 1/0", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Exact byte identity succeeded: 1", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(report, "canonical.json")));
            Assert.True(File.Exists(Path.Combine(report, "canonical.csv")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BrokenBileIsRecordedWithoutStoppingTheCorpus()
    {
        string directory = CreateTemporaryDirectory();
        string assetsRoot = Path.Combine(directory, "assets");
        string report = Path.Combine(directory, "report");
        try
        {
            Directory.CreateDirectory(assetsRoot);
            File.WriteAllBytes(Path.Combine(assetsRoot, "good.bin"), RawBileRoundTripTests.CreateFixture());
            File.WriteAllBytes(Path.Combine(assetsRoot, "broken.bin"), "BILE"u8.ToArray());

            BileStructuredRebuildCorpusValidationResult result =
                new BileStructuredRebuildCorpusValidationService().Generate(assetsRoot, report);

            Assert.Equal(2, result.ValidBileFileCount);
            Assert.Equal(1, result.RebuildSucceeded);
            Assert.Equal(1, result.RebuildFailed);
            BileStructuredRebuildCorpusFileResult failed =
                result.Files.Single(file => file.ResourcePath == "broken.bin");
            Assert.Equal("RebuildFailed", failed.Status);
            Assert.NotNull(failed.FailureCategory);
            Assert.DoesNotContain(directory, failed.FailureMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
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
            "wc4-animation-studio-structured-corpus-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

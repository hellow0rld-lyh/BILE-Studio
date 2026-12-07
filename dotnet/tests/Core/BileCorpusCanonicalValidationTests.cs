// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BileCorpusCanonicalValidationTests
{
    [Fact]
    public void GenerateProducesDeterministicPayloadFreeCanonicalReports()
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
            File.WriteAllBytes(Path.Combine(assetsRoot, "not-bile.bin"), [1, 2, 3, 4, 5]);

            BileCorpusCanonicalValidationService service = new();
            BileCorpusCanonicalValidationResult first = service.Generate(assetsRoot, reportOne);
            BileCorpusCanonicalValidationResult second = service.Generate(assetsRoot, reportTwo);

            Assert.Equal(3, first.BinFileCount);
            Assert.Equal(2, first.ValidBileFileCount);
            Assert.Equal(1, first.NonBileFileCount);
            Assert.Equal(2, first.CanonicalSucceeded);
            Assert.Equal(0, first.CanonicalFailed);
            Assert.Equal(2, first.ExactRoundTripSucceeded);
            Assert.Equal(2, first.RecoveredPlayerSucceeded);
            Assert.Equal(64, first.CorpusCanonicalSha256.Length);
            Assert.Equal(first.CorpusCanonicalSha256, second.CorpusCanonicalSha256);
            Assert.Equal(
                ["a.bin", "nested/b.bin", "not-bile.bin"],
                first.Files.Select(file => file.ResourcePath));
            Assert.All(first.Files.Where(file => file.Status == "CanonicalSucceeded"), file =>
            {
                Assert.True(file.ExactRoundTripSucceeded);
                Assert.Equal(0, file.ChangedByteCount);
                Assert.True(file.RecoveredPlayerSucceeded);
                Assert.Equal(file.SourceSha256, file.RoundTripOutputSha256);
                Assert.Equal(64, file.ClipGraphHash!.Length);
                Assert.Equal(64, file.FrameStateHash!.Length);
                Assert.Equal(64, file.PartStateHash!.Length);
                Assert.Equal(64, file.DrawCommandHash!.Length);
                Assert.Equal(64, file.DiagnosticHash!.Length);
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
    public void CanonicalizeCorpusCliReportsTheGateSummary()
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
                ["canonicalize-corpus", assetsRoot, report],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Valid BILE/non-BILE: 1/0", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Canonical succeeded/failed: 1/0", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Exact round-trip succeeded: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Recovered player succeeded: 1", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(report, "canonical.json")));
            Assert.True(File.Exists(Path.Combine(report, "canonical.csv")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BileMagicParseFailureIsRecordedWithoutStoppingTheCorpus()
    {
        string directory = CreateTemporaryDirectory();
        string assetsRoot = Path.Combine(directory, "assets");
        string report = Path.Combine(directory, "report");
        try
        {
            Directory.CreateDirectory(assetsRoot);
            File.WriteAllBytes(Path.Combine(assetsRoot, "good.bin"), RawBileRoundTripTests.CreateFixture());
            File.WriteAllBytes(Path.Combine(assetsRoot, "broken.bin"), "BILE"u8.ToArray());

            BileCorpusCanonicalValidationResult result =
                new BileCorpusCanonicalValidationService().Generate(assetsRoot, report);

            Assert.Equal(2, result.ValidBileFileCount);
            Assert.Equal(1, result.CanonicalSucceeded);
            Assert.Equal(1, result.CanonicalFailed);
            BileCorpusCanonicalFileResult failed = result.Files.Single(file => file.ResourcePath == "broken.bin");
            Assert.Equal("CanonicalFailed", failed.Status);
            Assert.NotNull(failed.FailureCategory);
            Assert.DoesNotContain(directory, failed.FailureMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(report, "canonical.json")));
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
            "wc4-animation-studio-corpus-canonical-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

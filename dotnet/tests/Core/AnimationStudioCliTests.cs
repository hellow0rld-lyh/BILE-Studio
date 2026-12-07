// SPDX-License-Identifier: GPL-3.0-only

using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class AnimationStudioCliTests
{
    [Fact]
    public void StatusReportsExactRoundTripWithoutOpeningSemanticBuild()
    {
        StringWriter output = new();
        StringWriter error = new();

        int exitCode = AnimationStudioCli.Run(["status"], output, error);

        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());
        Assert.Contains("ControlledEditing", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Exact no-op round-trip: True", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Controlled single-field mutation: True", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Known-field edit contract validation: True", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Project import/edit-set/overlay/build evaluation: True/True/True/True", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("BILE corpus canonical validation: True", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Semantic BILE build/edit: False/False", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTripAndCompareCommandsReturnSuccessForExactOutput()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());
            StringWriter roundTripOutput = new();
            StringWriter roundTripError = new();

            int roundTripExitCode = AnimationStudioCli.Run(
                ["roundtrip", inputPath, outputPath],
                roundTripOutput,
                roundTripError);

            Assert.Equal(0, roundTripExitCode);
            Assert.Empty(roundTripError.ToString());
            Assert.Contains("Exact byte identity: True", roundTripOutput.ToString(), StringComparison.Ordinal);

            StringWriter compareOutput = new();
            StringWriter compareError = new();
            int compareExitCode = AnimationStudioCli.Run(
                ["compare", inputPath, outputPath],
                compareOutput,
                compareError);

            Assert.Equal(0, compareExitCode);
            Assert.Empty(compareError.ToString());
            Assert.Contains("Changed bytes: 0", compareOutput.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CompareReturnsDistinctExitCodeForBinaryMismatch()
    {
        string directory = CreateTemporaryDirectory();
        string leftPath = Path.Combine(directory, "left.bin");
        string rightPath = Path.Combine(directory, "right.bin");
        try
        {
            byte[] left = RawBileRoundTripTests.CreateFixture();
            byte[] right = left.ToArray();
            right[36] ^= 1;
            File.WriteAllBytes(leftPath, left);
            File.WriteAllBytes(rightPath, right);
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(["compare", leftPath, rightPath], output, error);

            Assert.Equal(3, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Exact byte identity: False", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Changed bytes: 1", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ValidateRoundTripLeavesNoOutputBesideInput()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(["validate-roundtrip", inputPath], output, error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Temporary output removed: True", output.ToString(), StringComparison.Ordinal);
            Assert.Equal([inputPath], Directory.EnumerateFiles(directory).ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wc4-animation-studio-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BileFieldMutationTests
{
    [Fact]
    public void UnknownFieldMutationChangesOnlyTheRequestedBytesAndLeavesRecoveredPlayerUnchanged()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(inputPath, fixture);

            BileFieldMutationResult result = new BileFieldMutationService().PatchField(
                inputPath,
                outputPath,
                new BileFieldMutationRequest(
                    "BMTI",
                    RecordIndex: 0,
                    FieldOffset: 0x10,
                    Width: 4,
                    ExpectedOldValue: 0x01020304u,
                    NewValue: 0x05060708u));

            Assert.NotEqual(result.InputSha256, result.OutputSha256);
            Assert.True(result.StructuralValidationSucceeded);
            Assert.True(result.ChangedByteSetMatches);
            Assert.True(result.ExpectedChangedOffsets.SequenceEqual(result.ActualChangedOffsets));
            Assert.Equal(
                [result.FieldFileOffset, result.FieldFileOffset + 1, result.FieldFileOffset + 2, result.FieldFileOffset + 3],
                result.ActualChangedOffsets.ToArray());
            Assert.Equal("NoObservedEffectInRecoveredPlayer", result.RecoveredPlayerEffect);
            Assert.True(result.OriginalPlayerFingerprints.Succeeded);
            Assert.True(result.MutatedPlayerFingerprints.Succeeded);
            Assert.Equal(result.OriginalPlayerFingerprints.ClipGraphHash, result.MutatedPlayerFingerprints.ClipGraphHash);
            Assert.Equal(result.OriginalPlayerFingerprints.FrameStateHash, result.MutatedPlayerFingerprints.FrameStateHash);
            Assert.Equal(result.OriginalPlayerFingerprints.PartStateHash, result.MutatedPlayerFingerprints.PartStateHash);
            Assert.Equal(result.OriginalPlayerFingerprints.DrawCommandHash, result.MutatedPlayerFingerprints.DrawCommandHash);
            Assert.Equal(result.OriginalPlayerFingerprints.DiagnosticHash, result.MutatedPlayerFingerprints.DiagnosticHash);

            byte[] output = File.ReadAllBytes(outputPath);
            Assert.Equal(fixture.Length, output.Length);
            Assert.Equal(0x05060708u, BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(result.FieldFileOffset, 4)));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void KnownStaticOffsetMutationProducesRecoveredPlayerEffect()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            BileRawImage image = new BileRawImageReader().Read(fixture, "fixture.bin");
            int bmtiOffset = image.SemanticDocument.Clips[0].FileOffset;
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.AsSpan(bmtiOffset + 0x18, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.AsSpan(bmtiOffset + 0x0C, 4), 0);
            File.WriteAllBytes(inputPath, fixture);

            BileFieldMutationResult result = new BileFieldMutationService().PatchField(
                inputPath,
                outputPath,
                new BileFieldMutationRequest(
                    "BMTI",
                    RecordIndex: 0,
                    FieldOffset: 0x08,
                    Width: 4,
                    ExpectedOldValue: 0x80000000u,
                    NewValue: 0x3F800000u));

            Assert.Equal("ObservedEffectInRecoveredPlayer", result.RecoveredPlayerEffect);
            Assert.NotEqual(result.OriginalPlayerFingerprints.ClipGraphHash, result.MutatedPlayerFingerprints.ClipGraphHash);
            Assert.NotEqual(result.OriginalPlayerFingerprints.DrawCommandHash, result.MutatedPlayerFingerprints.DrawCommandHash);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SectionHeaderMutationUsesRecordIndexMinusOneAndStaysInsideTheHeaderField()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());

            BileFieldMutationResult result = new BileFieldMutationService().PatchField(
                inputPath,
                outputPath,
                new BileFieldMutationRequest(
                    "BELE",
                    RecordIndex: -1,
                    FieldOffset: 0x0C,
                    Width: 4,
                    ExpectedOldValue: 0xA1B2C3D4u,
                    NewValue: 0x10203040u));

            Assert.Equal(-1, result.RecordIndex);
            Assert.Equal(16, result.RecordSize);
            Assert.Equal("NoObservedEffectInRecoveredPlayer", result.RecoveredPlayerEffect);
            Assert.True(result.ExpectedChangedOffsets.SequenceEqual(result.ActualChangedOffsets));
            Assert.All(result.ActualChangedOffsets, offset =>
                Assert.InRange(offset, result.FieldFileOffset, result.FieldFileOffset + 3));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExpectedOldValueMismatchDoesNotCreateOutput()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new BileFieldMutationService().PatchField(
                    inputPath,
                    outputPath,
                    new BileFieldMutationRequest("BMTI", 0, 0x10, 4, 0, 1)));

            Assert.Contains("Expected", exception.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(outputPath));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("BRTS", 0, 0, 1)]
    [InlineData("BMTI", 0, 55, 2)]
    [InlineData("BMTI", 2, 0, 4)]
    public void InvalidMutationTargetDoesNotCreateOutput(
        string section,
        int recordIndex,
        int fieldOffset,
        int width)
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());

            Assert.ThrowsAny<ArgumentException>(() =>
                new BileFieldMutationService().PatchField(
                    inputPath,
                    outputPath,
                    new BileFieldMutationRequest(section, recordIndex, fieldOffset, width, 0, 1)));

            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PatchFieldCliReportsHashesOffsetsAndRecoveredPlayerResult()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                [
                    "patch-field",
                    inputPath,
                    outputPath,
                    "BMTI",
                    "0",
                    "0x10",
                    "4",
                    "0x01020304",
                    "0x05060708",
                ],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Changed-byte set matches: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Structural validation: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Recovered player effect: NoObservedEffectInRecoveredPlayer", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Original clip graph hash:", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Mutated draw-command hash:", output.ToString(), StringComparison.Ordinal);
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
            "wc4-animation-studio-mutation-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

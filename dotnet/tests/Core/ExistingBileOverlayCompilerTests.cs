// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Security.Cryptography;
using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.ProjectModel;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class ExistingBileOverlayCompilerTests
{
    [Fact]
    public void BuildAppliesAllOperationsAndPublishesOnlyTheExpectedByteUnion()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            byte[] sourceBytes = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(sourcePath, sourceBytes);
            new BileProjectImportService().Import(sourcePath, projectPath);
            ProjectEditSetService editService = new();
            editService.Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u);
            editService.Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BelePlaybackMode,
                0,
                1u);

            ExistingBileOverlayBuildResult result = new ExistingBileOverlayCompiler().Build(
                projectPath,
                sourcePath,
                outputPath);

            Assert.True(result.ChangedByteUnionMatches);
            Assert.True(result.StructuralValidationSucceeded);
            Assert.Equal(2, result.OperationCount);
            Assert.Equal(result.ExpectedChangedOffsets.ToArray(), result.ActualChangedOffsets.ToArray());
            Assert.Equal(5, result.ActualChangedOffsets.Length);
            Assert.NotEqual(result.InputSha256, result.OutputSha256);
            Assert.Equal(AnimationStudioProjectValidationState.RepositoryValidated, result.OutputValidationState);
            Assert.True(result.RequiresOriginalGameValidation);
            Assert.True(result.OriginalPlayerFingerprints.Succeeded);
            Assert.True(result.OutputPlayerFingerprints.Succeeded);
            Assert.Equal(2, result.Operations.Length);
            Assert.Equal(["edit-0001", "edit-0002"], result.Operations.Select(operation => operation.OperationId));

            byte[] outputBytes = File.ReadAllBytes(outputPath);
            Assert.Equal(sourceBytes.Length, outputBytes.Length);
            BileRawImage output = new BileRawImageReader().Read(outputBytes, outputPath);
            int elementOffset = output.SemanticDocument.Elements[0].FileOffset;
            Assert.Equal(0x11223344u, BinaryPrimitives.ReadUInt32LittleEndian(outputBytes.AsSpan(elementOffset + 0x18, 4)));
            Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(outputBytes.AsSpan(elementOffset + 0x20, 4)));

            // Compare physical words after reading the candidate back from disk.
            int clipOffset = output.SemanticDocument.Clips[0].FileOffset;
            foreach (int opaqueOffset in new[] { elementOffset + 0x24, elementOffset + 0x28,
                         clipOffset + 0x10, clipOffset + 0x14, clipOffset + 0x34 })
            {
                Assert.Equal(sourceBytes.AsSpan(opaqueOffset, 4).ToArray(),
                    outputBytes.AsSpan(opaqueOffset, 4).ToArray());
            }
            Assert.Equal(sourceBytes, File.ReadAllBytes(sourcePath));
            Assert.Empty(Directory.EnumerateFiles(directory, ".*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WrongExternalSourceFailsBeforeCreatingOutput()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string wrongSourcePath = Path.Combine(directory, "wrong.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(sourcePath, fixture);
            new BileProjectImportService().Import(sourcePath, projectPath);
            new ProjectEditSetService().Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u);
            fixture = fixture.ToArray();
            fixture[36] ^= 1;
            File.WriteAllBytes(wrongSourcePath, fixture);

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new ExistingBileOverlayCompiler().Build(projectPath, wrongSourcePath, outputPath));

            Assert.Contains("SHA-256", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outputPath));
            Assert.Empty(Directory.EnumerateFiles(directory, ".*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ReSignedTamperedOperationIsRejectedByTheCurrentPlanner()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            BileProjectImportResult import = new BileProjectImportService().Import(sourcePath, projectPath);
            ProjectEditSetAppendResult append = new ProjectEditSetService().Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u);
            AnimationStudioProjectEditSetStore editStore = new();
            AnimationStudioProjectEditSet editSet = editStore.Load(append.EditSetPath);
            AnimationStudioProjectEditOperation tampered = editSet.Operations[0] with
            {
                ExpectedOldValue = 0x12345678u,
            };
            editStore.Save(append.EditSetPath, editSet with { Operations = [tampered] });
            string newEditSetSha256 = HashFile(append.EditSetPath);
            AnimationStudioProjectManifestStore manifestStore = new();
            AnimationStudioProjectManifest manifest = manifestStore.Load(import.ManifestPath);
            manifestStore.Save(import.ManifestPath, manifest with { EditSetSha256 = newEditSetSha256 });

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new ExistingBileOverlayCompiler().Build(projectPath, sourcePath, outputPath));

            Assert.Contains("safe-edit plan", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outputPath));
            Assert.Empty(Directory.EnumerateFiles(directory, ".*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExistingOutputIsNeverOverwritten()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);
            new ProjectEditSetService().Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u);
            File.WriteAllText(outputPath, "sentinel");

            Assert.Throws<IOException>(() =>
                new ExistingBileOverlayCompiler().Build(projectPath, sourcePath, outputPath));

            Assert.Equal("sentinel", File.ReadAllText(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BuildExistingCliPublishesRepositoryValidatedOutput()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);
            new ProjectEditSetService().Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u);
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["build-existing", projectPath, sourcePath, outputPath],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Operations: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Changed-byte union matches: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Output validation state: RepositoryValidated", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Requires original-game validation: True", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-overlay-compiler-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

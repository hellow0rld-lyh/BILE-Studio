// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.ProjectModel;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class AnimationStudioProjectImportTests
{
    [Fact]
    public void ImportCreatesVersionedProjectMetadataWithoutCopyingTheBilePayload()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());

            BileProjectImportResult result = new BileProjectImportService().Import(sourcePath, projectPath);

            Assert.Equal(AnimationStudioProjectOrigin.ImportedOriginal, result.Origin);
            Assert.Equal(AnimationStudioCompileStrategy.PreserveExact, result.CompileStrategy);
            Assert.Equal(AnimationStudioProjectValidationState.ImportedUnmodified, result.ValidationState);
            Assert.False(result.OriginalPayloadCopied);
            Assert.Equal(13, result.RecordIdentityCount);
            Assert.Equal(1, result.MotionCount);
            Assert.True(File.Exists(result.ManifestPath));
            Assert.True(File.Exists(result.RecordIdentityPath));
            Assert.True(File.Exists(Path.Combine(projectPath, "raw", "README.md")));
            Assert.False(File.Exists(Path.Combine(projectPath, "raw", "sample.bin")));
            Assert.True(Directory.Exists(Path.Combine(projectPath, "assets")));
            Assert.True(Directory.Exists(Path.Combine(projectPath, "motions")));
            Assert.True(Directory.Exists(Path.Combine(projectPath, "metadata")));

            AnimationStudioProjectManifest manifest =
                new AnimationStudioProjectManifestStore().Load(result.ManifestPath);
            Assert.Equal(2, manifest.FormatVersion);
            Assert.Equal("sample", manifest.ProjectId);
            Assert.Equal(AnimationStudioRawPayloadState.ExternalReferenceRequired, manifest.Source!.RawPayloadState);
            Assert.Equal("sample.bin", manifest.Source.OriginalFileName);
            Assert.Equal("raw/sample.bin", manifest.Source.BilePath);
            Assert.Equal(result.SourceSha256, manifest.Source.BileSha256);
            Assert.Equal("metadata/record-identities.json", manifest.RecordIdentityIndexPath);
            Assert.Equal(13, manifest.RecordIdentityCount);
            Assert.Equal(["root"], manifest.Motions);
            Assert.Equal("false", manifest.Metadata["sourcePayloadCopied"]);
            Assert.Equal("PreserveRaw", manifest.Metadata["rawUnknownStrategy"]);

            AnimationStudioRecordIdentityIndex identityIndex =
                new AnimationStudioRecordIdentityIndexStore().Load(result.RecordIdentityPath);
            Assert.Equal(result.SourceSha256, identityIndex.SourceBileSha256);
            Assert.Equal(13, identityIndex.Entries.Count);
            Assert.Contains(identityIndex.Entries, entry =>
                entry.Kind == AnimationStudioRecordIdentityKind.SectionHeader &&
                entry.SectionName == "BILE" &&
                entry.RecordIndex == -1 &&
                entry.FileOffset == 0 &&
                entry.Size == 20);
            Assert.Contains(identityIndex.Entries, entry =>
                entry.Kind == AnimationStudioRecordIdentityKind.Record &&
                entry.SectionName == "BMTI" &&
                entry.RecordIndex == 0 &&
                entry.Size == 56);
            Assert.Contains(identityIndex.Entries, entry =>
                entry.Kind == AnimationStudioRecordIdentityKind.StringPool &&
                entry.SectionName == "BRTS" &&
                entry.RecordIndex == 0);

            string projectText = File.ReadAllText(result.ManifestPath) +
                                 File.ReadAllText(result.RecordIdentityPath) +
                                 File.ReadAllText(Path.Combine(projectPath, "raw", "README.md"));
            Assert.DoesNotContain(sourcePath, projectText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToHexString(File.ReadAllBytes(sourcePath)), projectText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ImportIsAtomicAndRefusesAnExistingDestination()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "existing-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            Directory.CreateDirectory(projectPath);
            string sentinelPath = Path.Combine(projectPath, "sentinel.txt");
            File.WriteAllText(sentinelPath, "keep");

            Assert.Throws<IOException>(() =>
                new BileProjectImportService().Import(sourcePath, projectPath));

            Assert.Equal("keep", File.ReadAllText(sentinelPath));
            Assert.Single(Directory.EnumerateFileSystemEntries(projectPath));
            Assert.Empty(Directory.EnumerateDirectories(directory, ".*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BuildCommandValidatesTheProjectButReturnsNoGoWithoutCreatingOutput()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["build", projectPath, outputPath],
                output,
                error);

            Assert.Equal(4, exitCode);
            Assert.Contains("Build status: NoGo", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Compile strategy: PreserveExact", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Record identity index validated: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("external", error.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ImportCliCreatesTheSameReferenceOnlyProject()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "cli-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["import", sourcePath, projectPath],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Origin: ImportedOriginal", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Compile strategy: PreserveExact", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Original payload copied: False", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(projectPath, "project.json")));
            Assert.False(File.Exists(Path.Combine(projectPath, "raw", "sample.bin")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void NewUnsupportedProjectCannotPretendToBeValidatedOrBuildable()
    {
        AnimationStudioProjectManifest manifest = new()
        {
            ProjectId = "new-project",
            DisplayName = "New Project",
            Origin = AnimationStudioProjectOrigin.NewUnsupported,
            CompileStrategy = AnimationStudioCompileStrategy.NewBileGeneration,
            ValidationState = AnimationStudioProjectValidationState.OriginalValidated,
        };

        AnimationStudioProjectValidationResult validation =
            AnimationStudioProjectValidator.Validate(manifest);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, error =>
            error.Contains("must remain Unsupported", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordIdentityIndexRejectsDuplicateLogicalRecords()
    {
        string directory = CreateTemporaryDirectory();
        string path = Path.Combine(directory, "record-identities.json");
        try
        {
            AnimationStudioRecordIdentity duplicate = new()
            {
                Kind = AnimationStudioRecordIdentityKind.Record,
                SectionName = "BELE",
                RecordIndex = 0,
                FileOffset = 36,
                Size = 44,
                RawSha256 = new string('a', 64),
            };
            AnimationStudioRecordIdentityIndex index = new()
            {
                SourceBileSha256 = new string('b', 64),
                Entries = [duplicate, duplicate with { FileOffset = 80 }],
            };

            Assert.Throws<InvalidDataException>(() =>
                new AnimationStudioRecordIdentityIndexStore().Save(path, index));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VersionOneManifestIsExplicitlyRejectedInsteadOfSilentlyUpgraded()
    {
        AnimationStudioProjectManifest manifest = new()
        {
            FormatVersion = 1,
            ProjectId = "legacy-project",
            DisplayName = "Legacy Project",
            Origin = AnimationStudioProjectOrigin.NewUnsupported,
            CompileStrategy = AnimationStudioCompileStrategy.NewBileGeneration,
            ValidationState = AnimationStudioProjectValidationState.Unsupported,
        };

        AnimationStudioProjectValidationResult validation =
            AnimationStudioProjectValidator.Validate(manifest);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, error =>
            error.Contains("Unsupported project format version 1", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildRejectsTamperedIdentityIndexBeforeCapabilityEvaluation()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            BileProjectImportResult import =
                new BileProjectImportService().Import(sourcePath, projectPath);
            AnimationStudioRecordIdentityIndexStore store = new();
            AnimationStudioRecordIdentityIndex index = store.Load(import.RecordIdentityPath);
            store.Save(
                import.RecordIdentityPath,
                index with { SourceBileSha256 = new string('f', 64) });
            AnimationStudioProjectManifest manifest =
                new AnimationStudioProjectManifestStore().Load(import.ManifestPath);

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new BileCompilationGate().Evaluate(
                    new BileBuildRequest(manifest, projectPath, outputPath)));

            Assert.Contains("disagree", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outputPath));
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
            "wc4-animation-studio-project-import-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

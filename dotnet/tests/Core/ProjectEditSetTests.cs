// SPDX-License-Identifier: GPL-3.0-only

using System.Security.Cryptography;
using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.ProjectModel;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class ProjectEditSetTests
{
    [Fact]
    public void AppendCreatesBoundConditionalOperationAndTransitionsManifest()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            BileProjectImportResult import = new BileProjectImportService().Import(sourcePath, projectPath);

            ProjectEditSetAppendResult result = new ProjectEditSetService().Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                recordIndex: 0,
                newRawValue: 0x11223344u);

            Assert.Equal("edit-0001", result.Operation.OperationId);
            Assert.Equal(AnimationStudioProjectEditKind.BeleColour, result.Operation.Kind);
            Assert.Equal("BELE", result.Operation.SectionName);
            Assert.Equal(0x18, result.Operation.FieldOffset);
            Assert.Equal(4, result.Operation.Width);
            Assert.Equal(0xFFFFFFFFu, result.Operation.ExpectedOldValue);
            Assert.Equal(0x11223344u, result.Operation.NewValue);
            Assert.Equal("Conditional", result.Operation.Status);
            Assert.True(result.Operation.RequiresRecoveredPlayerValidation);
            Assert.True(result.Operation.RequiresOriginalGameValidation);
            Assert.Equal(AnimationStudioProjectOrigin.ImportedModified, result.Origin);
            Assert.Equal(AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit, result.CompileStrategy);
            Assert.Equal(AnimationStudioProjectValidationState.RepositoryValidated, result.ValidationState);

            AnimationStudioProjectManifest manifest =
                new AnimationStudioProjectManifestStore().Load(import.ManifestPath);
            Assert.Equal(AnimationStudioProjectOrigin.ImportedModified, manifest.Origin);
            Assert.Equal("metadata/edit-set.json", manifest.EditSetPath);
            Assert.Equal(1, manifest.EditOperationCount);
            Assert.Equal(result.EditSetSha256, manifest.EditSetSha256);

            AnimationStudioProjectEditSet editSet =
                new AnimationStudioProjectEditSetStore().Load(result.EditSetPath);
            Assert.Single(editSet.Operations);
            Assert.Equal(import.SourceSha256, editSet.SourceBileSha256);
            Assert.Equal(HashFile(import.RecordIdentityPath), editSet.RecordIdentityIndexSha256);

            AnimationStudioRecordIdentityIndex identities =
                new AnimationStudioRecordIdentityIndexStore().Load(import.RecordIdentityPath);
            string expectedRecordHash = identities.Entries.Single(entry =>
                entry.Kind == AnimationStudioRecordIdentityKind.Record &&
                entry.SectionName == "BELE" &&
                entry.RecordIndex == 0).RawSha256;
            Assert.Equal(expectedRecordHash, result.Operation.BaseRecordRawSha256);

            BileBuildEligibility eligibility = new BileCompilationGate().Evaluate(
                new BileBuildRequest(manifest, projectPath, Path.Combine(directory, "output.bin")));
            Assert.False(eligibility.CanBuild);
            Assert.True(eligibility.RecordIdentityIndexValidated);
            Assert.True(eligibility.ProjectEditSetValidated);
            Assert.Contains("build-existing", eligibility.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(directory, "output.bin")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AppendSecondOperationPreservesFirstAndUsesDeterministicIds()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);
            ProjectEditSetService service = new();
            service.Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u);

            ProjectEditSetAppendResult second = service.Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.BelePlaybackMode,
                0,
                1u);

            Assert.Equal("edit-0002", second.Operation.OperationId);
            Assert.Equal(2, second.EditOperationCount);
            AnimationStudioProjectEditSet editSet =
                new AnimationStudioProjectEditSetStore().Load(second.EditSetPath);
            Assert.Equal(["edit-0001", "edit-0002"], editSet.Operations.Select(operation => operation.OperationId));
            Assert.Equal(AnimationStudioProjectEditKind.BeleColour, editSet.Operations[0].Kind);
            Assert.Equal(AnimationStudioProjectEditKind.BelePlaybackMode, editSet.Operations[1].Kind);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WrongSourceAndNoGoKindLeaveTheImportedProjectUnchanged()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string wrongSourcePath = Path.Combine(directory, "wrong.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(sourcePath, fixture);
            fixture = fixture.ToArray();
            fixture[36] ^= 1;
            File.WriteAllBytes(wrongSourcePath, fixture);
            BileProjectImportResult import = new BileProjectImportService().Import(sourcePath, projectPath);
            byte[] originalManifest = File.ReadAllBytes(import.ManifestPath);
            string editSetPath = Path.Combine(projectPath, "metadata", "edit-set.json");
            ProjectEditSetService service = new();

            Assert.Throws<InvalidDataException>(() => service.Append(
                projectPath,
                wrongSourcePath,
                ExistingBileEditKind.BeleColour,
                0,
                0x11223344u));
            Assert.Throws<InvalidDataException>(() => service.Append(
                projectPath,
                sourcePath,
                ExistingBileEditKind.RecordInsertionOrDeletion,
                0,
                1u));

            Assert.Equal(originalManifest, File.ReadAllBytes(import.ManifestPath));
            Assert.False(File.Exists(editSetPath));
            Assert.Empty(Directory.EnumerateFiles(projectPath, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EditSetStoreRejectsDuplicateTargets()
    {
        string directory = CreateTemporaryDirectory();
        string path = Path.Combine(directory, "edit-set.json");
        try
        {
            AnimationStudioProjectEditOperation first = CreateOperation("edit-0001", 0x11223344u);
            AnimationStudioProjectEditSet editSet = new()
            {
                SourceBileSha256 = new string('a', 64),
                RecordIdentityIndexSha256 = new string('b', 64),
                Operations = [first, first with { OperationId = "edit-0002", NewValue = 0x55667788u }],
            };

            Assert.Throws<InvalidDataException>(() =>
                new AnimationStudioProjectEditSetStore().Save(path, editSet));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PlanEditCliCreatesRepositoryValidatedEditSet()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["plan-edit", projectPath, sourcePath, "BeleColour", "0", "0x11223344"],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Operation ID: edit-0001", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Status: Conditional", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Origin: ImportedModified", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(projectPath, "metadata", "edit-set.json")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ImportedModifiedRejectsUnsupportedValidationState()
    {
        AnimationStudioProjectManifest manifest = new()
        {
            ProjectId = "invalid-modified",
            DisplayName = "Invalid Modified",
            Origin = AnimationStudioProjectOrigin.ImportedModified,
            CompileStrategy = AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit,
            ValidationState = AnimationStudioProjectValidationState.Unsupported,
            Source = new AnimationStudioSourceReference
            {
                BilePath = "raw/sample.bin",
                OriginalFileName = "sample.bin",
                BileSha256 = new string('a', 64),
                RawPayloadState = AnimationStudioRawPayloadState.ExternalReferenceRequired,
            },
            RecordIdentityIndexPath = "metadata/record-identities.json",
            RecordIdentityCount = 1,
            EditSetPath = "metadata/edit-set.json",
            EditSetSha256 = new string('b', 64),
            EditOperationCount = 1,
        };

        AnimationStudioProjectValidationResult validation =
            AnimationStudioProjectValidator.Validate(manifest);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, error =>
            error.Contains("RepositoryValidated or OriginalValidated", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildGateRejectsTamperedEditSetAsIntegrityFailure()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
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
            File.AppendAllText(append.EditSetPath, " ");
            AnimationStudioProjectManifest manifest =
                new AnimationStudioProjectManifestStore().Load(import.ManifestPath);

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new BileCompilationGate().Evaluate(
                    new BileBuildRequest(manifest, projectPath, Path.Combine(directory, "output.bin"))));

            Assert.Contains("disagree", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(directory, "output.bin")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AnimationStudioProjectEditOperation CreateOperation(string operationId, uint newValue) => new()
    {
        OperationId = operationId,
        Kind = AnimationStudioProjectEditKind.BeleColour,
        ContractVersion = "ExistingBileSafeEditContract/v1",
        SectionName = "BELE",
        RecordIndex = 0,
        FieldOffset = 0x18,
        Width = 4,
        ExpectedOldValue = 0xFFFFFFFFu,
        NewValue = newValue,
        BaseRecordRawSha256 = new string('c', 64),
        Status = "Conditional",
        RequiresRecoveredPlayerValidation = true,
        RequiresOriginalGameValidation = true,
    };

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-project-edit-set-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.Core;
using Xunit;
using WC4.AnimationStudio.ProjectModel;

namespace WC4.AnimationStudio.Tests;

public sealed class AnimationStudioFoundationTests
{
    [Fact]
    public void ControlledEditingStageAllowsOnlyExistingBileOverlayWriting()
    {
        AnimationStudioFoundationInfo foundation = AnimationStudioFoundationInfo.Current;

        Assert.Equal(AnimationStudioStage.ControlledEditing, foundation.Stage);
        Assert.True(foundation.Capabilities.CanInspectBile);
        Assert.True(foundation.Capabilities.CanRoundTripBileExact);
        Assert.True(foundation.Capabilities.CanCompareBile);
        Assert.True(foundation.Capabilities.CanPatchSingleField);
        Assert.True(foundation.Capabilities.CanValidateKnownFieldEdit);
        Assert.True(foundation.Capabilities.CanImportProject);
        Assert.True(foundation.Capabilities.CanManageProjectEditSet);
        Assert.True(foundation.Capabilities.CanCompileExistingBileOverlay);
        Assert.True(foundation.Capabilities.CanValidateBileCorpusCanonical);
        Assert.True(foundation.Capabilities.CanEvaluateProjectBuild);
        Assert.True(foundation.Capabilities.CanLoadProjectManifest);
        Assert.True(foundation.Capabilities.CanWriteProjectManifest);
        Assert.True(foundation.Capabilities.CanCloneExistingBilePrototype);
        Assert.False(foundation.Capabilities.CanWriteBile);
        Assert.False(foundation.Capabilities.CanEditAnimation);
        Assert.True(foundation.Capabilities.CanLaunchVisualEditor);
    }

    [Fact]
    public void ProjectManifestRoundTripsThroughJsonStore()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wc4-animation-studio-tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, AnimationStudioProjectLayout.ManifestFileName);
        try
        {
            AnimationStudioProjectManifest expected = new()
            {
                ProjectId = "sample-project",
                DisplayName = "Sample Project",
                Origin = AnimationStudioProjectOrigin.ImportedOriginal,
                CompileStrategy = AnimationStudioCompileStrategy.PreserveExact,
                ValidationState = AnimationStudioProjectValidationState.ImportedUnmodified,
                Source = new AnimationStudioSourceReference
                {
                    BilePath = "raw/sample.bin",
                    OriginalFileName = "sample.bin",
                    BileSha256 = new string('a', 64),
                    RawPayloadState = AnimationStudioRawPayloadState.ProjectRelativeRawCopy,
                    AtlasPath = "assets/sample.xml",
                    TexturePath = "assets/sample.png",
                },
                RecordIdentityIndexPath = "metadata/record-identities.json",
                RecordIdentityCount = 1,
                Motions = ["standby", "move"],
                Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["stage"] = "0",
                },
            };

            AnimationStudioProjectManifestStore store = new();
            store.Save(path, expected);
            AnimationStudioProjectManifest actual = store.Load(path);

            Assert.Equal(expected.ProjectId, actual.ProjectId);
            Assert.Equal(expected.DisplayName, actual.DisplayName);
            Assert.Equal(expected.Origin, actual.Origin);
            Assert.Equal(expected.CompileStrategy, actual.CompileStrategy);
            Assert.Equal(expected.ValidationState, actual.ValidationState);
            Assert.Equal(expected.Source, actual.Source);
            Assert.Equal(expected.RecordIdentityIndexPath, actual.RecordIdentityIndexPath);
            Assert.Equal(expected.RecordIdentityCount, actual.RecordIdentityCount);
            Assert.Equal(expected.Motions, actual.Motions);
            Assert.Equal("0", actual.Metadata["stage"]);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("C:\\absolute\\source.bin")]
    [InlineData("../outside.bin")]
    [InlineData("assets/../../outside.bin")]
    public void ProjectManifestRejectsUnsafeSourcePaths(string bilePath)
    {
        AnimationStudioProjectManifest manifest = new()
        {
            ProjectId = "unsafe-project",
            DisplayName = "Unsafe Project",
            Source = new AnimationStudioSourceReference
            {
                BilePath = bilePath,
                OriginalFileName = "source.bin",
            },
        };

        AnimationStudioProjectValidationResult result = AnimationStudioProjectValidator.Validate(manifest);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("Source.BilePath", StringComparison.Ordinal));
    }

    [Fact]
    public void BileCompilationGateFailsBeforeCreatingOutput()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wc4-animation-studio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string outputPath = Path.Combine(directory, "output.bin");
            var project = new AnimationStudioProjectManifest
            {
                ProjectId = "write-gate",
                DisplayName = "Write Gate",
                Origin = AnimationStudioProjectOrigin.NewUnsupported,
                CompileStrategy = AnimationStudioCompileStrategy.NewBileGeneration,
            };
            var request = new BileBuildRequest(project, directory, outputPath);
            var gate = new BileCompilationGate();

            Assert.False(gate.IsAvailable);
            BileBuildEligibility eligibility = gate.Evaluate(request);
            Assert.False(eligibility.CanBuild);
            Assert.Equal("NoGo", eligibility.Status);
            Assert.Equal("New BILE generation is NoGo.", eligibility.Reason);
            var exception = Assert.Throws<AnimationStudioCapabilityException>(() => gate.Build(request));
            Assert.Equal("BileProjectBuild", exception.Capability);
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

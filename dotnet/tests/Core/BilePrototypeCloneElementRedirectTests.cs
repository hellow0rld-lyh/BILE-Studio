// SPDX-License-Identifier: GPL-3.0-only

using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BilePrototypeCloneElementRedirectTests
{
    [Fact]
    public void RedirectChangesOnlyCloneChildAndPreservesSourceClosure()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "source.bin");
        string clonePath = Path.Combine(directory, "clone.bin");
        string outputPath = Path.Combine(directory, "redirected.bin");
        try
        {
            File.WriteAllBytes(sourcePath, CreateTwoChildFixture());
            BilePrototypeClipCloneResult clone =
                new BilePrototypeClipCloneService().Clone(sourcePath, clonePath, 0, "root_clone");

            BilePrototypeCloneElementRedirectResult result =
                new BilePrototypeCloneElementRedirectService().Redirect(
                    clonePath,
                    outputPath,
                    sourceClipIndex: 0,
                    cloneClipIndex: clone.CloneClipIndex,
                    targetCloneChildPosition: 0,
                    replacementSourceChildPosition: 1);

            Assert.Equal(0, result.SourceClipIndex);
            Assert.Equal(1, result.CloneClipIndex);
            Assert.Equal(2, result.TargetChildReferenceIndex);
            Assert.Equal(0, result.OriginalElementIndex);
            Assert.Equal(1, result.ReplacementElementIndex);
            Assert.Single(result.ActualChangedOffsets);
            Assert.True(result.SourceClosurePreserved);
            Assert.True(result.CloneOnlyReferenceChanged);
            Assert.True(result.StructuralValidationSucceeded);
            Assert.Equal("ObservedEffectInRecoveredPlayer", result.RecoveredPlayerEffect);
            Assert.Equal("RepositoryValidated", result.OutputValidationState);
            Assert.True(result.RequiresOriginalGameValidation);

            BileStructuralModel output = BileStructuralModel.Import(new BileRawImageReader().ReadFile(outputPath));
            BileStructuralClipRange sourceRange = output.GetClipRange(0);
            BileStructuralClipRange cloneRange = output.GetClipRange(1);
            Assert.Equal(
                [0, 1],
                output.ChildReferences
                    .Skip(sourceRange.ChildReferenceStart)
                    .Take(sourceRange.ChildReferenceCount)
                    .Select(child => child.ElementIndex));
            Assert.Equal(
                [1, 1],
                output.ChildReferences
                    .Skip(cloneRange.ChildReferenceStart)
                    .Take(cloneRange.ChildReferenceCount)
                    .Select(child => child.ElementIndex));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RedirectRejectsSameElementAndAlreadyModifiedClone()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "source.bin");
        string clonePath = Path.Combine(directory, "clone.bin");
        string firstOutput = Path.Combine(directory, "first.bin");
        string rejectedOutput = Path.Combine(directory, "rejected.bin");
        try
        {
            File.WriteAllBytes(sourcePath, CreateTwoChildFixture());
            _ = new BilePrototypeClipCloneService().Clone(sourcePath, clonePath, 0, "root_clone");
            BilePrototypeCloneElementRedirectService service = new();

            Assert.Throws<ArgumentException>(() => service.Redirect(
                clonePath,
                rejectedOutput,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                replacementSourceChildPosition: 0));
            Assert.False(File.Exists(rejectedOutput));

            _ = service.Redirect(
                clonePath,
                firstOutput,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                replacementSourceChildPosition: 1);
            InvalidDataException exception = Assert.Throws<InvalidDataException>(() => service.Redirect(
                firstOutput,
                rejectedOutput,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 1,
                replacementSourceChildPosition: 0));
            Assert.Contains("identity-equivalent", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(rejectedOutput));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RedirectCloneElementCliPublishesRepositoryValidatedOutput()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "source.bin");
        string clonePath = Path.Combine(directory, "clone.bin");
        string outputPath = Path.Combine(directory, "redirected.bin");
        try
        {
            File.WriteAllBytes(sourcePath, CreateTwoChildFixture());
            _ = new BilePrototypeClipCloneService().Clone(sourcePath, clonePath, 0, "root_clone");
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["redirect-clone-element", clonePath, outputPath, "0", "1", "0", "1"],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Source/clone clips: 0/1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Target BXDI: 2", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Element redirect: 0 -> 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Source closure preserved: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Clone-only reference changed: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Recovered-player effect: ObservedEffectInRecoveredPlayer", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Original-game validation required: True", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static byte[] CreateTwoChildFixture()
    {
        BileRawImage image = new BileRawImageReader().Read(
            RawBileRoundTripTests.CreateFixture(),
            "two-child-source.bin");
        BileStructuralModel model = BileStructuralModel.Import(image);
        BileStructuralElement original = model.Elements[0];
        model.Elements.Add(original with
        {
            LocalAffine = new Affine2D(1, 0, 0, 1, 12, -4),
        });
        model.ChildReferences.Add(new BileStructuralChildReference(1, -1));
        model.KeySegments[0] = model.KeySegments[0] with { ChildCount = 2 };
        model.Clips[0] = model.Clips[0] with { TotalChildReferenceCount = 2 };
        model.Validate();
        return new BileStructuredRebuilder().Rebuild(model, "two-child-source.bin#fixture");
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-clone-element-redirect-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

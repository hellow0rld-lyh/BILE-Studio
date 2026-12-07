// SPDX-License-Identifier: GPL-3.0-only

using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BilePrototypeElementCloneAndRedirectTests
{
    [Fact]
    public void CloneAndRedirectAppendsExactIsolatedElementAndPreservesSource()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "source.bin");
        string clonePath = Path.Combine(directory, "clone.bin");
        string redirectedPath = Path.Combine(directory, "redirected.bin");
        string outputPath = Path.Combine(directory, "element-clone.bin");
        try
        {
            File.WriteAllBytes(sourcePath, CreateTwoChildFixture());
            _ = new BilePrototypeClipCloneService().Clone(sourcePath, clonePath, 0, "root_clone");
            _ = new BilePrototypeCloneElementRedirectService().Redirect(
                clonePath,
                redirectedPath,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                replacementSourceChildPosition: 1);

            BilePrototypeElementCloneAndRedirectResult result =
                new BilePrototypeElementCloneAndRedirectService().CloneAndRedirect(
                    redirectedPath,
                    outputPath,
                    sourceClipIndex: 0,
                    cloneClipIndex: 1,
                    targetCloneChildPosition: 0,
                    prototypeSourceChildPosition: 1);

            Assert.Equal(0, result.SourceClipIndex);
            Assert.Equal(1, result.CloneClipIndex);
            Assert.Equal(2, result.TargetChildReferenceIndex);
            Assert.Equal(1, result.PrototypeElementIndex);
            Assert.Equal(2, result.NewElementIndex);
            Assert.Equal(1, result.AddedElementCount);
            Assert.Equal(1, result.NewElementReferenceCount);
            Assert.Equal(result.InputSize + 44, result.OutputSize);
            Assert.True(result.OriginalElementPrefixPreserved);
            Assert.True(result.SourceClosurePreserved);
            Assert.True(result.CloneOnlyReferenceChanged);
            Assert.True(result.NewElementIsolated);
            Assert.True(result.PrototypeElementExactClone);
            Assert.True(result.StructuralValidationSucceeded);
            Assert.True(result.RecoveredPlayerSucceeded);
            Assert.True(result.FrameStatePreserved);
            Assert.True(result.SampleCardinalityPreserved);
            Assert.True(result.VisualSemanticsPreservedByExactClone);
            Assert.Equal("RepositoryValidated", result.OutputValidationState);
            Assert.True(result.RequiresOriginalGameValidation);

            BileStructuralModel output = BileStructuralModel.Import(new BileRawImageReader().ReadFile(outputPath));
            BileStructuralClipRange sourceRange = output.GetClipRange(0);
            BileStructuralClipRange cloneRange = output.GetClipRange(1);
            Assert.Equal(3, output.Elements.Count);
            Assert.Equal(output.Elements[1], output.Elements[2]);
            Assert.Equal(
                [0, 1],
                output.ChildReferences
                    .Skip(sourceRange.ChildReferenceStart)
                    .Take(sourceRange.ChildReferenceCount)
                    .Select(child => child.ElementIndex));
            Assert.Equal(
                [2, 1],
                output.ChildReferences
                    .Skip(cloneRange.ChildReferenceStart)
                    .Take(cloneRange.ChildReferenceCount)
                    .Select(child => child.ElementIndex));
            Assert.Single(output.ChildReferences, child => child.ElementIndex == 2);
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CloneAndRedirectRejectsIdentityCloneAndExistingOutput()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "source.bin");
        string clonePath = Path.Combine(directory, "clone.bin");
        string redirectedPath = Path.Combine(directory, "redirected.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, CreateTwoChildFixture());
            _ = new BilePrototypeClipCloneService().Clone(sourcePath, clonePath, 0, "root_clone");
            BilePrototypeElementCloneAndRedirectService service = new();

            InvalidDataException identityException = Assert.Throws<InvalidDataException>(() => service.CloneAndRedirect(
                clonePath,
                outputPath,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                prototypeSourceChildPosition: 1));
            Assert.Contains("expected prior clone-only BXDI redirect", identityException.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outputPath));

            _ = new BilePrototypeCloneElementRedirectService().Redirect(
                clonePath,
                redirectedPath,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                replacementSourceChildPosition: 1);
            File.WriteAllBytes(outputPath, [9, 8, 7]);
            Assert.Throws<IOException>(() => service.CloneAndRedirect(
                redirectedPath,
                outputPath,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                prototypeSourceChildPosition: 1));
            Assert.Equal([9, 8, 7], File.ReadAllBytes(outputPath));
            Assert.Throws<IOException>(() => service.CloneAndRedirect(
                redirectedPath,
                redirectedPath,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                prototypeSourceChildPosition: 1));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CloneRedirectElementCliPublishesRepositoryValidatedOutput()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "source.bin");
        string clonePath = Path.Combine(directory, "clone.bin");
        string redirectedPath = Path.Combine(directory, "redirected.bin");
        string outputPath = Path.Combine(directory, "element-clone.bin");
        try
        {
            File.WriteAllBytes(sourcePath, CreateTwoChildFixture());
            _ = new BilePrototypeClipCloneService().Clone(sourcePath, clonePath, 0, "root_clone");
            _ = new BilePrototypeCloneElementRedirectService().Redirect(
                clonePath,
                redirectedPath,
                sourceClipIndex: 0,
                cloneClipIndex: 1,
                targetCloneChildPosition: 0,
                replacementSourceChildPosition: 1);
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["clone-redirect-element", redirectedPath, outputPath, "0", "1", "0", "1"],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Source/clone clips: 0/1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Target BXDI: 2", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Prototype/new BELE: 1/2", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Added elements: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("New element references: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Prototype element exact clone: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Visual semantics preserved by exact clone: True", output.ToString(), StringComparison.Ordinal);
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
            "wc4-animation-studio-element-clone-redirect-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

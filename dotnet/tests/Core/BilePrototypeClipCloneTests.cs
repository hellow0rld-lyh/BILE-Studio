// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Text;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class BilePrototypeClipCloneTests
{
    [Fact]
    public void CloneAppendsOneEquivalentHierarchicalClipAndName()
    {
        string directory = CreateTemporaryDirectory();
        string input = Path.Combine(directory, "input.bin");
        string output = Path.Combine(directory, "output.bin");
        try
        {
            byte[] source = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(input, source);

            BilePrototypeClipCloneResult result =
                new BilePrototypeClipCloneService().Clone(input, output, 0, "root_clone");

            Assert.True(File.Exists(output));
            Assert.Equal(0, result.SourceClipIndex);
            Assert.Equal("root", result.SourceClipName);
            Assert.Equal(1, result.CloneClipIndex);
            Assert.Equal("root_clone", result.CloneClipName);
            Assert.Equal(1, result.OriginalClipCount);
            Assert.Equal(2, result.OutputClipCount);
            Assert.Equal(1, result.AddedLayerCount);
            Assert.Equal(1, result.AddedKeySegmentCount);
            Assert.Equal(1, result.AddedChildReferenceCount);
            Assert.Equal(0, result.AddedElementCount);
            Assert.True(result.OriginalRecordsPreserved);
            Assert.True(result.CloneClosureMatchesPrototype);
            Assert.True(result.StructuralValidationSucceeded);
            Assert.True(result.RecoveredPlayerEquivalent);
            Assert.Equal(result.SourceFingerprint.Sha256, result.CloneFingerprint.Sha256);
            Assert.Equal("RepositoryValidated", result.OutputValidationState);
            Assert.True(result.RequiresOriginalGameValidation);
            Assert.NotEqual(result.InputSha256, result.OutputSha256);
            Assert.True(result.OutputSize > result.InputSize);

            BileRawImage outputImage = new BileRawImageReader().ReadFile(output);
            BileDocument document = outputImage.SemanticDocument;
            Assert.Equal(2, document.Clips.Length);
            Assert.Equal(2, document.Layers.Length);
            Assert.Equal(2, document.KeySegments.Length);
            Assert.Equal(2, document.ChildReferences.Length);
            Assert.Single(document.Elements);
            Assert.Equal(["root", "root_clone"], document.Clips.Select(clip => clip.Name));
            Assert.Equal(result.SourceClipIndex, document.Clips[result.SourceClipIndex].AtlasImageIndex);
            Assert.Equal(result.CloneClipIndex, document.Clips[result.CloneClipIndex].AtlasImageIndex);
            BileRawSection strings = outputImage.Sections.Single(section => section.Name == "BRTS");
            byte[] stringPool = outputImage.Bytes
                .AsSpan(strings.PayloadOffset, strings.PayloadSize)
                .ToArray();
            Assert.True(stringPool.AsSpan().EndsWith("root_clone\0"u8));
            Assert.Equal((uint)"root\0unused\0root\0"u8.Length, result.AppendedStringOffset);
            Assert.Equal(Encoding.UTF8.GetByteCount("root_clone") + 1, result.AppendedStringByteCount);
            Assert.Equal(source, File.ReadAllBytes(input));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DuplicateClipNameIsRejectedWithoutOutput()
    {
        string directory = CreateTemporaryDirectory();
        string input = Path.Combine(directory, "input.bin");
        string output = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(input, RawBileRoundTripTests.CreateFixture());

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new BilePrototypeClipCloneService().Clone(input, output, 0, "root"));

            Assert.Contains("already exists", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(output));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StaticImagePrototypeIsRejected()
    {
        string directory = CreateTemporaryDirectory();
        string input = Path.Combine(directory, "static.bin");
        string output = Path.Combine(directory, "output.bin");
        try
        {
            byte[] bytes = RawBileRoundTripTests.CreateFixture();
            BileRawImage image = new BileRawImageReader().Read(bytes, "static.bin");
            BileRawSection clips = image.Sections.Single(section => section.Name == "BMTI");
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(clips.PayloadOffset + 24, 4),
                1);
            File.WriteAllBytes(input, bytes);

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new BilePrototypeClipCloneService().Clone(input, output, 0, "static_clone"));

            Assert.Contains("static-image", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RecursivePrototypeIsRejected()
    {
        string directory = CreateTemporaryDirectory();
        string input = Path.Combine(directory, "cycle.bin");
        string output = Path.Combine(directory, "output.bin");
        try
        {
            byte[] bytes = RawBileRoundTripTests.CreateFixture();
            BileRawImage image = new BileRawImageReader().Read(bytes, "cycle.bin");
            BileRawSection children = image.Sections.Single(section => section.Name == "BXDI");
            BinaryPrimitives.WriteInt32LittleEndian(
                bytes.AsSpan(children.PayloadOffset + 4, 4),
                0);
            File.WriteAllBytes(input, bytes);
            BileDocument document = new BileParser().Parse(bytes, "cycle.bin");
            Assert.NotEmpty(document.GraphCycles);

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new BilePrototypeClipCloneService().Clone(input, output, 0, "cycle_clone"));

            Assert.Contains("recursive graph cycle", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CloneClipCliPublishesValidatedOutput()
    {
        string directory = CreateTemporaryDirectory();
        string input = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(input, RawBileRoundTripTests.CreateFixture());
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = AnimationStudioCli.Run(
                ["clone-clip", input, outputPath, "0", "root_clone"],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Source: [0] root", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Clone:  [1] root_clone", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Recovered-player equivalent: True", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("Original-game validation required: True", output.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExistingOutputAndInPlaceMutationAreRejected()
    {
        string directory = CreateTemporaryDirectory();
        string input = Path.Combine(directory, "input.bin");
        string output = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(input, RawBileRoundTripTests.CreateFixture());
            File.WriteAllBytes(output, [9, 8, 7]);
            BilePrototypeClipCloneService service = new();

            Assert.Throws<IOException>(() => service.Clone(input, output, 0, "root_clone"));
            Assert.Throws<IOException>(() => service.Clone(input, input, 0, "root_clone"));
            Assert.Equal([9, 8, 7], File.ReadAllBytes(output));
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
            "wc4-animation-studio-prototype-clone-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

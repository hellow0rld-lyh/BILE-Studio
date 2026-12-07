// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class RawBileRoundTripTests
{
    [Fact]
    public void RawImagePreservesHeaderSectionsUnknownsFloatsAndStringPoolLayout()
    {
        byte[] fixture = CreateFixture();

        BileRawImage image = new BileRawImageReader().Read(fixture, "synthetic.bin");

        Assert.Equal(fixture, image.ToArray());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(fixture)).ToLowerInvariant(), image.Sha256);
        Assert.Equal(6, image.Sections.Length);
        Assert.Equal(0, image.PrefixPaddingSize);
        Assert.Equal(0, image.TrailingByteCount);
        Assert.Equal(0xA1B2C3D4u, image.Sections.Single(section => section.Name == "BELE").RawHeaderValue);
        Assert.Equal(0x80000000u, BinaryPrimitives.ReadUInt32LittleEndian(image.Bytes.AsSpan(36, 4)));

        BileDocument semantic = image.SemanticDocument;
        Assert.Equal(0xDEADBEEFu, semantic.Elements[0].Raw24);
        Assert.Equal(0xCAFEBABEu, semantic.Elements[0].Raw28);
        Assert.Equal(0x80000000u, semantic.Clips[0].Raw08);
        Assert.Equal(0x7FC00001u, semantic.Clips[0].Raw0C);

        BileRawSection strings = image.Sections.Single(section => section.Name == "BRTS");
        byte[] stringPool = image.Bytes.AsSpan(strings.PayloadOffset, strings.PayloadSize).ToArray();
        Assert.Equal("root\0unused\0root\0"u8.ToArray(), stringPool);
    }

    [Fact]
    public void PreserveExactRoundTripPublishesOnlyByteIdenticalParserReadableOutput()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            byte[] fixture = CreateFixture();
            File.WriteAllBytes(inputPath, fixture);

            BileRoundTripResult result = new BileExactRoundTripService().RoundTrip(inputPath, outputPath);

            Assert.True(result.ExactByteIdentity);
            Assert.Equal(BileWriteMode.PreserveExact, result.Mode);
            Assert.Equal(result.InputSha256, result.OutputSha256);
            Assert.Equal(fixture, File.ReadAllBytes(outputPath));
            Assert.Equal(6, new BileParser().ParseFile(outputPath).SectionCount);
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PreserveExactRefusesInPlaceOverwrite()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            byte[] fixture = CreateFixture();
            File.WriteAllBytes(inputPath, fixture);

            IOException exception = Assert.Throws<IOException>(() =>
                new BileExactRoundTripService().RoundTrip(inputPath, inputPath));

            Assert.Contains("overwrite", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(fixture, File.ReadAllBytes(inputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void InvalidInputDoesNotCreateOutput()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "invalid.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(inputPath, "NOPE"u8.ToArray());

            Assert.Throws<BileFormatException>(() =>
                new BileExactRoundTripService().RoundTrip(inputPath, outputPath));

            Assert.False(File.Exists(outputPath));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BinaryComparisonReportsExactChangedByteSetCardinality()
    {
        string directory = CreateTemporaryDirectory();
        string leftPath = Path.Combine(directory, "left.bin");
        string rightPath = Path.Combine(directory, "right.bin");
        try
        {
            byte[] left = CreateFixture();
            byte[] right = left.ToArray();
            right[36] ^= 0x01;
            right[40] ^= 0x10;
            File.WriteAllBytes(leftPath, left);
            File.WriteAllBytes(rightPath, right);

            BileBinaryComparison comparison = new BileExactRoundTripService().Compare(leftPath, rightPath);

            Assert.False(comparison.ExactByteIdentity);
            Assert.Equal(2, comparison.ChangedByteCount);
            Assert.Equal(36, comparison.FirstChangedOffset);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "wc4-animation-studio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static byte[] CreateFixture()
    {
        byte[] bele = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(bele.AsSpan(0, 4), 0x80000000u);
        WriteFloat(bele, 12, 1.0f);
        BinaryPrimitives.WriteUInt32LittleEndian(bele.AsSpan(24, 4), 0xFFFFFFFFu);
        BinaryPrimitives.WriteUInt32LittleEndian(bele.AsSpan(36, 4), 0xDEADBEEFu);
        BinaryPrimitives.WriteUInt32LittleEndian(bele.AsSpan(40, 4), 0xCAFEBABEu);

        byte[] bxdi = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(bxdi.AsSpan(0, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(bxdi.AsSpan(4, 4), -1);

        byte[] bmrf = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(bmrf.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bmrf.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bmrf.AsSpan(4, 4), 0x11223344u);

        byte[] byal = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(byal.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(byal.AsSpan(4, 4), 0x55667788u);

        byte[] bmti = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(8, 4), 0x80000000u);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(12, 4), 0x7FC00001u);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(16, 4), 0x01020304u);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(20, 4), 0x05060708u);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(24, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(28, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(32, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(36, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(40, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(44, 4), 0x99AABBCCu);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(48, 4), 0xDDEEFF00u);
        BinaryPrimitives.WriteUInt32LittleEndian(bmti.AsSpan(52, 4), 0x13579BDFu);

        byte[] brts = "root\0unused\0root\0"u8.ToArray();
        byte[] sections = Combine(
            FixedSection("BELE", bele, 1, 0xA1B2C3D4u),
            FixedSection("BXDI", bxdi, 1, 0x10203040u),
            FixedSection("BMRF", bmrf, 1, 0x50607080u),
            FixedSection("BYAL", byal, 1, 0x90A0B0C0u),
            FixedSection("BMTI", bmti, 1, 0x0BADF00Du),
            StringSection(brts));

        byte[] output = new byte[20 + sections.Length];
        "BILE"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), checked((uint)sections.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(12, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(14, 2), 6);
        WriteFloat(output, 16, 24.0f);
        sections.CopyTo(output, 20);
        return output;
    }

    private static byte[] FixedSection(string name, byte[] payload, int count, uint rawHeaderValue)
    {
        byte[] output = new byte[16 + payload.Length];
        Encoding.ASCII.GetBytes(name).CopyTo(output, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), checked((uint)output.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), checked((uint)count));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), rawHeaderValue);
        payload.CopyTo(output, 16);
        return output;
    }

    private static byte[] StringSection(byte[] payload)
    {
        byte[] output = new byte[12 + payload.Length];
        "BRTS"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), checked((uint)output.Length));
        payload.CopyTo(output, 12);
        return output;
    }

    private static byte[] Combine(params byte[][] arrays)
    {
        byte[] output = new byte[arrays.Sum(array => array.Length)];
        int offset = 0;
        foreach (byte[] array in arrays)
        {
            array.CopyTo(output, offset);
            offset += array.Length;
        }

        return output;
    }

    private static void WriteFloat(byte[] output, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));
}

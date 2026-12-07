// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileClipSemanticFingerprint(
    string Contract,
    string Sha256,
    int FrameCount,
    int PartStateCount,
    int DrawCommandCount,
    int DiagnosticCount);

public sealed record BilePrototypeClipCloneResult(
    string InputPath,
    string OutputPath,
    string InputSha256,
    string OutputSha256,
    long InputSize,
    long OutputSize,
    int SourceClipIndex,
    string SourceClipName,
    int CloneClipIndex,
    string CloneClipName,
    int OriginalClipCount,
    int OutputClipCount,
    int AddedLayerCount,
    int AddedKeySegmentCount,
    int AddedChildReferenceCount,
    int AddedElementCount,
    uint AppendedStringOffset,
    int AppendedStringByteCount,
    bool OriginalRecordsPreserved,
    bool CloneClosureMatchesPrototype,
    bool StructuralValidationSucceeded,
    bool RecoveredPlayerEquivalent,
    BileClipSemanticFingerprint SourceFingerprint,
    BileClipSemanticFingerprint CloneFingerprint,
    string OutputValidationState,
    bool RequiresOriginalGameValidation);

/// <summary>
/// Appends one non-static, non-cyclic BMTI clip by cloning its existing
/// BYAL/BMRF/BXDI closure. BELE records and referenced child clips are reused.
/// </summary>
public sealed class BilePrototypeClipCloneService
{
    private const int MaxNameUtf8Bytes = 4096;

    private readonly BileRawImageReader _reader;
    private readonly BileStructuredRebuilder _rebuilder;
    private readonly BileParser _parser;

    public BilePrototypeClipCloneService()
        : this(new BileRawImageReader(), new BileStructuredRebuilder(), new BileParser())
    {
    }

    public BilePrototypeClipCloneService(
        BileRawImageReader reader,
        BileStructuredRebuilder rebuilder,
        BileParser parser)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _rebuilder = rebuilder ?? throw new ArgumentNullException(nameof(rebuilder));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
    }

    public BilePrototypeClipCloneResult Clone(
        string inputPath,
        string outputPath,
        int sourceClipIndex,
        string newClipName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ValidateClipName(newClipName);
        string input = Path.GetFullPath(inputPath);
        string output = Path.GetFullPath(outputPath);
        EnsureDistinctPaths(input, output);
        if (File.Exists(output))
        {
            throw new IOException($"Prototype clone refuses to overwrite existing output: {output}");
        }

        BileRawImage inputImage = _reader.ReadFile(input);
        BileDocument inputDocument = inputImage.SemanticDocument;
        if ((uint)sourceClipIndex >= (uint)inputDocument.Clips.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceClipIndex),
                sourceClipIndex,
                $"Source clip index is outside [0,{inputDocument.Clips.Length - 1}].");
        }

        BileClip sourceDocumentClip = inputDocument.Clips[sourceClipIndex];
        if (sourceDocumentClip.IsStaticImage)
        {
            throw new InvalidDataException(
                $"Prototype clone v1 refuses static-image clip {sourceClipIndex} '{sourceDocumentClip.Name}'.");
        }

        if (sourceDocumentClip.LayerCount <= 0 || sourceDocumentClip.TotalKeySegmentCount <= 0)
        {
            throw new InvalidDataException(
                $"Prototype clone v1 requires a non-empty hierarchical clip; clip {sourceClipIndex} has " +
                $"layers/segments {sourceDocumentClip.LayerCount}/{sourceDocumentClip.TotalKeySegmentCount}.");
        }

        if (inputDocument.GraphCycles.Any(cycle => cycle.Contains(sourceClipIndex)))
        {
            throw new InvalidDataException(
                $"Prototype clone v1 refuses clip {sourceClipIndex} because it participates in a recursive graph cycle.");
        }

        BileStructuralModel model = BileStructuralModel.Import(inputImage);
        if (model.Clips.Any(clip => string.Equals(clip.Name, newClipName, StringComparison.Ordinal)))
        {
            throw new InvalidDataException($"BILE clip name '{newClipName}' already exists.");
        }

        BileStructuralElement[] originalElements = model.Elements.ToArray();
        BileStructuralChildReference[] originalChildren = model.ChildReferences.ToArray();
        BileStructuralKeySegment[] originalSegments = model.KeySegments.ToArray();
        BileStructuralLayer[] originalLayers = model.Layers.ToArray();
        BileStructuralClip[] originalClips = model.Clips.ToArray();
        byte[] originalStringPool = model.StringPool.ToArray();

        BileStructuralClipRange sourceRange = model.GetClipRange(sourceClipIndex);
        BileStructuralLayer[] clonedLayers = model.Layers
            .GetRange(sourceRange.LayerStart, sourceRange.LayerCount)
            .ToArray();
        BileStructuralKeySegment[] clonedSegments = model.KeySegments
            .GetRange(sourceRange.KeySegmentStart, sourceRange.KeySegmentCount)
            .ToArray();
        BileStructuralChildReference[] clonedChildren = model.ChildReferences
            .GetRange(sourceRange.ChildReferenceStart, sourceRange.ChildReferenceCount)
            .ToArray();

        uint stringOffset = AppendString(model, newClipName);
        int cloneClipIndex = model.Clips.Count;
        BileStructuralClip sourceClip = model.Clips[sourceClipIndex];
        model.Layers.AddRange(clonedLayers);
        model.KeySegments.AddRange(clonedSegments);
        model.ChildReferences.AddRange(clonedChildren);
        model.Clips.Add(sourceClip with
        {
            AtlasImageIndex = cloneClipIndex,
            StringOffset = stringOffset,
            Name = newClipName,
        });
        model.Validate();

        byte[] outputBytes = _rebuilder.Rebuild(model, output + "#prototype-clone");
        BileRawImage outputImage = _reader.Read(outputBytes, output + "#prototype-clone");
        BileStructuralModel reparsedModel = BileStructuralModel.Import(outputImage);
        bool originalRecordsPreserved = OriginalPrefixPreserved(
            reparsedModel,
            originalElements,
            originalChildren,
            originalSegments,
            originalLayers,
            originalClips,
            originalStringPool);
        bool closureMatches = CloneClosureMatchesPrototype(
            reparsedModel,
            sourceClipIndex,
            cloneClipIndex);
        if (!originalRecordsPreserved || !closureMatches)
        {
            throw new InvalidDataException(
                $"Prototype clone preservation gates failed: original={originalRecordsPreserved}, closure={closureMatches}.");
        }

        BileDocument outputDocument = _parser.Parse(outputBytes, output + "#prototype-clone");
        BileClipSemanticFingerprint sourceFingerprint =
            ComputeNormalizedFingerprint(outputDocument, sourceClipIndex);
        BileClipSemanticFingerprint cloneFingerprint =
            ComputeNormalizedFingerprint(outputDocument, cloneClipIndex);
        bool playerEquivalent = string.Equals(
            sourceFingerprint.Sha256,
            cloneFingerprint.Sha256,
            StringComparison.Ordinal) &&
            sourceFingerprint.FrameCount == cloneFingerprint.FrameCount &&
            sourceFingerprint.PartStateCount == cloneFingerprint.PartStateCount &&
            sourceFingerprint.DrawCommandCount == cloneFingerprint.DrawCommandCount &&
            sourceFingerprint.DiagnosticCount == cloneFingerprint.DiagnosticCount;
        if (!playerEquivalent)
        {
            throw new InvalidDataException(
                $"Recovered-player clone equivalence failed: {sourceFingerprint.Sha256} != {cloneFingerprint.Sha256}.");
        }

        string outputDirectory = Path.GetDirectoryName(output)
                                 ?? throw new InvalidDataException("Output path has no parent directory.");
        Directory.CreateDirectory(outputDirectory);
        string temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, outputBytes);
            BileRawImage published = _reader.ReadFile(temporaryPath);
            if (!string.Equals(published.Sha256, outputImage.Sha256, StringComparison.OrdinalIgnoreCase) ||
                !published.Bytes.AsSpan().SequenceEqual(outputBytes))
            {
                throw new IOException("Temporary prototype clone publication bytes do not match validated output.");
            }

            if (File.Exists(output))
            {
                throw new IOException($"Prototype clone output appeared before publication: {output}");
            }

            File.Move(temporaryPath, output, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }

        return new BilePrototypeClipCloneResult(
            input,
            output,
            inputImage.Sha256,
            outputImage.Sha256,
            inputImage.Size,
            outputImage.Size,
            sourceClipIndex,
            sourceClip.Name,
            cloneClipIndex,
            newClipName,
            originalClips.Length,
            reparsedModel.Clips.Count,
            sourceRange.LayerCount,
            sourceRange.KeySegmentCount,
            sourceRange.ChildReferenceCount,
            AddedElementCount: 0,
            stringOffset,
            Encoding.UTF8.GetByteCount(newClipName) + 1,
            originalRecordsPreserved,
            closureMatches,
            StructuralValidationSucceeded: true,
            playerEquivalent,
            sourceFingerprint,
            cloneFingerprint,
            OutputValidationState: "RepositoryValidated",
            RequiresOriginalGameValidation: true);
    }

    private static uint AppendString(BileStructuralModel model, string name)
    {
        byte[] encoded;
        try
        {
            encoded = new UTF8Encoding(false, true).GetBytes(name);
        }
        catch (EncoderFallbackException exception)
        {
            throw new InvalidDataException("New clip name is not valid Unicode for strict UTF-8 encoding.", exception);
        }

        if (encoded.Length > MaxNameUtf8Bytes)
        {
            throw new InvalidDataException(
                $"New clip name uses {encoded.Length} UTF-8 bytes; limit is {MaxNameUtf8Bytes}.");
        }

        uint offset = checked((uint)model.StringPool.Length);
        byte[] expanded = new byte[checked(model.StringPool.Length + encoded.Length + 1)];
        model.StringPool.CopyTo(expanded, 0);
        encoded.CopyTo(expanded, model.StringPool.Length);
        expanded[^1] = 0;
        model.StringPool = expanded;
        return offset;
    }

    private static bool OriginalPrefixPreserved(
        BileStructuralModel output,
        IReadOnlyList<BileStructuralElement> elements,
        IReadOnlyList<BileStructuralChildReference> children,
        IReadOnlyList<BileStructuralKeySegment> segments,
        IReadOnlyList<BileStructuralLayer> layers,
        IReadOnlyList<BileStructuralClip> clips,
        byte[] stringPool)
    {
        return output.Elements.SequenceEqual(elements) &&
               output.ChildReferences.Take(children.Count).SequenceEqual(children) &&
               output.KeySegments.Take(segments.Count).SequenceEqual(segments) &&
               output.Layers.Take(layers.Count).SequenceEqual(layers) &&
               output.Clips.Take(clips.Count).SequenceEqual(clips) &&
               output.StringPool.AsSpan(0, stringPool.Length).SequenceEqual(stringPool);
    }

    private static bool CloneClosureMatchesPrototype(
        BileStructuralModel model,
        int sourceClipIndex,
        int cloneClipIndex)
    {
        BileStructuralClip source = model.Clips[sourceClipIndex];
        BileStructuralClip clone = model.Clips[cloneClipIndex];
        if (clone with
            {
                AtlasImageIndex = source.AtlasImageIndex,
                Name = source.Name,
                StringOffset = source.StringOffset,
            } != source)
        {
            return false;
        }

        BileStructuralClipRange sourceRange = model.GetClipRange(sourceClipIndex);
        BileStructuralClipRange cloneRange = model.GetClipRange(cloneClipIndex);
        return sourceRange.LayerCount == cloneRange.LayerCount &&
               sourceRange.KeySegmentCount == cloneRange.KeySegmentCount &&
               sourceRange.ChildReferenceCount == cloneRange.ChildReferenceCount &&
               model.Layers.Skip(sourceRange.LayerStart).Take(sourceRange.LayerCount)
                   .SequenceEqual(model.Layers.Skip(cloneRange.LayerStart).Take(cloneRange.LayerCount)) &&
               model.KeySegments.Skip(sourceRange.KeySegmentStart).Take(sourceRange.KeySegmentCount)
                   .SequenceEqual(model.KeySegments.Skip(cloneRange.KeySegmentStart).Take(cloneRange.KeySegmentCount)) &&
               model.ChildReferences.Skip(sourceRange.ChildReferenceStart).Take(sourceRange.ChildReferenceCount)
                   .SequenceEqual(model.ChildReferences.Skip(cloneRange.ChildReferenceStart).Take(cloneRange.ChildReferenceCount));
    }

    private static BileClipSemanticFingerprint ComputeNormalizedFingerprint(
        BileDocument document,
        int clipIndex)
    {
        BileClip clip = document.Clips[clipIndex];
        TextureAtlas atlas = BileRecoveredPlayerFingerprintService.CreateSyntheticAtlasForValidation(document);
        using SemanticHashBuilder hash = new();
        hash.Add("BilePrototypeClipSemantic/v1");
        hash.Add(clip.FrameCount);
        hash.AddSingle(document.FramesPerSecond);
        int partCount = 0;
        int drawCount = 0;
        int diagnosticCount = 0;
        AnimationPlayer player = new(document, atlas, clip.Name, AnimationPlaybackMode.Loop);
        for (int frame = 0; frame < clip.FrameCount; frame++)
        {
            player.SeekFrame(frame);
            AnimationSample sample = player.Sample(Affine2D.Identity, PackedColour.White);
            hash.Add(frame);
            hash.Add(sample.State.CurrentFrame);
            hash.Add(sample.State.FrameCount);
            hash.AddSingle(sample.State.FramesPerSecond);
            hash.Add(sample.State.IsActive);
            hash.Add((int)sample.State.Mode);
            hash.AddDouble(sample.State.SubFrameAccumulatorSeconds);
            hash.Add(sample.Parts.Length);
            for (int partPosition = 0; partPosition < sample.Parts.Length; partPosition++)
            {
                AnimationPartState part = sample.Parts[partPosition];
                partCount++;
                hash.Add(partPosition);
                hash.Add(NormalizeRootName(part.ParentClipName, clip.Name));
                hash.Add(part.ParentFrame);
                hash.Add(part.LayerFrame);
                hash.Add(part.FrameMarker);
                hash.Add(part.ElementIndex);
                hash.Add(NormalizeRootName(part.ChildClipName ?? string.Empty, clip.Name));
                hash.AddAffine(part.LocalAffine);
                hash.AddAffine(part.WorldAffine);
                hash.Add(part.LocalColour.Raw);
                hash.Add(part.WorldColour.Raw);
                hash.Add(part.InitialPhase);
                hash.Add(part.PlaybackMode);
                hash.AddNullable(part.ChildFrame);
                hash.AddNullable(part.ChildActive);
            }

            hash.Add(sample.DrawCommands.Length);
            for (int drawPosition = 0; drawPosition < sample.DrawCommands.Length; drawPosition++)
            {
                AnimationDrawCommand draw = sample.DrawCommands[drawPosition];
                drawCount++;
                hash.Add(drawPosition);
                hash.Add(draw.DrawIndex);
                hash.Add(draw.FormationInstanceIndex);
                hash.Add((int)draw.FormationSlotKind);
                hash.Add(draw.FormationSlotIndex);
                hash.Add(draw.TexturePath);
                hash.Add(draw.ClipName);
                hash.Add(draw.ClipIndex);
                hash.Add(draw.RawAtlasImageIndex);
                hash.Add(draw.AtlasFrameIndex);
                hash.Add(draw.AtlasFrame.Index);
                hash.AddSingle(draw.LocalGeometry.BileOffsetX);
                hash.AddSingle(draw.LocalGeometry.BileOffsetY);
                hash.AddSingle(draw.LocalGeometry.SpriteReferenceX);
                hash.AddSingle(draw.LocalGeometry.SpriteReferenceY);
                hash.AddSingle(draw.LocalGeometry.Left);
                hash.AddSingle(draw.LocalGeometry.Top);
                hash.AddSingle(draw.LocalGeometry.Right);
                hash.AddSingle(draw.LocalGeometry.Bottom);
                hash.AddAffine(draw.BileWorldAffine);
                hash.AddAffine(draw.RootAffine);
                hash.AddAffine(draw.WorldAffine);
                hash.Add(draw.Colour.Raw);
                hash.Add(draw.ParentElementIndex);
            }

            hash.Add(sample.Diagnostics.Length);
            foreach (AnimationDiagnostic diagnostic in sample.Diagnostics)
            {
                diagnosticCount++;
                hash.Add((int)diagnostic.Severity);
                hash.Add(diagnostic.Code);
                // Diagnostic prose can contain absolute BXDI/BYAL/BMRF indexes, which
                // legitimately differ for an appended closure. Code, severity, count
                // and normalized clip context remain part of the semantic gate.
                hash.Add(NormalizeRootName(diagnostic.Context ?? string.Empty, clip.Name));
            }
        }

        return new BileClipSemanticFingerprint(
            "RecoveredAnimationPlayer/SyntheticAtlas/NormalizedSingleClipAllFrames/v1",
            hash.GetHash(),
            clip.FrameCount,
            partCount,
            drawCount,
            diagnosticCount);
    }

    private static string NormalizeRootName(string value, string rootName) =>
        value.Replace(rootName, "<root-clip>", StringComparison.Ordinal);

    private static void ValidateClipName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("New clip name must contain a visible character.", nameof(name));
        }

        if (name.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("New clip name cannot contain NUL.", nameof(name));
        }
    }

    private static void EnsureDistinctPaths(string inputPath, string outputPath)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(inputPath, outputPath, comparison))
        {
            throw new IOException("Prototype clone refuses in-place source overwrite.");
        }
    }

    private sealed class SemanticHashBuilder : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private bool _completed;

        public void Add(bool value) => Add(value ? 1 : 0);

        public void Add(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            _hash.AppendData(bytes);
        }

        public void Add(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            _hash.AppendData(bytes);
        }

        public void Add(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            Add(bytes.Length);
            _hash.AppendData(bytes);
        }

        public void AddSingle(float value) =>
            Add(unchecked((uint)BitConverter.SingleToInt32Bits(value)));

        public void AddDouble(double value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
            _hash.AppendData(bytes);
        }

        public void AddAffine(Affine2D affine)
        {
            AddSingle(affine.A);
            AddSingle(affine.B);
            AddSingle(affine.C);
            AddSingle(affine.D);
            AddSingle(affine.TranslateX);
            AddSingle(affine.TranslateY);
        }

        public void AddNullable(int? value)
        {
            Add(value.HasValue);
            if (value.HasValue)
            {
                Add(value.Value);
            }
        }

        public void AddNullable(bool? value)
        {
            Add(value.HasValue);
            if (value.HasValue)
            {
                Add(value.Value);
            }
        }

        public string GetHash()
        {
            if (_completed)
            {
                throw new InvalidOperationException("Semantic hash has already been finalized.");
            }

            _completed = true;
            return Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
        }

        public void Dispose() => _hash.Dispose();
    }
}

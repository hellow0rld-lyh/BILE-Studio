// SPDX-License-Identifier: GPL-3.0-only

using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public sealed record BilePrototypeElementCloneAndRedirectResult(
    string InputPath,
    string OutputPath,
    string InputSha256,
    string OutputSha256,
    long InputSize,
    long OutputSize,
    int SourceClipIndex,
    int CloneClipIndex,
    int TargetCloneChildPosition,
    int PrototypeSourceChildPosition,
    int TargetChildReferenceIndex,
    int PrototypeElementIndex,
    int NewElementIndex,
    int AddedElementCount,
    int NewElementReferenceCount,
    bool OriginalElementPrefixPreserved,
    bool SourceClosurePreserved,
    bool CloneOnlyReferenceChanged,
    bool NewElementIsolated,
    bool PrototypeElementExactClone,
    bool StructuralValidationSucceeded,
    bool RecoveredPlayerSucceeded,
    bool FrameStatePreserved,
    bool SampleCardinalityPreserved,
    bool VisualSemanticsPreservedByExactClone,
    BileRecoveredPlayerFingerprints InputPlayerFingerprints,
    BileRecoveredPlayerFingerprints OutputPlayerFingerprints,
    string OutputValidationState,
    bool RequiresOriginalGameValidation);

/// <summary>
/// Clones one existing BELE record byte-for-byte and redirects exactly one BXDI
/// owned by an already-validated prototype clone. Existing BELE records and the
/// source clip remain unchanged. This service deliberately performs no visual
/// property edit; isolated affine/colour edits are a later validation gate.
/// </summary>
public sealed class BilePrototypeElementCloneAndRedirectService
{
    private readonly BileRawImageReader _reader;
    private readonly BileStructuredRebuilder _rebuilder;
    private readonly BileParser _parser;
    private readonly BileRecoveredPlayerFingerprintService _fingerprintService;

    public BilePrototypeElementCloneAndRedirectService()
        : this(
            new BileRawImageReader(),
            new BileStructuredRebuilder(),
            new BileParser(),
            new BileRecoveredPlayerFingerprintService())
    {
    }

    public BilePrototypeElementCloneAndRedirectService(
        BileRawImageReader reader,
        BileStructuredRebuilder rebuilder,
        BileParser parser,
        BileRecoveredPlayerFingerprintService fingerprintService)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _rebuilder = rebuilder ?? throw new ArgumentNullException(nameof(rebuilder));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _fingerprintService = fingerprintService ?? throw new ArgumentNullException(nameof(fingerprintService));
    }

    public BilePrototypeElementCloneAndRedirectResult CloneAndRedirect(
        string inputPath,
        string outputPath,
        int sourceClipIndex,
        int cloneClipIndex,
        int targetCloneChildPosition,
        int prototypeSourceChildPosition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        string input = Path.GetFullPath(inputPath);
        string output = Path.GetFullPath(outputPath);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(input, output, pathComparison))
        {
            throw new IOException("Prototype element clone refuses to overwrite the input BILE in place.");
        }

        if (File.Exists(output))
        {
            throw new IOException($"Prototype element clone refuses to overwrite existing output: {output}");
        }

        BileRawImage inputImage = _reader.ReadFile(input);
        BileStructuralModel model = BileStructuralModel.Import(inputImage);
        ValidateClipIndex(model, sourceClipIndex, nameof(sourceClipIndex));
        ValidateClipIndex(model, cloneClipIndex, nameof(cloneClipIndex));
        if (sourceClipIndex == cloneClipIndex)
        {
            throw new ArgumentException("Source and clone clip indexes must be different.");
        }

        BileStructuralClipRange sourceRange = model.GetClipRange(sourceClipIndex);
        BileStructuralClipRange cloneRange = model.GetClipRange(cloneClipIndex);
        ValidateChildPosition(targetCloneChildPosition, cloneRange.ChildReferenceCount, nameof(targetCloneChildPosition));
        ValidateChildPosition(
            prototypeSourceChildPosition,
            sourceRange.ChildReferenceCount,
            nameof(prototypeSourceChildPosition));
        ValidateExpectedRedirectedClone(
            model,
            sourceClipIndex,
            cloneClipIndex,
            sourceRange,
            cloneRange,
            targetCloneChildPosition,
            prototypeSourceChildPosition);

        BileStructuralElement[] originalElements = model.Elements.ToArray();
        BileStructuralChildReference[] originalChildren = model.ChildReferences.ToArray();
        BileStructuralKeySegment[] originalSegments = model.KeySegments.ToArray();
        BileStructuralLayer[] originalLayers = model.Layers.ToArray();
        BileStructuralClip[] originalClips = model.Clips.ToArray();
        byte[] originalStringPool = model.StringPool.ToArray();

        int targetChildReferenceIndex = checked(cloneRange.ChildReferenceStart + targetCloneChildPosition);
        int prototypeChildReferenceIndex = checked(sourceRange.ChildReferenceStart + prototypeSourceChildPosition);
        BileStructuralChildReference targetChild = model.ChildReferences[targetChildReferenceIndex];
        BileStructuralChildReference prototypeChild = model.ChildReferences[prototypeChildReferenceIndex];
        int prototypeElementIndex = prototypeChild.ElementIndex;
        BileStructuralElement prototypeElement = model.Elements[prototypeElementIndex];
        BileStructuralElement newElement = prototypeElement;
        int newElementIndex = model.Elements.Count;
        model.Elements.Add(newElement);
        model.ChildReferences[targetChildReferenceIndex] = targetChild with
        {
            ElementIndex = newElementIndex,
        };
        model.Validate();

        byte[] outputBytes = _rebuilder.Rebuild(model, output + "#prototype-element-clone");
        BileRawImage outputImage = _reader.Read(outputBytes, output + "#prototype-element-clone");
        BileStructuralModel outputModel = BileStructuralModel.Import(outputImage);
        bool originalElementPrefixPreserved =
            outputModel.Elements.Count == originalElements.Length + 1 &&
            outputModel.Elements.Take(originalElements.Length).SequenceEqual(originalElements) &&
            outputModel.Elements[newElementIndex] == newElement;
        bool sourceClosurePreserved = SourceClosurePreserved(
            outputModel,
            originalChildren,
            originalSegments,
            originalLayers,
            originalClips,
            originalStringPool,
            sourceRange);
        bool cloneOnlyReferenceChanged = CloneOnlyReferenceChanged(
            outputModel,
            originalChildren,
            targetChildReferenceIndex,
            newElementIndex);
        int newElementReferenceCount = outputModel.ChildReferences.Count(child => child.ElementIndex == newElementIndex);
        bool prototypeElementExactClone = outputModel.Elements[newElementIndex] == prototypeElement;
        bool newElementIsolated = newElementReferenceCount == 1 &&
                                  outputModel.ChildReferences[targetChildReferenceIndex].ElementIndex == newElementIndex &&
                                  outputModel.Elements[prototypeElementIndex] == prototypeElement &&
                                  prototypeElementExactClone;
        if (!originalElementPrefixPreserved ||
            !sourceClosurePreserved ||
            !cloneOnlyReferenceChanged ||
            !newElementIsolated)
        {
            throw new InvalidDataException(
                "Prototype element clone preservation gates failed: " +
                $"elementPrefix={originalElementPrefixPreserved}, " +
                $"source={sourceClosurePreserved}, " +
                $"cloneOnly={cloneOnlyReferenceChanged}, " +
                $"isolated={newElementIsolated}.");
        }

        BileRecoveredPlayerFingerprints inputFingerprints =
            _fingerprintService.Compute(inputImage.SemanticDocument);
        BileRecoveredPlayerFingerprints outputFingerprints =
            _fingerprintService.Compute(outputImage.SemanticDocument);
        bool recoveredPlayerSucceeded = inputFingerprints.Succeeded && outputFingerprints.Succeeded;
        bool frameStatePreserved = recoveredPlayerSucceeded && string.Equals(
            inputFingerprints.FrameStateHash,
            outputFingerprints.FrameStateHash,
            StringComparison.Ordinal);
        bool sampleCardinalityPreserved = recoveredPlayerSucceeded &&
                                          inputFingerprints.SampledFrameCount == outputFingerprints.SampledFrameCount &&
                                          inputFingerprints.PartStateCount == outputFingerprints.PartStateCount &&
                                          inputFingerprints.DrawCommandCount == outputFingerprints.DrawCommandCount &&
                                          inputFingerprints.DiagnosticCount == outputFingerprints.DiagnosticCount;
        bool visualSemanticsPreservedByExactClone =
            prototypeElementExactClone &&
            targetChild.ChildClipIndex == outputModel.ChildReferences[targetChildReferenceIndex].ChildClipIndex &&
            frameStatePreserved &&
            sampleCardinalityPreserved;
        if (!recoveredPlayerSucceeded ||
            !frameStatePreserved ||
            !sampleCardinalityPreserved ||
            !visualSemanticsPreservedByExactClone)
        {
            throw new InvalidDataException(
                "Prototype element clone recovered-player gates failed: " +
                $"succeeded={recoveredPlayerSucceeded}, frame={frameStatePreserved}, " +
                $"cardinality={sampleCardinalityPreserved}, visual={visualSemanticsPreservedByExactClone}.");
        }

        PublishValidated(output, outputBytes, outputImage.Sha256);
        return new BilePrototypeElementCloneAndRedirectResult(
            input,
            output,
            inputImage.Sha256,
            outputImage.Sha256,
            inputImage.Size,
            outputImage.Size,
            sourceClipIndex,
            cloneClipIndex,
            targetCloneChildPosition,
            prototypeSourceChildPosition,
            targetChildReferenceIndex,
            prototypeElementIndex,
            newElementIndex,
            AddedElementCount: 1,
            newElementReferenceCount,
            originalElementPrefixPreserved,
            sourceClosurePreserved,
            cloneOnlyReferenceChanged,
            newElementIsolated,
            prototypeElementExactClone,
            StructuralValidationSucceeded: true,
            recoveredPlayerSucceeded,
            frameStatePreserved,
            sampleCardinalityPreserved,
            visualSemanticsPreservedByExactClone,
            inputFingerprints,
            outputFingerprints,
            OutputValidationState: "RepositoryValidated",
            RequiresOriginalGameValidation: true);
    }

    private static void ValidateExpectedRedirectedClone(
        BileStructuralModel model,
        int sourceClipIndex,
        int cloneClipIndex,
        BileStructuralClipRange sourceRange,
        BileStructuralClipRange cloneRange,
        int targetCloneChildPosition,
        int prototypeSourceChildPosition)
    {
        BileStructuralClip source = model.Clips[sourceClipIndex];
        BileStructuralClip clone = model.Clips[cloneClipIndex];
        if (clone with
            {
                AtlasImageIndex = source.AtlasImageIndex,
                StringOffset = source.StringOffset,
                Name = source.Name,
            } != source)
        {
            throw new InvalidDataException("Selected clone BMTI metadata does not match the source prototype.");
        }

        if (sourceRange.LayerCount != cloneRange.LayerCount ||
            sourceRange.KeySegmentCount != cloneRange.KeySegmentCount ||
            sourceRange.ChildReferenceCount != cloneRange.ChildReferenceCount ||
            !model.Layers.Skip(sourceRange.LayerStart).Take(sourceRange.LayerCount)
                .SequenceEqual(model.Layers.Skip(cloneRange.LayerStart).Take(cloneRange.LayerCount)) ||
            !model.KeySegments.Skip(sourceRange.KeySegmentStart).Take(sourceRange.KeySegmentCount)
                .SequenceEqual(model.KeySegments.Skip(cloneRange.KeySegmentStart).Take(cloneRange.KeySegmentCount)))
        {
            throw new InvalidDataException("Selected clone layer/segment closure does not match the source prototype.");
        }

        BileStructuralChildReference prototypeReplacement =
            model.ChildReferences[sourceRange.ChildReferenceStart + prototypeSourceChildPosition];
        for (int position = 0; position < sourceRange.ChildReferenceCount; position++)
        {
            BileStructuralChildReference sourceChild =
                model.ChildReferences[sourceRange.ChildReferenceStart + position];
            BileStructuralChildReference cloneChild =
                model.ChildReferences[cloneRange.ChildReferenceStart + position];
            if (position == targetCloneChildPosition)
            {
                if (cloneChild.ElementIndex != prototypeReplacement.ElementIndex ||
                    cloneChild.ChildClipIndex != sourceChild.ChildClipIndex ||
                    prototypeReplacement.ChildClipIndex != sourceChild.ChildClipIndex)
                {
                    throw new InvalidDataException(
                        "Selected clone target is not the expected prior clone-only BXDI redirect.");
                }
            }
            else if (cloneChild != sourceChild)
            {
                throw new InvalidDataException(
                    $"Selected clone child {position} differs from the source outside the permitted target.");
            }
        }
    }

    private static bool SourceClosurePreserved(
        BileStructuralModel output,
        IReadOnlyList<BileStructuralChildReference> originalChildren,
        IReadOnlyList<BileStructuralKeySegment> originalSegments,
        IReadOnlyList<BileStructuralLayer> originalLayers,
        IReadOnlyList<BileStructuralClip> originalClips,
        byte[] originalStringPool,
        BileStructuralClipRange sourceRange) =>
        output.Clips.SequenceEqual(originalClips) &&
        output.Layers.SequenceEqual(originalLayers) &&
        output.KeySegments.SequenceEqual(originalSegments) &&
        output.StringPool.AsSpan().SequenceEqual(originalStringPool) &&
        output.ChildReferences
            .Skip(sourceRange.ChildReferenceStart)
            .Take(sourceRange.ChildReferenceCount)
            .SequenceEqual(originalChildren
                .Skip(sourceRange.ChildReferenceStart)
                .Take(sourceRange.ChildReferenceCount));

    private static bool CloneOnlyReferenceChanged(
        BileStructuralModel output,
        IReadOnlyList<BileStructuralChildReference> originalChildren,
        int targetChildReferenceIndex,
        int newElementIndex)
    {
        if (output.ChildReferences.Count != originalChildren.Count)
        {
            return false;
        }

        for (int index = 0; index < originalChildren.Count; index++)
        {
            if (index == targetChildReferenceIndex)
            {
                if (output.ChildReferences[index] != originalChildren[index] with { ElementIndex = newElementIndex })
                {
                    return false;
                }
            }
            else if (output.ChildReferences[index] != originalChildren[index])
            {
                return false;
            }
        }

        return true;
    }

    private static void PublishValidated(string outputPath, byte[] outputBytes, string expectedSha256)
    {
        string outputDirectory = Path.GetDirectoryName(outputPath)
                                 ?? throw new InvalidDataException("Output path has no parent directory.");
        Directory.CreateDirectory(outputDirectory);
        string temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, outputBytes);
            BileRawImage published = new BileRawImageReader().ReadFile(temporaryPath);
            if (!string.Equals(published.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase) ||
                !published.Bytes.AsSpan().SequenceEqual(outputBytes))
            {
                throw new IOException("Temporary prototype element clone publication bytes do not match validated output.");
            }

            if (File.Exists(outputPath))
            {
                throw new IOException($"Prototype element clone output appeared before publication: {outputPath}");
            }

            File.Move(temporaryPath, outputPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void ValidateClipIndex(BileStructuralModel model, int clipIndex, string parameterName)
    {
        if ((uint)clipIndex >= (uint)model.Clips.Count)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                clipIndex,
                $"Clip index must be in [0,{model.Clips.Count - 1}].");
        }
    }

    private static void ValidateChildPosition(int position, int count, string parameterName)
    {
        if ((uint)position >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                position,
                $"Child position must be in [0,{count - 1}].");
        }
    }
}

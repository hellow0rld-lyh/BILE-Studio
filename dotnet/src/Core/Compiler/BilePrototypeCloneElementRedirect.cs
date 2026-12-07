// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;

namespace WC4.AnimationStudio.Compiler;

public sealed record BilePrototypeCloneElementRedirectResult(
    string InputPath,
    string OutputPath,
    string InputSha256,
    string OutputSha256,
    int SourceClipIndex,
    int CloneClipIndex,
    int TargetCloneChildPosition,
    int ReplacementSourceChildPosition,
    int TargetChildReferenceIndex,
    int OriginalElementIndex,
    int ReplacementElementIndex,
    int FieldFileOffset,
    ImmutableArray<int> ActualChangedOffsets,
    bool SourceClosurePreserved,
    bool CloneOnlyReferenceChanged,
    bool StructuralValidationSucceeded,
    string RecoveredPlayerEffect,
    string OutputValidationState,
    bool RequiresOriginalGameValidation);

/// <summary>
/// Redirects one BXDI record owned exclusively by an already-appended prototype
/// clone to an element record already used by the source prototype closure.
/// No BELE record is added or modified.
/// </summary>
public sealed class BilePrototypeCloneElementRedirectService
{
    private readonly BileRawImageReader _reader;
    private readonly ExistingBileSafeEditPlanner _planner;
    private readonly BileFieldMutationService _mutationService;

    public BilePrototypeCloneElementRedirectService()
        : this(
            new BileRawImageReader(),
            new ExistingBileSafeEditPlanner(),
            new BileFieldMutationService())
    {
    }

    public BilePrototypeCloneElementRedirectService(
        BileRawImageReader reader,
        ExistingBileSafeEditPlanner planner,
        BileFieldMutationService mutationService)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _mutationService = mutationService ?? throw new ArgumentNullException(nameof(mutationService));
    }

    public BilePrototypeCloneElementRedirectResult Redirect(
        string inputPath,
        string outputPath,
        int sourceClipIndex,
        int cloneClipIndex,
        int targetCloneChildPosition,
        int replacementSourceChildPosition)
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
            throw new IOException("Prototype clone element redirect refuses to overwrite the input BILE in place.");
        }

        if (File.Exists(output))
        {
            throw new IOException($"Prototype clone element redirect refuses to overwrite existing output: {output}");
        }

        BileRawImage inputImage = _reader.ReadFile(input);
        BileStructuralModel inputModel = BileStructuralModel.Import(inputImage);
        ValidateClipIndex(inputModel, sourceClipIndex, nameof(sourceClipIndex));
        ValidateClipIndex(inputModel, cloneClipIndex, nameof(cloneClipIndex));
        if (sourceClipIndex == cloneClipIndex)
        {
            throw new ArgumentException("Source and clone clip indexes must be different.");
        }

        BileStructuralClipRange sourceRange = inputModel.GetClipRange(sourceClipIndex);
        BileStructuralClipRange cloneRange = inputModel.GetClipRange(cloneClipIndex);
        ValidateIdentityClone(inputModel, sourceClipIndex, cloneClipIndex, sourceRange, cloneRange);
        ValidateChildPosition(targetCloneChildPosition, cloneRange.ChildReferenceCount, nameof(targetCloneChildPosition));
        ValidateChildPosition(
            replacementSourceChildPosition,
            sourceRange.ChildReferenceCount,
            nameof(replacementSourceChildPosition));

        int targetChildReferenceIndex = checked(cloneRange.ChildReferenceStart + targetCloneChildPosition);
        int replacementChildReferenceIndex = checked(sourceRange.ChildReferenceStart + replacementSourceChildPosition);
        BileStructuralChildReference target = inputModel.ChildReferences[targetChildReferenceIndex];
        BileStructuralChildReference replacement = inputModel.ChildReferences[replacementChildReferenceIndex];
        if (target.ElementIndex == replacement.ElementIndex)
        {
            throw new ArgumentException(
                $"Target clone child {targetCloneChildPosition} already uses BELE {target.ElementIndex}; " +
                "select a source child with a different element.");
        }

        ExistingBileEditPlan plan = _planner.ValidateAndPlan(
            input,
            ExistingBileEditKind.BxdiElementReference,
            targetChildReferenceIndex,
            checked((uint)replacement.ElementIndex));
        BileFieldMutationRequest request = plan.MutationRequest
            ?? throw new InvalidOperationException("Conditional BXDI element redirect did not produce a mutation request.");
        if (!plan.RepositoryValidationPassed ||
            !string.Equals(plan.Status, "Conditional", StringComparison.Ordinal) ||
            !string.Equals(request.SectionName, "BXDI", StringComparison.Ordinal) ||
            request.RecordIndex != targetChildReferenceIndex ||
            request.FieldOffset != 0 ||
            request.Width != 4 ||
            request.ExpectedOldValue != checked((uint)target.ElementIndex) ||
            request.NewValue != checked((uint)replacement.ElementIndex))
        {
            throw new InvalidOperationException("Safe-edit planner returned an unexpected BXDI redirect plan.");
        }

        BileFieldMutationResult mutation = _mutationService.PatchField(input, output, request);
        BileStructuralModel outputModel = BileStructuralModel.Import(_reader.ReadFile(output));
        bool sourcePreserved = SourceClosurePreserved(inputModel, outputModel, sourceRange);
        bool cloneOnlyChanged = CloneOnlyReferenceChanged(
            inputModel,
            outputModel,
            targetChildReferenceIndex,
            replacement.ElementIndex);
        if (!sourcePreserved || !cloneOnlyChanged)
        {
            File.Delete(output);
            throw new InvalidDataException(
                $"Prototype clone redirect preservation gates failed: source={sourcePreserved}, cloneOnly={cloneOnlyChanged}.");
        }

        return new BilePrototypeCloneElementRedirectResult(
            input,
            output,
            mutation.InputSha256,
            mutation.OutputSha256,
            sourceClipIndex,
            cloneClipIndex,
            targetCloneChildPosition,
            replacementSourceChildPosition,
            targetChildReferenceIndex,
            target.ElementIndex,
            replacement.ElementIndex,
            mutation.FieldFileOffset,
            mutation.ActualChangedOffsets,
            sourcePreserved,
            cloneOnlyChanged,
            mutation.StructuralValidationSucceeded,
            mutation.RecoveredPlayerEffect,
            OutputValidationState: "RepositoryValidated",
            RequiresOriginalGameValidation: true);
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

    private static void ValidateIdentityClone(
        BileStructuralModel model,
        int sourceClipIndex,
        int cloneClipIndex,
        BileStructuralClipRange sourceRange,
        BileStructuralClipRange cloneRange)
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

        bool equivalent =
            sourceRange.LayerCount == cloneRange.LayerCount &&
            sourceRange.KeySegmentCount == cloneRange.KeySegmentCount &&
            sourceRange.ChildReferenceCount == cloneRange.ChildReferenceCount &&
            model.Layers.Skip(sourceRange.LayerStart).Take(sourceRange.LayerCount)
                .SequenceEqual(model.Layers.Skip(cloneRange.LayerStart).Take(cloneRange.LayerCount)) &&
            model.KeySegments.Skip(sourceRange.KeySegmentStart).Take(sourceRange.KeySegmentCount)
                .SequenceEqual(model.KeySegments.Skip(cloneRange.KeySegmentStart).Take(cloneRange.KeySegmentCount)) &&
            model.ChildReferences.Skip(sourceRange.ChildReferenceStart).Take(sourceRange.ChildReferenceCount)
                .SequenceEqual(model.ChildReferences.Skip(cloneRange.ChildReferenceStart).Take(cloneRange.ChildReferenceCount));
        if (!equivalent)
        {
            throw new InvalidDataException("Selected clone closure is not identity-equivalent to the source prototype.");
        }
    }

    private static bool SourceClosurePreserved(
        BileStructuralModel input,
        BileStructuralModel output,
        BileStructuralClipRange sourceRange) =>
        input.Clips.SequenceEqual(output.Clips) &&
        input.Layers.SequenceEqual(output.Layers) &&
        input.KeySegments.SequenceEqual(output.KeySegments) &&
        input.Elements.SequenceEqual(output.Elements) &&
        input.StringPool.AsSpan().SequenceEqual(output.StringPool) &&
        input.ChildReferences
            .Skip(sourceRange.ChildReferenceStart)
            .Take(sourceRange.ChildReferenceCount)
            .SequenceEqual(output.ChildReferences
                .Skip(sourceRange.ChildReferenceStart)
                .Take(sourceRange.ChildReferenceCount));

    private static bool CloneOnlyReferenceChanged(
        BileStructuralModel input,
        BileStructuralModel output,
        int targetChildReferenceIndex,
        int replacementElementIndex)
    {
        if (input.ChildReferences.Count != output.ChildReferences.Count)
        {
            return false;
        }

        for (int index = 0; index < input.ChildReferences.Count; index++)
        {
            if (index == targetChildReferenceIndex)
            {
                BileStructuralChildReference expected = input.ChildReferences[index] with
                {
                    ElementIndex = replacementElementIndex,
                };
                if (output.ChildReferences[index] != expected)
                {
                    return false;
                }
            }
            else if (output.ChildReferences[index] != input.ChildReferences[index])
            {
                return false;
            }
        }

        return true;
    }
}

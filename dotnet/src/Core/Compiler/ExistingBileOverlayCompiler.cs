// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Security.Cryptography;
using WC4.AnimationStudio.ProjectModel;

namespace WC4.AnimationStudio.Compiler;

public sealed record ExistingBileOverlayOperationResult(
    string OperationId,
    AnimationStudioProjectEditKind Kind,
    string SectionName,
    int RecordIndex,
    int FieldOffset,
    int Width,
    uint OldValue,
    uint NewValue,
    ImmutableArray<int> ChangedOffsets,
    string RecoveredPlayerEffect);

public sealed record ExistingBileOverlayBuildResult(
    string ProjectDirectory,
    string SourcePath,
    string OutputPath,
    string InputSha256,
    string OutputSha256,
    int OperationCount,
    ImmutableArray<int> ExpectedChangedOffsets,
    ImmutableArray<int> ActualChangedOffsets,
    bool ChangedByteUnionMatches,
    bool StructuralValidationSucceeded,
    string RecoveredPlayerEffect,
    BileRecoveredPlayerFingerprints OriginalPlayerFingerprints,
    BileRecoveredPlayerFingerprints OutputPlayerFingerprints,
    ImmutableArray<ExistingBileOverlayOperationResult> Operations,
    AnimationStudioProjectValidationState OutputValidationState,
    bool RequiresOriginalGameValidation);

public sealed class ExistingBileOverlayCompiler
{
    private readonly AnimationStudioProjectManifestStore _manifestStore = new();
    private readonly AnimationStudioRecordIdentityIndexStore _identityStore = new();
    private readonly AnimationStudioProjectEditSetStore _editSetStore = new();
    private readonly ExistingBileSafeEditPlanner _planner = new();
    private readonly BileFieldMutationService _mutationService = new();
    private readonly BileRawImageReader _reader = new();
    private readonly BileRecoveredPlayerFingerprintService _fingerprintService = new();

    public ExistingBileOverlayBuildResult Build(
        string projectDirectory,
        string externalSourcePath,
        string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalSourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        string projectRoot = Path.GetFullPath(projectDirectory);
        string sourcePath = Path.GetFullPath(externalSourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(sourcePath, outputFullPath, pathComparison))
        {
            throw new IOException("Existing-BILE overlay compiler refuses in-place source overwrite.");
        }

        if (!Directory.Exists(projectRoot))
        {
            throw new DirectoryNotFoundException($"Project directory does not exist: {projectRoot}");
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("External source BILE does not exist.", sourcePath);
        }

        if (File.Exists(outputFullPath) || Directory.Exists(outputFullPath))
        {
            throw new IOException($"Overlay compiler refuses to overwrite an existing output: {outputFullPath}");
        }

        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
        {
            throw new DirectoryNotFoundException($"Output directory does not exist: {outputDirectory}");
        }

        string manifestPath = Path.Combine(projectRoot, AnimationStudioProjectLayout.ManifestFileName);
        AnimationStudioProjectManifest manifest = _manifestStore.Load(manifestPath);
        if (manifest.Origin != AnimationStudioProjectOrigin.ImportedModified ||
            manifest.CompileStrategy != AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit ||
            manifest.ValidationState is not (
                AnimationStudioProjectValidationState.RepositoryValidated or
                AnimationStudioProjectValidationState.OriginalValidated))
        {
            throw new InvalidDataException(
                "Existing-BILE overlay compile requires an ImportedModified project with a validated known-field edit strategy.");
        }

        BileBuildEligibility eligibility = new BileCompilationGate().Evaluate(
            new BileBuildRequest(manifest, projectRoot, outputFullPath));
        if (!eligibility.RecordIdentityIndexValidated || !eligibility.ProjectEditSetValidated)
        {
            throw new InvalidDataException("Project identity and edit-set gates did not validate.");
        }

        string identityPath = ResolveProjectPath(
            projectRoot,
            manifest.RecordIdentityIndexPath!,
            "Record identity index");
        AnimationStudioRecordIdentityIndex identityIndex = _identityStore.Load(identityPath);
        string sourceSha256 = HashFile(sourcePath);
        if (!string.Equals(sourceSha256, manifest.Source?.BileSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("External source SHA-256 does not match the project manifest.");
        }

        ProjectEditSetService.ValidateSourceAgainstIdentityIndex(
            sourcePath,
            sourceSha256,
            identityIndex);
        string editSetPath = ResolveProjectPath(projectRoot, manifest.EditSetPath!, "Project edit set");
        AnimationStudioProjectEditSet editSet = _editSetStore.Load(editSetPath);

        BileRawImage originalImage = _reader.ReadFile(sourcePath);
        BileRecoveredPlayerFingerprints originalFingerprints =
            _fingerprintService.Compute(originalImage.SemanticDocument);
        List<string> temporaryOutputs = [];
        ImmutableArray<ExistingBileOverlayOperationResult>.Builder operationResults =
            ImmutableArray.CreateBuilder<ExistingBileOverlayOperationResult>(editSet.Operations.Count);
        SortedSet<int> expectedChangedOffsets = [];
        string currentInput = sourcePath;
        try
        {
            for (int index = 0; index < editSet.Operations.Count; index++)
            {
                AnimationStudioProjectEditOperation operation = editSet.Operations[index];
                ValidateBaseRecordIdentity(operation, identityIndex);
                ExistingBileEditKind compilerKind = MapKind(operation.Kind);
                ExistingBileEditPlan plan = _planner.ValidateAndPlan(
                    currentInput,
                    compilerKind,
                    operation.RecordIndex,
                    operation.NewValue,
                    compilerKind == ExistingBileEditKind.BeleAffineComponent
                        ? operation.FieldOffset
                        : null);
                ValidateStoredOperation(operation, plan);

                string temporaryOutput = Path.Combine(
                    outputDirectory,
                    $".{Path.GetFileName(outputFullPath)}.{index:D4}.{Guid.NewGuid():N}.tmp");
                BileFieldMutationResult mutation = _mutationService.PatchField(
                    currentInput,
                    temporaryOutput,
                    plan.MutationRequest!);
                temporaryOutputs.Add(temporaryOutput);
                if (!mutation.ChangedByteSetMatches || !mutation.StructuralValidationSucceeded ||
                    !mutation.MutatedPlayerFingerprints.Succeeded)
                {
                    throw new InvalidDataException(
                        $"Operation {operation.OperationId} failed repository validation.");
                }

                foreach (int changedOffset in mutation.ExpectedChangedOffsets)
                {
                    expectedChangedOffsets.Add(changedOffset);
                }

                operationResults.Add(new ExistingBileOverlayOperationResult(
                    operation.OperationId,
                    operation.Kind,
                    operation.SectionName,
                    operation.RecordIndex,
                    operation.FieldOffset,
                    operation.Width,
                    mutation.OldValue,
                    mutation.NewValue,
                    mutation.ActualChangedOffsets,
                    mutation.RecoveredPlayerEffect));
                currentInput = temporaryOutput;
            }

            byte[] outputBytes = File.ReadAllBytes(currentInput);
            ImmutableArray<int> actualChangedOffsets = FindChangedOffsets(originalImage.Bytes.AsSpan(), outputBytes);
            ImmutableArray<int> expected = expectedChangedOffsets.ToImmutableArray();
            if (!expected.SequenceEqual(actualChangedOffsets))
            {
                throw new InvalidDataException(
                    $"Final overlay changed-byte union mismatch. Expected [{string.Join(',', expected)}], actual [{string.Join(',', actualChangedOffsets)}].");
            }

            BileRawImage outputImage = _reader.Read(outputBytes, outputFullPath);
            BileRecoveredPlayerFingerprints outputFingerprints =
                _fingerprintService.Compute(outputImage.SemanticDocument);
            if (!originalFingerprints.Succeeded || !outputFingerprints.Succeeded)
            {
                throw new InvalidDataException("Recovered-player canonical validation failed.");
            }

            string playerEffect = ClassifyPlayerEffect(originalFingerprints, outputFingerprints);
            string outputSha256 = Convert.ToHexString(SHA256.HashData(outputBytes)).ToLowerInvariant();
            string finalTemporaryPath = currentInput;
            File.Move(finalTemporaryPath, outputFullPath, overwrite: false);
            temporaryOutputs.Remove(finalTemporaryPath);
            byte[] published = File.ReadAllBytes(outputFullPath);
            if (!published.AsSpan().SequenceEqual(outputBytes) ||
                !string.Equals(HashBytes(published), outputSha256, StringComparison.Ordinal))
            {
                File.Delete(outputFullPath);
                throw new IOException("Published overlay output failed byte or SHA-256 verification.");
            }

            _ = _reader.Read(published, outputFullPath);
            return new ExistingBileOverlayBuildResult(
                projectRoot,
                sourcePath,
                outputFullPath,
                sourceSha256,
                outputSha256,
                editSet.Operations.Count,
                expected,
                actualChangedOffsets,
                ChangedByteUnionMatches: true,
                StructuralValidationSucceeded: true,
                playerEffect,
                originalFingerprints,
                outputFingerprints,
                operationResults.MoveToImmutable(),
                AnimationStudioProjectValidationState.RepositoryValidated,
                RequiresOriginalGameValidation: true);
        }
        catch
        {
            if (File.Exists(outputFullPath))
            {
                File.Delete(outputFullPath);
            }

            throw;
        }
        finally
        {
            foreach (string temporaryOutput in temporaryOutputs)
            {
                if (File.Exists(temporaryOutput))
                {
                    File.Delete(temporaryOutput);
                }
            }
        }
    }

    private static void ValidateBaseRecordIdentity(
        AnimationStudioProjectEditOperation operation,
        AnimationStudioRecordIdentityIndex identityIndex)
    {
        AnimationStudioRecordIdentity identity = identityIndex.Entries.SingleOrDefault(entry =>
            entry.Kind == AnimationStudioRecordIdentityKind.Record &&
            entry.SectionName == operation.SectionName &&
            entry.RecordIndex == operation.RecordIndex)
            ?? throw new InvalidDataException(
                $"Record identity is missing for operation {operation.OperationId}.");
        if (!string.Equals(
                identity.RawSha256,
                operation.BaseRecordRawSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Operation {operation.OperationId} is not bound to the imported record identity.");
        }
    }

    private static void ValidateStoredOperation(
        AnimationStudioProjectEditOperation operation,
        ExistingBileEditPlan plan)
    {
        if (!plan.RepositoryValidationPassed || plan.MutationRequest is null || plan.Status != "Conditional")
        {
            throw new InvalidDataException(
                $"Operation {operation.OperationId} did not pass its safe-edit planner.");
        }

        BileFieldMutationRequest mutation = plan.MutationRequest;
        if (mutation.SectionName != operation.SectionName ||
            mutation.RecordIndex != operation.RecordIndex ||
            mutation.FieldOffset != operation.FieldOffset ||
            mutation.Width != operation.Width ||
            mutation.ExpectedOldValue != operation.ExpectedOldValue ||
            mutation.NewValue != operation.NewValue)
        {
            throw new InvalidDataException(
                $"Operation {operation.OperationId} disagrees with the current safe-edit plan.");
        }
    }

    private static ExistingBileEditKind MapKind(AnimationStudioProjectEditKind kind) => kind switch
    {
        AnimationStudioProjectEditKind.BeleAffineComponent => ExistingBileEditKind.BeleAffineComponent,
        AnimationStudioProjectEditKind.BeleColour => ExistingBileEditKind.BeleColour,
        AnimationStudioProjectEditKind.BeleInitialPhase => ExistingBileEditKind.BeleInitialPhase,
        AnimationStudioProjectEditKind.BelePlaybackMode => ExistingBileEditKind.BelePlaybackMode,
        AnimationStudioProjectEditKind.BmrfFrameMarker => ExistingBileEditKind.BmrfFrameMarker,
        AnimationStudioProjectEditKind.BxdiElementReference => ExistingBileEditKind.BxdiElementReference,
        AnimationStudioProjectEditKind.BxdiChildClipReference => ExistingBileEditKind.BxdiChildClipReference,
        _ => throw new InvalidDataException($"Unsupported project edit kind {kind}."),
    };

    private static ImmutableArray<int> FindChangedOffsets(
        ReadOnlySpan<byte> original,
        ReadOnlySpan<byte> output)
    {
        if (original.Length != output.Length)
        {
            throw new InvalidDataException("Existing-BILE overlay compile must not change file size.");
        }

        ImmutableArray<int>.Builder changed = ImmutableArray.CreateBuilder<int>();
        for (int index = 0; index < original.Length; index++)
        {
            if (original[index] != output[index])
            {
                changed.Add(index);
            }
        }

        return changed.ToImmutable();
    }

    private static string ClassifyPlayerEffect(
        BileRecoveredPlayerFingerprints original,
        BileRecoveredPlayerFingerprints output)
    {
        bool equal =
            original.ClipGraphHash == output.ClipGraphHash &&
            original.FrameStateHash == output.FrameStateHash &&
            original.PartStateHash == output.PartStateHash &&
            original.DrawCommandHash == output.DrawCommandHash &&
            original.DiagnosticHash == output.DiagnosticHash;
        return equal
            ? "NoObservedEffectInRecoveredPlayer"
            : "ObservedEffectInRecoveredPlayer";
    }

    private static string ResolveProjectPath(string projectRoot, string relativePath, string description)
    {
        string candidate = Path.GetFullPath(Path.Combine(projectRoot, relativePath));
        string root = Path.TrimEndingDirectorySeparator(projectRoot) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(root, comparison))
        {
            throw new InvalidDataException($"{description} escapes the project directory.");
        }

        return candidate;
    }

    private static string HashFile(string path) => HashBytes(File.ReadAllBytes(path));

    private static string HashBytes(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Security.Cryptography;
using WC4.AnimationStudio.ProjectModel;

namespace WC4.AnimationStudio.Compiler;

public sealed record ProjectEditSetAppendResult(
    string ProjectDirectory,
    string EditSetPath,
    string EditSetSha256,
    int EditOperationCount,
    AnimationStudioProjectEditOperation Operation,
    AnimationStudioProjectOrigin Origin,
    AnimationStudioCompileStrategy CompileStrategy,
    AnimationStudioProjectValidationState ValidationState);

public sealed class ProjectEditSetService
{
    private readonly AnimationStudioProjectManifestStore _manifestStore = new();
    private readonly AnimationStudioRecordIdentityIndexStore _identityStore = new();
    private readonly AnimationStudioProjectEditSetStore _editSetStore = new();
    private readonly ExistingBileSafeEditPlanner _planner = new();

    public ProjectEditSetAppendResult Append(
        string projectDirectory,
        string externalSourcePath,
        ExistingBileEditKind kind,
        int recordIndex,
        uint newRawValue,
        int? affineComponentOffset = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalSourcePath);
        string projectRoot = Path.GetFullPath(projectDirectory);
        string sourcePath = Path.GetFullPath(externalSourcePath);
        if (!Directory.Exists(projectRoot))
        {
            throw new DirectoryNotFoundException($"Project directory does not exist: {projectRoot}");
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("External source BILE does not exist.", sourcePath);
        }

        string manifestPath = Path.Combine(projectRoot, AnimationStudioProjectLayout.ManifestFileName);
        AnimationStudioProjectManifest manifest = _manifestStore.Load(manifestPath);
        if (manifest.Origin is not (
            AnimationStudioProjectOrigin.ImportedOriginal or
            AnimationStudioProjectOrigin.ImportedModified))
        {
            throw new InvalidDataException(
                $"Project origin {manifest.Origin} cannot receive an Existing-BILE edit set.");
        }

        string sourceSha256 = HashFile(sourcePath);
        if (!string.Equals(sourceSha256, manifest.Source?.BileSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("External source SHA-256 does not match the imported project source.");
        }

        string identityPath = ResolveProjectPath(
            projectRoot,
            manifest.RecordIdentityIndexPath ?? throw new InvalidDataException("Project has no record identity index."),
            "Record identity index");
        AnimationStudioRecordIdentityIndex identityIndex = _identityStore.Load(identityPath);
        ValidateSourceAgainstIdentityIndex(sourcePath, sourceSha256, identityIndex);
        string identitySha256 = HashFile(identityPath);

        ExistingBileEditPlan plan = _planner.ValidateAndPlan(
            sourcePath,
            kind,
            recordIndex,
            newRawValue,
            affineComponentOffset);
        if (!plan.RepositoryValidationPassed || plan.MutationRequest is null || plan.Status != "Conditional")
        {
            throw new InvalidDataException(
                $"Edit kind {kind} did not produce a Conditional repository-validated plan.");
        }

        BileFieldMutationRequest mutation = plan.MutationRequest;
        AnimationStudioRecordIdentity recordIdentity = identityIndex.Entries.SingleOrDefault(entry =>
            entry.Kind == AnimationStudioRecordIdentityKind.Record &&
            entry.SectionName == mutation.SectionName &&
            entry.RecordIndex == mutation.RecordIndex)
            ?? throw new InvalidDataException(
                $"Record identity is missing for {mutation.SectionName}[{mutation.RecordIndex}].");

        string editRelativePath = NormalizeRelativePath(Path.Combine(
            AnimationStudioProjectLayout.MetadataDirectoryName,
            AnimationStudioProjectLayout.EditSetFileName));
        string editPath = ResolveProjectPath(projectRoot, editRelativePath, "Project edit set");
        AnimationStudioProjectEditSet? existing = null;
        if (manifest.Origin == AnimationStudioProjectOrigin.ImportedModified)
        {
            if (!string.Equals(manifest.EditSetPath, editRelativePath, StringComparison.Ordinal))
            {
                throw new InvalidDataException("ImportedModified project uses an unexpected edit-set path.");
            }

            existing = _editSetStore.Load(editPath);
            string existingSha256 = HashFile(editPath);
            if (!string.Equals(existingSha256, manifest.EditSetSha256, StringComparison.OrdinalIgnoreCase) ||
                existing.Operations.Count != manifest.EditOperationCount)
            {
                throw new InvalidDataException("Project manifest and edit set disagree.");
            }

            if (!string.Equals(existing.SourceBileSha256, sourceSha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(existing.RecordIdentityIndexSha256, identitySha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Existing edit set is not bound to the current source identity.");
            }
        }

        List<AnimationStudioProjectEditOperation> operations = existing?.Operations.ToList() ?? [];
        string operationId = $"edit-{operations.Count + 1:D4}";
        AnimationStudioProjectEditOperation operation = new()
        {
            OperationId = operationId,
            Kind = MapKind(kind),
            ContractVersion = "ExistingBileSafeEditContract/v1",
            SectionName = mutation.SectionName,
            RecordIndex = mutation.RecordIndex,
            FieldOffset = mutation.FieldOffset,
            Width = mutation.Width,
            ExpectedOldValue = mutation.ExpectedOldValue,
            NewValue = mutation.NewValue,
            BaseRecordRawSha256 = recordIdentity.RawSha256,
            Status = "Conditional",
            RequiresRecoveredPlayerValidation = true,
            RequiresOriginalGameValidation = true,
            ValidationNotes = plan.ValidationNotes.ToList(),
        };
        operations.Add(operation);

        AnimationStudioProjectEditSet updatedEditSet = new()
        {
            SourceBileSha256 = sourceSha256,
            RecordIdentityIndexSha256 = identitySha256,
            Operations = operations,
        };
        string temporaryEditPath = editPath + $".{Guid.NewGuid():N}.tmp";
        string temporaryManifestPath = manifestPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            _editSetStore.Save(temporaryEditPath, updatedEditSet);
            string editSetSha256 = HashFile(temporaryEditPath);
            AnimationStudioProjectManifest updatedManifest = manifest with
            {
                Origin = AnimationStudioProjectOrigin.ImportedModified,
                CompileStrategy = AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit,
                ValidationState = AnimationStudioProjectValidationState.RepositoryValidated,
                EditSetPath = editRelativePath,
                EditSetSha256 = editSetSha256,
                EditOperationCount = operations.Count,
            };
            _manifestStore.Save(temporaryManifestPath, updatedManifest);
            _ = _editSetStore.Load(temporaryEditPath);
            _ = _manifestStore.Load(temporaryManifestPath);

            PublishPairWithRollback(
                manifestPath,
                temporaryManifestPath,
                editPath,
                temporaryEditPath);
            return new ProjectEditSetAppendResult(
                projectRoot,
                editPath,
                editSetSha256,
                operations.Count,
                operation,
                updatedManifest.Origin,
                updatedManifest.CompileStrategy,
                updatedManifest.ValidationState);
        }
        finally
        {
            DeleteIfExists(temporaryEditPath);
            DeleteIfExists(temporaryManifestPath);
        }
    }

    public static void ValidateSourceAgainstIdentityIndex(
        string sourcePath,
        string sourceSha256,
        AnimationStudioRecordIdentityIndex identityIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSha256);
        ArgumentNullException.ThrowIfNull(identityIndex);
        if (!string.Equals(identityIndex.SourceBileSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Record identity index source hash does not match the external source.");
        }

        byte[] source = File.ReadAllBytes(sourcePath);
        foreach (AnimationStudioRecordIdentity entry in identityIndex.Entries)
        {
            if (entry.FileOffset > source.Length - entry.Size)
            {
                throw new InvalidDataException(
                    $"Record identity {entry.SectionName}/{entry.RecordIndex} exceeds the source file.");
            }

            string actual = Convert.ToHexString(
                SHA256.HashData(source.AsSpan(entry.FileOffset, entry.Size))).ToLowerInvariant();
            if (!string.Equals(actual, entry.RawSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Record identity mismatch for {entry.SectionName}[{entry.RecordIndex}].");
            }
        }
    }

    private static AnimationStudioProjectEditKind MapKind(ExistingBileEditKind kind) => kind switch
    {
        ExistingBileEditKind.BeleAffineComponent => AnimationStudioProjectEditKind.BeleAffineComponent,
        ExistingBileEditKind.BeleColour => AnimationStudioProjectEditKind.BeleColour,
        ExistingBileEditKind.BeleInitialPhase => AnimationStudioProjectEditKind.BeleInitialPhase,
        ExistingBileEditKind.BelePlaybackMode => AnimationStudioProjectEditKind.BelePlaybackMode,
        ExistingBileEditKind.BmrfFrameMarker => AnimationStudioProjectEditKind.BmrfFrameMarker,
        ExistingBileEditKind.BxdiElementReference => AnimationStudioProjectEditKind.BxdiElementReference,
        ExistingBileEditKind.BxdiChildClipReference => AnimationStudioProjectEditKind.BxdiChildClipReference,
        _ => throw new InvalidDataException($"Edit kind {kind} is not eligible for a project edit set."),
    };

    private static void PublishPairWithRollback(
        string manifestPath,
        string temporaryManifestPath,
        string editPath,
        string temporaryEditPath)
    {
        byte[] originalManifest = File.ReadAllBytes(manifestPath);
        byte[]? originalEdit = File.Exists(editPath) ? File.ReadAllBytes(editPath) : null;
        try
        {
            File.Move(temporaryEditPath, editPath, overwrite: true);
            File.Move(temporaryManifestPath, manifestPath, overwrite: true);
        }
        catch
        {
            File.WriteAllBytes(manifestPath, originalManifest);
            if (originalEdit is null)
            {
                DeleteIfExists(editPath);
            }
            else
            {
                File.WriteAllBytes(editPath, originalEdit);
            }

            throw;
        }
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

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/');
}

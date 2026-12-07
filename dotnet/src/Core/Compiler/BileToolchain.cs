// SPDX-License-Identifier: GPL-3.0-only

using System.Security.Cryptography;
using WC4.AnimationStudio.Core;
using WC4.AnimationStudio.ProjectModel;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public sealed record BileInspectionSummary(
    string SourcePath,
    long Size,
    string Sha256,
    int Version,
    float FramesPerSecond,
    int SectionCount,
    int ClipCount,
    int LayerCount,
    int KeySegmentCount,
    int ChildReferenceCount,
    int ElementCount,
    int GraphCycleCount);

public sealed class BileInspectionService
{
    private readonly BileParser _parser;

    public BileInspectionService()
        : this(new BileParser())
    {
    }

    public BileInspectionService(BileParser parser)
    {
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
    }

    public BileInspectionSummary Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        BileDocument document = _parser.ParseFile(path);
        return new BileInspectionSummary(
            document.SourcePath,
            document.Size,
            document.Sha256,
            document.Version,
            document.FramesPerSecond,
            document.SectionCount,
            document.Clips.Length,
            document.Layers.Length,
            document.KeySegments.Length,
            document.ChildReferences.Length,
            document.Elements.Length,
            document.GraphCycles.Length);
    }
}

public sealed record BileBuildRequest(
    AnimationStudioProjectManifest Project,
    string ProjectDirectory,
    string OutputPath);

public sealed record BileBuildEligibility(
    bool CanBuild,
    string Status,
    string Reason,
    AnimationStudioProjectOrigin Origin,
    AnimationStudioCompileStrategy CompileStrategy,
    AnimationStudioProjectValidationState ValidationState,
    bool RecordIdentityIndexValidated,
    bool ProjectEditSetValidated,
    bool OriginalPayloadAvailableInProject);

public sealed class BileCompilationGate
{
    private readonly AnimationStudioRecordIdentityIndexStore _identityStore = new();
    private readonly AnimationStudioProjectEditSetStore _editSetStore = new();

    public bool IsAvailable => AnimationStudioFoundationInfo.Current.Capabilities.CanWriteBile;

    public BileBuildEligibility Evaluate(BileBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProjectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputPath);
        AnimationStudioProjectValidationResult validation =
            AnimationStudioProjectValidator.Validate(request.Project);
        if (!validation.IsValid)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, validation.Errors));
        }

        string projectDirectory = Path.GetFullPath(request.ProjectDirectory);
        if (!Directory.Exists(projectDirectory))
        {
            throw new DirectoryNotFoundException($"Project directory does not exist: {projectDirectory}");
        }

        bool identityValidated = false;
        string? identitySha256 = null;
        if (!string.IsNullOrWhiteSpace(request.Project.RecordIdentityIndexPath))
        {
            string identityPath = Path.GetFullPath(
                Path.Combine(projectDirectory, request.Project.RecordIdentityIndexPath));
            EnsureInsideProject(projectDirectory, identityPath, "Record identity index");
            AnimationStudioRecordIdentityIndex identityIndex = _identityStore.Load(identityPath);
            if (identityIndex.Entries.Count != request.Project.RecordIdentityCount ||
                !string.Equals(
                    identityIndex.SourceBileSha256,
                    request.Project.Source?.BileSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "Project manifest and record identity index disagree about source identity.");
            }

            identitySha256 = HashFile(identityPath);
            identityValidated = true;
        }

        bool editSetValidated = false;
        if (request.Project.CompileStrategy == AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit)
        {
            string editSetPath = Path.GetFullPath(Path.Combine(
                projectDirectory,
                request.Project.EditSetPath ?? throw new InvalidDataException("Project has no edit-set path.")));
            EnsureInsideProject(projectDirectory, editSetPath, "Project edit set");
            AnimationStudioProjectEditSet editSet = _editSetStore.Load(editSetPath);
            if (!string.Equals(HashFile(editSetPath), request.Project.EditSetSha256, StringComparison.OrdinalIgnoreCase) ||
                editSet.Operations.Count != request.Project.EditOperationCount ||
                !string.Equals(editSet.SourceBileSha256, request.Project.Source?.BileSha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(editSet.RecordIdentityIndexSha256, identitySha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Project manifest, identity index and edit set disagree.");
            }

            editSetValidated = true;
        }

        bool rawAvailable = false;
        if (request.Project.Source is not null)
        {
            string rawPath = Path.GetFullPath(
                Path.Combine(projectDirectory, request.Project.Source.BilePath));
            EnsureInsideProject(projectDirectory, rawPath, "Source BILE path");
            rawAvailable = File.Exists(rawPath);
        }

        string reason = request.Project.CompileStrategy switch
        {
            AnimationStudioCompileStrategy.PreserveExact when
                request.Project.Source?.RawPayloadState == AnimationStudioRawPayloadState.ExternalReferenceRequired =>
                "Imported original payload is intentionally external and is not stored in the project. Use the hash-matched source with roundtrip; project build has no external-source parameter yet.",
            AnimationStudioCompileStrategy.PreserveExact when !rawAvailable =>
                "PreserveExact requires the project-relative raw source, but it is unavailable.",
            AnimationStudioCompileStrategy.PreserveExact =>
                "Project build remains disabled even when raw payload is present; only the dedicated roundtrip command is authorized.",
            AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit =>
                "The project edit set is repository-validated. Use build-existing with the hash-matched external source; evaluation-only build has no source parameter and never creates output.",
            AnimationStudioCompileStrategy.CopyFromPrototype =>
                "Prototype record cloning is NoGo.",
            AnimationStudioCompileStrategy.NewBileGeneration =>
                "New BILE generation is NoGo.",
            _ => "Unsupported compile strategy.",
        };

        return new BileBuildEligibility(
            CanBuild: false,
            Status: "NoGo",
            reason,
            request.Project.Origin,
            request.Project.CompileStrategy,
            request.Project.ValidationState,
            identityValidated,
            editSetValidated,
            rawAvailable);
    }

    public void Build(BileBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        BileBuildEligibility eligibility = Evaluate(request);
        throw new AnimationStudioCapabilityException(
            "BileProjectBuild",
            $"Project build is {eligibility.Status}: {eligibility.Reason}");
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void EnsureInsideProject(string projectDirectory, string candidatePath, string description)
    {
        string root = Path.TrimEndingDirectorySeparator(projectDirectory) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidatePath.StartsWith(root, comparison))
        {
            throw new InvalidDataException($"{description} escapes the project directory.");
        }
    }
}

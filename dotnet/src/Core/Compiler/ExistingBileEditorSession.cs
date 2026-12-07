// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Security.Cryptography;
using WC4.AnimationStudio.ProjectModel;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

public sealed record ExistingBileEditorSection(
    string Name,
    int Offset,
    int Size,
    uint Count,
    int HeaderSize,
    int PayloadOffset,
    int PayloadSize,
    int? RecordSize,
    uint RawHeaderValue);

public sealed record ExistingBileEditorClip(
    int Index,
    string Name,
    bool IsStaticImage,
    int FrameCount,
    int LayerCount,
    int TotalKeySegmentCount,
    int TotalChildReferenceCount,
    int AtlasImageIndex,
    float LocalOffsetX,
    float LocalOffsetY,
    uint Raw10,
    uint Raw14,
    uint Raw30,
    uint Raw34,
    int FileOffset);

public sealed record ExistingBileEditorTimelineLayer(
    int LayerIndex,
    int SegmentIndex,
    int FrameMarker,
    int ChildCount,
    int FirstChildReferenceIndex);

public sealed record ExistingBileEditorTimelineFrame(
    int Frame,
    ImmutableArray<ExistingBileEditorTimelineLayer> Layers)
{
    public string Summary => string.Join(
        " | ",
        Layers.Select(layer =>
            $"L{layer.LayerIndex}:S{layer.SegmentIndex}@{layer.FrameMarker} children={layer.ChildCount}"));
}

public sealed record ExistingBileEditorEditableField(
    ExistingBileEditKind Kind,
    string Label,
    string SectionName,
    int RecordIndex,
    int FieldOffset,
    int Width,
    uint CurrentRawValue,
    string DisplayValue,
    string InputConstraint,
    string Status);

public sealed record ExistingBileEditorProjectSnapshot(
    string ProjectDirectory,
    string ExternalSourcePath,
    string ProjectId,
    string DisplayName,
    AnimationStudioProjectOrigin Origin,
    AnimationStudioCompileStrategy CompileStrategy,
    AnimationStudioProjectValidationState ValidationState,
    string SourceSha256,
    int Version,
    float FramesPerSecond,
    int SectionCount,
    int ElementCount,
    int ChildReferenceCount,
    int KeySegmentCount,
    int LayerCount,
    int ClipCount,
    ImmutableArray<ExistingBileEditorSection> Sections,
    ImmutableArray<ExistingBileEditorClip> Clips,
    ImmutableArray<AnimationStudioProjectEditOperation> Operations);

public sealed class ExistingBileEditorSession
{
    private readonly BileRawImage _image;
    private readonly TextureAtlas _syntheticAtlas;

    internal ExistingBileEditorSession(
        ExistingBileEditorProjectSnapshot snapshot,
        BileRawImage image)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _image = image ?? throw new ArgumentNullException(nameof(image));
        _syntheticAtlas = BileRecoveredPlayerFingerprintService.CreateSyntheticAtlasForValidation(
            image.SemanticDocument);
    }

    public ExistingBileEditorProjectSnapshot Snapshot { get; }

    public ImmutableArray<ExistingBileEditorTimelineFrame> GetTimeline(int clipIndex)
    {
        BileDocument document = _image.SemanticDocument;
        BileClip clip = GetClip(document, clipIndex);
        ImmutableArray<ExistingBileEditorTimelineFrame>.Builder frames =
            ImmutableArray.CreateBuilder<ExistingBileEditorTimelineFrame>(clip.FrameCount);
        for (int frame = 0; frame < clip.FrameCount; frame++)
        {
            ImmutableArray<ExistingBileEditorTimelineLayer>.Builder layers =
                ImmutableArray.CreateBuilder<ExistingBileEditorTimelineLayer>(clip.LayerCount);
            foreach (BileLayer layer in document.GetLayers(clip))
            {
                BileKeySegment segment = document.GetActiveSegment(layer, frame);
                layers.Add(new ExistingBileEditorTimelineLayer(
                    layer.Index,
                    segment.Index,
                    segment.FrameMarker,
                    segment.ChildCount,
                    segment.ComputedChildStart));
            }

            frames.Add(new ExistingBileEditorTimelineFrame(frame, layers.MoveToImmutable()));
        }

        return frames.MoveToImmutable();
    }

    public AnimationSample PreviewFrame(int clipIndex, int frame)
    {
        BileDocument document = _image.SemanticDocument;
        BileClip clip = GetClip(document, clipIndex);
        if ((uint)frame >= (uint)clip.FrameCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frame),
                frame,
                $"Frame must be in [0,{clip.FrameCount - 1}] for clip '{clip.Name}'.");
        }

        AnimationPlayer player = new(
            document,
            _syntheticAtlas,
            clip.Name,
            AnimationPlaybackMode.Loop);
        player.SeekFrame(frame);
        return player.Sample(Affine2D.Identity, PackedColour.White);
    }

    public ImmutableArray<ExistingBileEditorEditableField> GetEditableFields(
        string sectionName,
        int recordIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        BileDocument document = _image.SemanticDocument;
        return sectionName.ToUpperInvariant() switch
        {
            "BELE" => GetElementFields(document, recordIndex),
            "BMRF" => GetSegmentFields(document, recordIndex),
            "BXDI" => GetChildFields(document, recordIndex),
            _ => throw new InvalidDataException(
                "Existing-BILE editor exposes Conditional fields only for BELE, BMRF and BXDI."),
        };
    }

    public ProjectEditSetAppendResult PlanEdit(
        ExistingBileEditKind kind,
        int recordIndex,
        uint newRawValue,
        int? affineComponentOffset = null) =>
        new ProjectEditSetService().Append(
            Snapshot.ProjectDirectory,
            Snapshot.ExternalSourcePath,
            kind,
            recordIndex,
            newRawValue,
            affineComponentOffset);

    public ExistingBileOverlayBuildResult BuildExisting(string outputPath) =>
        new ExistingBileOverlayCompiler().Build(
            Snapshot.ProjectDirectory,
            Snapshot.ExternalSourcePath,
            outputPath);

    private static ImmutableArray<ExistingBileEditorEditableField> GetElementFields(
        BileDocument document,
        int recordIndex)
    {
        if ((uint)recordIndex >= (uint)document.Elements.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(recordIndex));
        }

        BileElement element = document.Elements[recordIndex];
        (string Label, int Offset, float Value)[] affine =
        [
            ("Affine A", 0x00, element.LocalAffine.A),
            ("Affine B", 0x04, element.LocalAffine.B),
            ("Affine C", 0x08, element.LocalAffine.C),
            ("Affine D", 0x0C, element.LocalAffine.D),
            ("Translate X", 0x10, element.LocalAffine.TranslateX),
            ("Translate Y", 0x14, element.LocalAffine.TranslateY),
        ];
        ImmutableArray<ExistingBileEditorEditableField>.Builder fields =
            ImmutableArray.CreateBuilder<ExistingBileEditorEditableField>(9);
        foreach ((string label, int offset, float value) in affine)
        {
            fields.Add(new ExistingBileEditorEditableField(
                ExistingBileEditKind.BeleAffineComponent,
                label,
                "BELE",
                recordIndex,
                offset,
                4,
                BitConverter.SingleToUInt32Bits(value),
                value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                "Finite float32 raw bits; affine matrix must remain invertible.",
                "Conditional"));
        }

        fields.Add(new ExistingBileEditorEditableField(
            ExistingBileEditKind.BeleColour,
            "Packed colour RGBA",
            "BELE",
            recordIndex,
            0x18,
            4,
            element.Colour.Raw,
            $"0x{element.Colour.Raw:X8}",
            "Any uint32 packed RGBA value.",
            "Conditional"));
        fields.Add(new ExistingBileEditorEditableField(
            ExistingBileEditKind.BeleInitialPhase,
            "Initial phase",
            "BELE",
            recordIndex,
            0x1C,
            4,
            unchecked((uint)element.InitialPhase),
            element.InitialPhase.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "Non-negative phase; must fit every referenced non-static child clip.",
            "Conditional"));
        fields.Add(new ExistingBileEditorEditableField(
            ExistingBileEditKind.BelePlaybackMode,
            "Playback mode",
            "BELE",
            recordIndex,
            0x20,
            4,
            unchecked((uint)element.PlaybackMode),
            element.PlaybackMode.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "Observed domain only: 0, 1 or 2.",
            "Conditional"));
        return fields.MoveToImmutable();
    }

    private static ImmutableArray<ExistingBileEditorEditableField> GetSegmentFields(
        BileDocument document,
        int recordIndex)
    {
        if ((uint)recordIndex >= (uint)document.KeySegments.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(recordIndex));
        }

        BileKeySegment segment = document.KeySegments[recordIndex];
        return
        [
            new ExistingBileEditorEditableField(
                ExistingBileEditKind.BmrfFrameMarker,
                "Frame marker",
                "BMRF",
                recordIndex,
                0x00,
                2,
                segment.FrameMarker,
                segment.FrameMarker.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Must preserve strict segment ordering and remain inside all owning clip frame counts.",
                "Conditional"),
        ];
    }

    private static ImmutableArray<ExistingBileEditorEditableField> GetChildFields(
        BileDocument document,
        int recordIndex)
    {
        if ((uint)recordIndex >= (uint)document.ChildReferences.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(recordIndex));
        }

        BileChildReference reference = document.ChildReferences[recordIndex];
        return
        [
            new ExistingBileEditorEditableField(
                ExistingBileEditKind.BxdiElementReference,
                "BELE element reference",
                "BXDI",
                recordIndex,
                0x00,
                4,
                unchecked((uint)reference.ElementIndex),
                reference.ElementIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"Index must be in [0,{document.Elements.Length - 1}].",
                "Conditional"),
            new ExistingBileEditorEditableField(
                ExistingBileEditKind.BxdiChildClipReference,
                "Child clip reference",
                "BXDI",
                recordIndex,
                0x04,
                4,
                unchecked((uint)reference.ChildClipIndex),
                reference.ChildClipIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"Value may be -1 or a clip index in [0,{document.Clips.Length - 1}]; cycles are forbidden.",
                "Conditional"),
        ];
    }

    private static BileClip GetClip(BileDocument document, int clipIndex)
    {
        if ((uint)clipIndex >= (uint)document.Clips.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(clipIndex));
        }

        return document.Clips[clipIndex];
    }
}

public sealed class ExistingBileEditorSessionService
{
    private readonly AnimationStudioProjectManifestStore _manifestStore = new();
    private readonly AnimationStudioRecordIdentityIndexStore _identityStore = new();
    private readonly AnimationStudioProjectEditSetStore _editSetStore = new();
    private readonly BileRawImageReader _reader = new();

    public ExistingBileEditorSession Open(
        string projectDirectory,
        string externalSourcePath)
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
        string sourceSha256 = HashFile(sourcePath);
        if (!string.Equals(sourceSha256, manifest.Source?.BileSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("External source SHA-256 does not match the project manifest.");
        }

        string identityPath = ResolveProjectPath(
            projectRoot,
            manifest.RecordIdentityIndexPath ?? throw new InvalidDataException("Project has no record identity index."),
            "Record identity index");
        AnimationStudioRecordIdentityIndex identityIndex = _identityStore.Load(identityPath);
        ProjectEditSetService.ValidateSourceAgainstIdentityIndex(
            sourcePath,
            sourceSha256,
            identityIndex);

        ImmutableArray<AnimationStudioProjectEditOperation> operations = [];
        if (manifest.CompileStrategy == AnimationStudioCompileStrategy.ExistingBileKnownFieldEdit)
        {
            string editSetPath = ResolveProjectPath(
                projectRoot,
                manifest.EditSetPath ?? throw new InvalidDataException("Modified project has no edit set."),
                "Project edit set");
            AnimationStudioProjectEditSet editSet = _editSetStore.Load(editSetPath);
            if (!string.Equals(HashFile(editSetPath), manifest.EditSetSha256, StringComparison.OrdinalIgnoreCase) ||
                editSet.Operations.Count != manifest.EditOperationCount ||
                !string.Equals(editSet.SourceBileSha256, sourceSha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(editSet.RecordIdentityIndexSha256, HashFile(identityPath), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Project manifest, identity index and edit set disagree.");
            }

            operations = editSet.Operations.ToImmutableArray();
        }

        BileRawImage image = _reader.ReadFile(sourcePath);
        BileDocument document = image.SemanticDocument;
        ExistingBileEditorProjectSnapshot snapshot = new(
            projectRoot,
            sourcePath,
            manifest.ProjectId,
            manifest.DisplayName,
            manifest.Origin,
            manifest.CompileStrategy,
            manifest.ValidationState,
            sourceSha256,
            document.Version,
            document.FramesPerSecond,
            document.SectionCount,
            document.Elements.Length,
            document.ChildReferences.Length,
            document.KeySegments.Length,
            document.Layers.Length,
            document.Clips.Length,
            image.Sections.Select(section => new ExistingBileEditorSection(
                section.Name,
                section.Offset,
                section.Size,
                section.CountRaw,
                section.HeaderSize,
                section.PayloadOffset,
                section.PayloadSize,
                document.Sections[section.Name].RecordSize,
                section.RawHeaderValue)).ToImmutableArray(),
            document.Clips.Select(clip => new ExistingBileEditorClip(
                clip.Index,
                clip.Name,
                clip.IsStaticImage,
                clip.FrameCount,
                clip.LayerCount,
                clip.TotalKeySegmentCount,
                clip.TotalChildReferenceCount,
                clip.AtlasImageIndex,
                clip.LocalOffsetX,
                clip.LocalOffsetY,
                clip.Raw10,
                clip.Raw14,
                clip.Raw30,
                clip.Raw34,
                clip.FileOffset)).ToImmutableArray(),
            operations);
        return new ExistingBileEditorSession(snapshot, image);
    }

    private static string ResolveProjectPath(
        string projectRoot,
        string relativePath,
        string description)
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
}

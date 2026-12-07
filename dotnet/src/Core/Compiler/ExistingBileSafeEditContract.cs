// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

public enum ExistingBileEditKind
{
    BeleAffineComponent = 0,
    BeleColour = 1,
    BeleInitialPhase = 2,
    BelePlaybackMode = 3,
    BmrfFrameMarker = 4,
    BxdiElementReference = 5,
    BxdiChildClipReference = 6,
    StructuralCountAdjustment = 7,
    RecordInsertionOrDeletion = 8,
    StringPoolRewrite = 9,
    SectionReorder = 10,
}

public enum ExistingBileEditAvailability
{
    Conditional = 0,
    NoGo = 1,
}

public sealed record ExistingBileEditContractDescriptor(
    ExistingBileEditKind Kind,
    ExistingBileEditAvailability Availability,
    string SectionName,
    ImmutableArray<int> AllowedFieldOffsets,
    int Width,
    string InputConstraint,
    string StructuralInvariant,
    string UnknownFieldStrategy,
    string RecoveredPlayerRequirement,
    string OriginalValidationRequirement,
    string FailureRollback);

public sealed record ExistingBileEditPlan(
    ExistingBileEditContractDescriptor Contract,
    string InputPath,
    int RecordIndex,
    uint NewRawValue,
    BileFieldMutationRequest? MutationRequest,
    bool RepositoryValidationPassed,
    bool RequiresOriginalGameValidation,
    string Status,
    ImmutableArray<string> ValidationNotes);

public static class ExistingBileSafeEditContractCatalog
{
    public static FrozenDictionary<ExistingBileEditKind, ExistingBileEditContractDescriptor> Contracts { get; } =
        CreateContracts();

    private static FrozenDictionary<ExistingBileEditKind, ExistingBileEditContractDescriptor> CreateContracts()
    {
        const string unknowns = "Preserve every non-target byte, including all raw unknown fields and exporter residue.";
        const string player = "Mutated output must parse and complete recovered-player all-clips/all-frames canonical comparison.";
        const string original = "Original game validation is required before the edit kind can be promoted from Conditional to Go.";
        const string rollback = "Fail before publication; remove temporary output; never overwrite the input file.";

        ExistingBileEditContractDescriptor[] contracts =
        [
            new(
                ExistingBileEditKind.BeleAffineComponent,
                ExistingBileEditAvailability.Conditional,
                "BELE",
                [0x00, 0x04, 0x08, 0x0C, 0x10, 0x14],
                4,
                "New value is a finite float32 bit pattern; one existing affine component only.",
                "BELE count, record order, record size, colour, phase, playback mode and raw tail remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            new(
                ExistingBileEditKind.BeleColour,
                ExistingBileEditAvailability.Conditional,
                "BELE",
                [0x18],
                4,
                "New value is one packed 0xAABBGGRR uint32 colour.",
                "Only the existing BELE colour word changes; affine, phase, playback mode and raw tail remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            new(
                ExistingBileEditKind.BeleInitialPhase,
                ExistingBileEditAvailability.Conditional,
                "BELE",
                [0x1C],
                4,
                "New signed phase is non-negative, every use resolves to a child clip, static/null uses remain phase 0, and hierarchical uses stay below child frameCount.",
                "Child-reference topology and all record counts remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            new(
                ExistingBileEditKind.BelePlaybackMode,
                ExistingBileEditAvailability.Conditional,
                "BELE",
                [0x20],
                4,
                "New signed value is one of the confirmed modes 0=Loop, 1=OneShotStop, 2=ManualFrameHold.",
                "Child-reference topology, phase and all counts remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            new(
                ExistingBileEditKind.BmrfFrameMarker,
                ExistingBileEditAvailability.Conditional,
                "BMRF",
                [0x00],
                2,
                "New marker stays inside its owning clip frame range and preserves non-decreasing marker order inside the owning layer.",
                "BMRF childCount/raw04, BYAL ranges, BXDI ranges and all section counts remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            new(
                ExistingBileEditKind.BxdiElementReference,
                ExistingBileEditAvailability.Conditional,
                "BXDI",
                [0x00],
                4,
                "New signed element index resolves to an existing BELE record.",
                "BXDI record count, child clip reference, parent segment and all range counts remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            new(
                ExistingBileEditKind.BxdiChildClipReference,
                ExistingBileEditAvailability.Conditional,
                "BXDI",
                [0x04],
                4,
                "New signed child clip index is -1 or resolves to an existing BMTI clip and does not introduce a recursive clip cycle.",
                "BXDI record count, element reference, parent segment and all range counts remain unchanged.",
                unknowns,
                player,
                original,
                rollback),
            NoGo(
                ExistingBileEditKind.StructuralCountAdjustment,
                "Existing structural count adjustment remains NoGo because BMTI/BYAL/BMRF/BXDI counts and computed ranges require coordinated multi-record mutation."),
            NoGo(
                ExistingBileEditKind.RecordInsertionOrDeletion,
                "Record insertion or deletion remains NoGo; CopyFromPrototype and original-game validation have not been established."),
            NoGo(
                ExistingBileEditKind.StringPoolRewrite,
                "String-pool rewrite, deduplication, offset regeneration and clip rename remain NoGo."),
            NoGo(
                ExistingBileEditKind.SectionReorder,
                "Section reordering and automatic section regeneration remain NoGo."),
        ];

        return contracts.ToFrozenDictionary(contract => contract.Kind);

        static ExistingBileEditContractDescriptor NoGo(ExistingBileEditKind kind, string reason) =>
            new(
                kind,
                ExistingBileEditAvailability.NoGo,
                string.Empty,
                [],
                0,
                reason,
                "No mutation is permitted.",
                "Preserve the entire existing file.",
                "Not applicable because repository planning is refused.",
                "New evidence and original-game validation are required before reconsideration.",
                "No output may be created.");
    }
}

public sealed class ExistingBileSafeEditPlanner
{
    private readonly BileRawImageReader _reader;

    public ExistingBileSafeEditPlanner()
        : this(new BileRawImageReader())
    {
    }

    public ExistingBileSafeEditPlanner(BileRawImageReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public ExistingBileEditPlan ValidateAndPlan(
        string inputPath,
        ExistingBileEditKind kind,
        int recordIndex,
        uint newRawValue,
        int? affineComponentOffset = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ExistingBileEditContractDescriptor contract =
            ExistingBileSafeEditContractCatalog.Contracts[kind];
        if (contract.Availability == ExistingBileEditAvailability.NoGo)
        {
            return new ExistingBileEditPlan(
                contract,
                Path.GetFullPath(inputPath),
                recordIndex,
                newRawValue,
                MutationRequest: null,
                RepositoryValidationPassed: false,
                RequiresOriginalGameValidation: true,
                Status: "NoGo",
                [contract.InputConstraint]);
        }

        BileRawImage image = _reader.ReadFile(inputPath);
        BileDocument document = image.SemanticDocument;
        int fieldOffset = kind == ExistingBileEditKind.BeleAffineComponent
            ? affineComponentOffset ?? throw new ArgumentNullException(
                nameof(affineComponentOffset),
                "Affine component edit requires one explicit BELE field offset.")
            : contract.AllowedFieldOffsets.Single();
        if (!contract.AllowedFieldOffsets.Contains(fieldOffset))
        {
            throw new ArgumentOutOfRangeException(
                nameof(affineComponentOffset),
                $"Offset 0x{fieldOffset:X} is not allowed for {kind}.");
        }

        ValidateRecordIndex(document, kind, recordIndex);
        ImmutableArray<string>.Builder notes = ImmutableArray.CreateBuilder<string>();
        switch (kind)
        {
            case ExistingBileEditKind.BeleAffineComponent:
                ValidateFiniteFloat(newRawValue);
                notes.Add($"Finite float32 {BitConverter.Int32BitsToSingle(unchecked((int)newRawValue)):R} accepted.");
                break;
            case ExistingBileEditKind.BeleColour:
                notes.Add("Packed colour is structurally unconstrained; original visual validation remains required.");
                break;
            case ExistingBileEditKind.BeleInitialPhase:
                ValidateInitialPhase(document, recordIndex, unchecked((int)newRawValue), notes);
                break;
            case ExistingBileEditKind.BelePlaybackMode:
                ValidatePlaybackMode(unchecked((int)newRawValue));
                notes.Add("Playback mode is in the confirmed 0..2 set.");
                break;
            case ExistingBileEditKind.BmrfFrameMarker:
                ValidateFrameMarker(document, recordIndex, checked((ushort)newRawValue), notes);
                break;
            case ExistingBileEditKind.BxdiElementReference:
                ValidateElementReference(document, unchecked((int)newRawValue));
                notes.Add("Element reference resolves to an existing BELE record.");
                break;
            case ExistingBileEditKind.BxdiChildClipReference:
                ValidateChildClipReference(document, recordIndex, unchecked((int)newRawValue), notes);
                break;
            default:
                throw new InvalidOperationException($"Conditional edit kind {kind} has no validator.");
        }

        BileRawSection section = image.Sections.Single(section => section.Name == contract.SectionName);
        int recordSize = section.RecordSizeOrThrow();
        int fileOffset = checked(section.PayloadOffset + recordIndex * recordSize + fieldOffset);
        uint oldRawValue = ReadRawValue(image.Bytes.AsSpan(fileOffset, contract.Width), contract.Width);
        if (oldRawValue == newRawValue)
        {
            throw new ArgumentException("New value must differ from the current value.", nameof(newRawValue));
        }

        notes.Add("Unknown fields and every non-target byte are preserved by the Stage 1D changed-byte-set gate.");
        notes.Add("Repository validation does not replace original-game validation.");
        return new ExistingBileEditPlan(
            contract,
            Path.GetFullPath(inputPath),
            recordIndex,
            newRawValue,
            new BileFieldMutationRequest(
                contract.SectionName,
                recordIndex,
                fieldOffset,
                contract.Width,
                oldRawValue,
                newRawValue),
            RepositoryValidationPassed: true,
            RequiresOriginalGameValidation: true,
            Status: "Conditional",
            notes.ToImmutable());
    }

    private static void ValidateRecordIndex(BileDocument document, ExistingBileEditKind kind, int recordIndex)
    {
        int count = kind switch
        {
            ExistingBileEditKind.BeleAffineComponent or
            ExistingBileEditKind.BeleColour or
            ExistingBileEditKind.BeleInitialPhase or
            ExistingBileEditKind.BelePlaybackMode => document.Elements.Length,
            ExistingBileEditKind.BmrfFrameMarker => document.KeySegments.Length,
            ExistingBileEditKind.BxdiElementReference or
            ExistingBileEditKind.BxdiChildClipReference => document.ChildReferences.Length,
            _ => throw new InvalidOperationException($"Edit kind {kind} has no record collection."),
        };
        if ((uint)recordIndex >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(recordIndex),
                recordIndex,
                $"Record index must be in [0,{count - 1}] for {kind}.");
        }
    }

    private static void ValidateFiniteFloat(uint rawValue)
    {
        float value = BitConverter.Int32BitsToSingle(unchecked((int)rawValue));
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(rawValue), "Affine component must be a finite float32 value.");
        }
    }

    private static void ValidateInitialPhase(
        BileDocument document,
        int elementIndex,
        int phase,
        ImmutableArray<string>.Builder notes)
    {
        if (phase < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(phase), "Initial phase must be non-negative.");
        }

        BileChildReference[] usages = document.ChildReferences
            .Where(reference => reference.ElementIndex == elementIndex)
            .ToArray();
        if (usages.Length == 0)
        {
            throw new InvalidDataException(
                $"BELE {elementIndex} is unreferenced; initial-phase context cannot be validated safely.");
        }

        foreach (BileChildReference usage in usages)
        {
            if (usage.ChildClipIndex < 0 || document.Clips[usage.ChildClipIndex].IsStaticImage)
            {
                if (phase != 0)
                {
                    throw new InvalidDataException(
                        $"BELE {elementIndex} has a null/static child use at BXDI {usage.Index}; safe phase must remain 0.");
                }

                continue;
            }

            BileClip child = document.Clips[usage.ChildClipIndex];
            if (phase >= child.FrameCount)
            {
                throw new InvalidDataException(
                    $"Initial phase {phase} is outside child clip {child.Index} frame range 0..{child.FrameCount - 1}.");
            }
        }

        notes.Add($"Initial phase is valid for all {usages.Length} BXDI use(s) of BELE {elementIndex}.");
    }

    private static void ValidatePlaybackMode(int mode)
    {
        if (mode is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode),
                "Playback mode must be 0=Loop, 1=OneShotStop, or 2=ManualFrameHold.");
        }
    }

    private static void ValidateFrameMarker(
        BileDocument document,
        int segmentIndex,
        ushort marker,
        ImmutableArray<string>.Builder notes)
    {
        BileLayer? ownerLayer = document.Layers.FirstOrDefault(layer =>
            segmentIndex >= layer.ComputedKeySegmentStart &&
            segmentIndex < layer.ComputedKeySegmentStart + checked((int)layer.KeySegmentCount));
        if (ownerLayer is null)
        {
            throw new InvalidDataException($"BMRF {segmentIndex} has no owning BYAL layer.");
        }

        BileClip? ownerClip = document.Clips.FirstOrDefault(clip =>
            ownerLayer.Index >= clip.ComputedLayerStart &&
            ownerLayer.Index < clip.ComputedLayerStart + clip.LayerCount);
        if (ownerClip is null)
        {
            throw new InvalidDataException($"BYAL {ownerLayer.Index} has no owning BMTI clip.");
        }

        if (marker >= ownerClip.FrameCount)
        {
            throw new InvalidDataException(
                $"Frame marker {marker} is outside owning clip {ownerClip.Index} frame range 0..{ownerClip.FrameCount - 1}.");
        }

        int position = segmentIndex - ownerLayer.ComputedKeySegmentStart;
        if (position > 0)
        {
            ushort previous = document.KeySegments[segmentIndex - 1].FrameMarker;
            if (marker < previous)
            {
                throw new InvalidDataException(
                    $"Frame marker {marker} is below previous layer marker {previous}.");
            }
        }

        if (position + 1 < ownerLayer.KeySegmentCount)
        {
            ushort next = document.KeySegments[segmentIndex + 1].FrameMarker;
            if (marker > next)
            {
                throw new InvalidDataException(
                    $"Frame marker {marker} exceeds next layer marker {next}.");
            }
        }

        notes.Add($"Frame marker remains ordered inside BYAL {ownerLayer.Index} and inside BMTI {ownerClip.Index} frame range.");
    }

    private static void ValidateElementReference(BileDocument document, int elementIndex)
    {
        if ((uint)elementIndex >= (uint)document.Elements.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(elementIndex),
                elementIndex,
                $"Element reference must be in [0,{document.Elements.Length - 1}].");
        }
    }

    private static void ValidateChildClipReference(
        BileDocument document,
        int referenceIndex,
        int childClipIndex,
        ImmutableArray<string>.Builder notes)
    {
        if (childClipIndex < -1 || childClipIndex >= document.Clips.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(childClipIndex),
                childClipIndex,
                $"Child clip reference must be -1 or in [0,{document.Clips.Length - 1}].");
        }

        int[] parentByReference = BuildParentClipMap(document);
        int parentClipIndex = parentByReference[referenceIndex];
        if (parentClipIndex < 0)
        {
            throw new InvalidDataException($"BXDI {referenceIndex} has no owning parent clip.");
        }

        if (IntroducesCycle(document, referenceIndex, parentByReference, childClipIndex))
        {
            throw new InvalidDataException(
                $"Changing BXDI {referenceIndex} to child clip {childClipIndex} would introduce a recursive clip cycle.");
        }

        notes.Add(childClipIndex < 0
            ? $"BXDI {referenceIndex} remains a legal null child reference."
            : $"BXDI {referenceIndex} resolves to BMTI {childClipIndex} without introducing a clip cycle.");
    }

    private static int[] BuildParentClipMap(BileDocument document)
    {
        int[] output = Enumerable.Repeat(-1, document.ChildReferences.Length).ToArray();
        foreach (BileClip clip in document.Clips)
        {
            foreach (BileLayer layer in document.GetLayers(clip))
            {
                foreach (BileKeySegment segment in document.GetSegments(layer))
                {
                    foreach (BileChildReference child in document.GetChildren(segment))
                    {
                        if (output[child.Index] >= 0)
                        {
                            throw new InvalidDataException($"BXDI {child.Index} has multiple owning clips.");
                        }

                        output[child.Index] = clip.Index;
                    }
                }
            }
        }

        return output;
    }

    private static bool IntroducesCycle(
        BileDocument document,
        int targetReferenceIndex,
        IReadOnlyList<int> parentByReference,
        int replacementChildClipIndex)
    {
        List<int>[] adjacency = Enumerable.Range(0, document.Clips.Length)
            .Select(_ => new List<int>())
            .ToArray();
        foreach (BileChildReference reference in document.ChildReferences)
        {
            int parent = parentByReference[reference.Index];
            int child = reference.Index == targetReferenceIndex
                ? replacementChildClipIndex
                : reference.ChildClipIndex;
            if (parent >= 0 && child >= 0 && !document.Clips[child].IsStaticImage)
            {
                adjacency[parent].Add(child);
            }
        }

        byte[] states = new byte[adjacency.Length];
        for (int node = 0; node < adjacency.Length; node++)
        {
            if (Visit(node))
            {
                return true;
            }
        }

        return false;

        bool Visit(int node)
        {
            if (states[node] == 1)
            {
                return true;
            }

            if (states[node] == 2)
            {
                return false;
            }

            states[node] = 1;
            foreach (int child in adjacency[node])
            {
                if (Visit(child))
                {
                    return true;
                }
            }

            states[node] = 2;
            return false;
        }
    }

    private static uint ReadRawValue(ReadOnlySpan<byte> bytes, int width) => width switch
    {
        2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
        _ => throw new InvalidOperationException($"Unsupported contract width {width}."),
    };
}

internal static class BileRawSectionContractExtensions
{
    public static int RecordSizeOrThrow(this BileRawSection section) => section.Name switch
    {
        "BELE" => 44,
        "BXDI" => 8,
        "BMRF" => 8,
        "BYAL" => 8,
        "BMTI" => 56,
        _ => throw new InvalidOperationException($"Section {section.Name} does not have a fixed record size."),
    };
}

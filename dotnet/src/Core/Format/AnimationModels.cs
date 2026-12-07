// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Frozen;
using System.Collections.Immutable;

namespace WC4.Runtime.AnimationData;

public enum AnimationDiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record AnimationDiagnostic(
    string Code,
    AnimationDiagnosticSeverity Severity,
    string Message,
    string? ResourcePath = null,
    string? Context = null);

public readonly record struct Affine2D(
    float A,
    float B,
    float C,
    float D,
    float TranslateX,
    float TranslateY)
{
    public static Affine2D Identity { get; } = new(1, 0, 0, 1, 0, 0);

    public Affine2D Compose(Affine2D local) => new(
        A * local.A + C * local.B,
        B * local.A + D * local.B,
        A * local.C + C * local.D,
        B * local.C + D * local.D,
        TranslateX + A * local.TranslateX + C * local.TranslateY,
        TranslateY + B * local.TranslateX + D * local.TranslateY);

    public (float X, float Y) Transform(float x, float y) =>
        (A * x + C * y + TranslateX, B * x + D * y + TranslateY);

    public float Determinant => A * D - B * C;
}

public readonly record struct PackedColour(byte Red, byte Green, byte Blue, byte Alpha)
{
    public static PackedColour White { get; } = new(255, 255, 255, 255);

    public uint Raw => (uint)(Red | (Green << 8) | (Blue << 16) | (Alpha << 24));

    public static PackedColour FromRaw(uint value) => new(
        (byte)(value & 0xFF),
        (byte)((value >> 8) & 0xFF),
        (byte)((value >> 16) & 0xFF),
        (byte)((value >> 24) & 0xFF));

    public PackedColour Multiply(PackedColour local) => new(
        MultiplyChannel(Red, local.Red),
        MultiplyChannel(Green, local.Green),
        MultiplyChannel(Blue, local.Blue),
        MultiplyChannel(Alpha, local.Alpha));

    private static byte MultiplyChannel(byte left, byte right) =>
        (byte)((left * right + 127) / 255);
}

public sealed record MotionDefinition(
    int Index,
    string Name,
    string Type,
    string? Effect,
    float? At,
    string? Direction,
    float Speed,
    float? Time,
    FrozenDictionary<string, string> RawAttributes)
{
    public int? OriginalActionKey => Type switch
    {
        "standby" => 0,
        "ready" => 1,
        "assault" => 2,
        "random" => 3,
        "attack" => 4,
        "move" => 5,
        "hurt" => 6,
        "die" => 7,
        "cheer" => 8,
        "build" => 9,
        "back" => 10,
        "front" => 11,
        "stop" => 12,
        "heal" => 13,
        "feature" => 14,
        _ => null,
    };
}

public sealed record UnitMotionTemplate(
    int Index,
    string Name,
    string Resource,
    int RawDirection,
    float RootX,
    float RootY,
    float Scale,
    string? Strike,
    string? Logo,
    bool? Flip,
    ImmutableArray<MotionDefinition> Motions,
    FrozenDictionary<string, string> RawAttributes)
{
    public bool EffectiveFlip => Flip ?? true;

    public ImmutableArray<MotionDefinition> MotionsOfType(string type) =>
        Motions.Where(motion => string.Equals(motion.Type, type, StringComparison.Ordinal)).ToImmutableArray();
}

public enum FormationSlotKind
{
    Soldier,
    Special,
}

public sealed record FormationSlot(
    FormationSlotKind Kind,
    int Index,
    float X,
    float Y);

public sealed record FormationPosition(
    int Index,
    float X,
    float Y);

public sealed record FormationLayout(
    int RowIndex,
    ImmutableArray<FormationPosition> PrimaryPositions,
    ImmutableArray<FormationPosition> PositionsWithSpecial,
    FrozenDictionary<string, string> RawAttributes)
{
    public int PrimaryCount => PrimaryPositions.Length;
    public bool HasSpecialLayout => !PositionsWithSpecial.IsDefaultOrEmpty;
    public int RuntimeInstanceCount(bool hasSpecialBinding) =>
        PrimaryCount + (hasSpecialBinding ? 1 : 0);

    public ImmutableArray<FormationSlot> ResolveSlots(bool hasSpecialBinding)
    {
        if (!hasSpecialBinding)
        {
            return PrimaryPositions
                .Select(position => new FormationSlot(FormationSlotKind.Soldier, position.Index, position.X, position.Y))
                .ToImmutableArray();
        }

        if (!HasSpecialLayout)
        {
            throw new InvalidDataException(
                $"Formation layout row {RowIndex} has no original with-special coordinate table.");
        }

        if (PositionsWithSpecial.Length != PrimaryCount + 1)
        {
            throw new InvalidDataException(
                $"Formation layout row {RowIndex} has {PrimaryCount} primary positions but {PositionsWithSpecial.Length} with-special positions; original controller requires primary count plus one special position.");
        }

        ImmutableArray<FormationSlot>.Builder slots = ImmutableArray.CreateBuilder<FormationSlot>(PrimaryCount + 1);
        for (int index = 0; index < PrimaryCount; index++)
        {
            FormationPosition position = PositionsWithSpecial[index];
            slots.Add(new FormationSlot(FormationSlotKind.Soldier, index, position.X, position.Y));
        }

        FormationPosition special = PositionsWithSpecial[^1];
        slots.Add(new FormationSlot(FormationSlotKind.Special, 0, special.X, special.Y));
        return slots.MoveToImmutable();
    }
}

public sealed record FormationDefinition(
    int Index,
    string Name,
    int DeclaredCount,
    ImmutableArray<FormationLayout> Layouts,
    FrozenDictionary<string, string> RawAttributes);

public sealed record AnimationResourceTriplet(
    string Basename,
    string BilePath,
    string AtlasPath,
    string? TexturePath,
    bool IsComplete);

public sealed record AtlasFrame(
    int Index,
    string Name,
    int X,
    int Y,
    int Width,
    int Height,
    float ReferenceX,
    float ReferenceY,
    FrozenDictionary<string, string> RawAttributes);

public readonly record struct StaticImageLocalGeometry(
    float BileOffsetX,
    float BileOffsetY,
    float SpriteReferenceX,
    float SpriteReferenceY,
    float Left,
    float Top,
    float Right,
    float Bottom)
{
    public float Width => Right - Left;
    public float Height => Bottom - Top;

    public static StaticImageLocalGeometry Create(BileClip clip, AtlasFrame frame)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(frame);
        float offsetX = clip.LocalOffsetX;
        float offsetY = clip.LocalOffsetY;
        if (!float.IsFinite(offsetX) || !float.IsFinite(offsetY))
        {
            throw new InvalidDataException($"Static clip '{clip.Name}' has non-finite BMTI local offsets ({offsetX}, {offsetY}).");
        }

        float spriteReferenceX = frame.ReferenceX - offsetX;
        float spriteReferenceY = frame.ReferenceY - offsetY;
        float left = -spriteReferenceX;
        float top = -spriteReferenceY;
        return new StaticImageLocalGeometry(
            offsetX,
            offsetY,
            spriteReferenceX,
            spriteReferenceY,
            left,
            top,
            left + frame.Width,
            top + frame.Height);
    }
}

public sealed class TextureAtlas
{
    public TextureAtlas(
        string sourcePath,
        string declaredTextureName,
        string texturePath,
        ImmutableArray<AtlasFrame> frames)
    {
        SourcePath = sourcePath;
        DeclaredTextureName = declaredTextureName;
        TexturePath = texturePath;
        Frames = frames;
        FramesByName = frames.ToFrozenDictionary(frame => frame.Name, StringComparer.Ordinal);
    }

    public string SourcePath { get; }
    public string DeclaredTextureName { get; }
    public string TexturePath { get; }
    public ImmutableArray<AtlasFrame> Frames { get; }
    public FrozenDictionary<string, AtlasFrame> FramesByName { get; }

    public AtlasFrame GetFrame(int index)
    {
        if ((uint)index >= (uint)Frames.Length)
        {
            throw new IndexOutOfRangeException($"Atlas frame index {index} is outside [0,{Frames.Length - 1}].");
        }

        return Frames[index];
    }

    public bool TryResolveStaticClip(BileClip clip, out AtlasFrame? frame)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return FramesByName.TryGetValue(clip.Name + ".png", out frame);
    }
}

public sealed record BileSection(
    string Name,
    int Offset,
    int Size,
    int Count,
    uint RawHeaderValue,
    int HeaderSize,
    int PayloadOffset,
    int PayloadSize,
    int? RecordSize);

public sealed record BileElement(
    int Index,
    Affine2D LocalAffine,
    PackedColour Colour,
    int InitialPhase,
    int PlaybackMode,
    uint Raw24,
    uint Raw28,
    int FileOffset);

public sealed record BileChildReference(
    int Index,
    int ElementIndex,
    int ChildClipIndex,
    int FileOffset);

public sealed record BileKeySegment(
    int Index,
    ushort FrameMarker,
    ushort ChildCount,
    uint RawChildStart,
    int ComputedChildStart,
    int FileOffset);

public sealed record BileLayer(
    int Index,
    uint KeySegmentCount,
    uint RawKeySegmentStart,
    int ComputedKeySegmentStart,
    int FileOffset);

public sealed record BileClip(
    int Index,
    int AtlasImageIndex,
    uint StringOffset,
    string Name,
    uint Raw08,
    uint Raw0C,
    uint Raw10,
    uint Raw14,
    uint StaticImageFlag,
    int FrameCount,
    int LayerCount,
    int TotalKeySegmentCount,
    int TotalChildReferenceCount,
    uint RawLayerStart,
    uint Raw30,
    uint Raw34,
    int ComputedLayerStart,
    int FileOffset)
{
    public bool IsStaticImage => StaticImageFlag != 0;
    public int StaticTableIndex => AtlasImageIndex;
    public float LocalOffsetX => BitConverter.Int32BitsToSingle(unchecked((int)Raw08));
    public float LocalOffsetY => BitConverter.Int32BitsToSingle(unchecked((int)Raw0C));
}

public sealed class BileDocument
{
    public BileDocument(
        string sourcePath,
        long size,
        string sha256,
        int version,
        int payloadSize,
        int sectionOffset,
        int sectionCount,
        float framesPerSecond,
        FrozenDictionary<string, BileSection> sections,
        ImmutableArray<BileElement> elements,
        ImmutableArray<BileChildReference> childReferences,
        ImmutableArray<BileKeySegment> keySegments,
        ImmutableArray<BileLayer> layers,
        ImmutableArray<BileClip> clips,
        ImmutableArray<ImmutableArray<int>> graphCycles)
    {
        SourcePath = sourcePath;
        Size = size;
        Sha256 = sha256;
        Version = version;
        PayloadSize = payloadSize;
        SectionOffset = sectionOffset;
        SectionCount = sectionCount;
        FramesPerSecond = framesPerSecond;
        Sections = sections;
        Elements = elements;
        ChildReferences = childReferences;
        KeySegments = keySegments;
        Layers = layers;
        Clips = clips;
        ClipsByName = clips.ToFrozenDictionary(clip => clip.Name, StringComparer.Ordinal);
        GraphCycles = graphCycles;
    }

    public string SourcePath { get; }
    public long Size { get; }
    public string Sha256 { get; }
    public int Version { get; }
    public int PayloadSize { get; }
    public int SectionOffset { get; }
    public int SectionCount { get; }
    public float FramesPerSecond { get; }
    public FrozenDictionary<string, BileSection> Sections { get; }
    public ImmutableArray<BileElement> Elements { get; }
    public ImmutableArray<BileChildReference> ChildReferences { get; }
    public ImmutableArray<BileKeySegment> KeySegments { get; }
    public ImmutableArray<BileLayer> Layers { get; }
    public ImmutableArray<BileClip> Clips { get; }
    public FrozenDictionary<string, BileClip> ClipsByName { get; }
    public ImmutableArray<ImmutableArray<int>> GraphCycles { get; }

    public ReadOnlySpan<BileLayer> GetLayers(BileClip clip) =>
        Layers.AsSpan(clip.ComputedLayerStart, clip.LayerCount);

    public ReadOnlySpan<BileKeySegment> GetSegments(BileLayer layer) =>
        KeySegments.AsSpan(layer.ComputedKeySegmentStart, checked((int)layer.KeySegmentCount));

    public ReadOnlySpan<BileChildReference> GetChildren(BileKeySegment segment) =>
        ChildReferences.AsSpan(segment.ComputedChildStart, segment.ChildCount);

    public BileKeySegment GetActiveSegment(BileLayer layer, int frame)
    {
        ReadOnlySpan<BileKeySegment> segments = GetSegments(layer);
        if (segments.IsEmpty)
        {
            throw new InvalidDataException($"BILE layer {layer.Index} has no key segments.");
        }

        BileKeySegment selected = segments[0];
        foreach (BileKeySegment segment in segments)
        {
            if (segment.FrameMarker > frame)
            {
                break;
            }

            selected = segment;
        }

        return selected;
    }
}

public enum EffectEventKind
{
    Animation,
    Effect,
    Image,
}

public sealed record EffectPlanEvent(
    int Index,
    EffectEventKind Kind,
    string Resource,
    string Name,
    string Sound,
    float At,
    float X,
    float Y,
    float RotationDegrees,
    float HorizontalScale,
    float VerticalScale,
    float Speed,
    int Layer,
    FrozenDictionary<string, string> RawAttributes)
{
    public bool HasVisualReference =>
        Kind == EffectEventKind.Effect ? !string.IsNullOrEmpty(Name) : !string.IsNullOrEmpty(Resource) && !string.IsNullOrEmpty(Name);
}

public sealed record EffectPlan(
    int Index,
    string Name,
    string ListType,
    ImmutableArray<EffectPlanEvent> Events,
    FrozenDictionary<string, string> RawAttributes);

public sealed class AnimationAssetCatalog
{
    public AnimationAssetCatalog(
        string assetsRoot,
        ImmutableArray<UnitMotionTemplate> templates,
        ImmutableArray<FormationDefinition> formations,
        ImmutableArray<EffectPlan> effectPlans,
        FrozenDictionary<string, AnimationResourceTriplet> resources,
        ImmutableArray<AnimationDiagnostic> diagnostics)
    {
        AssetsRoot = assetsRoot;
        Templates = templates;
        Formations = formations;
        EffectPlans = effectPlans;
        Resources = resources;
        Diagnostics = diagnostics;
        TemplatesByName = templates.ToFrozenDictionary(template => template.Name, StringComparer.Ordinal);
        FormationsByName = formations.ToFrozenDictionary(formation => formation.Name, StringComparer.Ordinal);
        EffectPlansByName = effectPlans.ToFrozenDictionary(plan => plan.Name, StringComparer.Ordinal);
    }

    public string AssetsRoot { get; }
    public ImmutableArray<UnitMotionTemplate> Templates { get; }
    public ImmutableArray<FormationDefinition> Formations { get; }
    public ImmutableArray<EffectPlan> EffectPlans { get; }
    public FrozenDictionary<string, AnimationResourceTriplet> Resources { get; }
    public ImmutableArray<AnimationDiagnostic> Diagnostics { get; }
    public FrozenDictionary<string, UnitMotionTemplate> TemplatesByName { get; }
    public FrozenDictionary<string, FormationDefinition> FormationsByName { get; }
    public FrozenDictionary<string, EffectPlan> EffectPlansByName { get; }
}

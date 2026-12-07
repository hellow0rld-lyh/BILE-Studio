// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using WC4.Runtime.AnimationData;

namespace WC4.Runtime.AnimationPresentation;

public enum AnimationPlaybackMode
{
    Loop = 0,
    OneShotStop = 1,
    ManualFrameHold = 2,
}

public sealed record AnimationPlaybackState(
    int CurrentFrame,
    int FrameCount,
    float FramesPerSecond,
    bool IsActive,
    AnimationPlaybackMode Mode,
    double SubFrameAccumulatorSeconds)
{
    public double DurationSeconds => FrameCount / FramesPerSecond;
}

public sealed record AnimationPartState(
    ImmutableArray<int> Path,
    string ParentClipName,
    int ParentFrame,
    int LayerIndex,
    int LayerFrame,
    int SegmentIndex,
    int FrameMarker,
    int ChildReferenceIndex,
    int ElementIndex,
    string? ChildClipName,
    Affine2D LocalAffine,
    Affine2D WorldAffine,
    PackedColour LocalColour,
    PackedColour WorldColour,
    int InitialPhase,
    int PlaybackMode,
    int? ChildFrame,
    bool? ChildActive);

public sealed record AnimationDrawCommand(
    int DrawIndex,
    int FormationInstanceIndex,
    FormationSlotKind FormationSlotKind,
    int FormationSlotIndex,
    string TexturePath,
    ImmutableArray<int> Path,
    string ClipName,
    int ClipIndex,
    int RawAtlasImageIndex,
    int AtlasFrameIndex,
    AtlasFrame AtlasFrame,
    StaticImageLocalGeometry LocalGeometry,
    Affine2D BileWorldAffine,
    Affine2D RootAffine,
    Affine2D WorldAffine,
    PackedColour Colour,
    int ParentLayerIndex,
    int ParentSegmentIndex,
    int ParentElementIndex);

public sealed record AnimationSample(
    AnimationPlaybackState State,
    ImmutableArray<AnimationPartState> Parts,
    ImmutableArray<AnimationDrawCommand> DrawCommands,
    ImmutableArray<AnimationDiagnostic> Diagnostics);

internal sealed class RuntimeChildState
{
    public required int ReferenceIndex { get; init; }
    public RuntimePlayerState? Player { get; set; }
}

internal sealed class RuntimeLayerState
{
    public required int LayerIndex { get; init; }
    public required int CurrentFrame { get; set; }
    public required int SegmentPosition { get; set; }
    public required List<RuntimeChildState> Children { get; set; }
}

internal sealed class RuntimePlayerState
{
    public required int ClipIndex { get; init; }
    public required AnimationPlaybackMode PlaybackMode { get; set; }
    public required int CurrentFrame { get; set; }
    public required bool Active { get; set; }
    public required List<RuntimeLayerState> Layers { get; init; }
    public required ImmutableArray<int> Ancestry { get; init; }
}

public sealed class AnimationPlayer
{
    private readonly BileDocument _document;
    private readonly TextureAtlas _atlas;
    private readonly BileClip _clip;
    private RuntimePlayerState _player;
    private double _subFrameAccumulatorSeconds;

    public AnimationPlayer(
        BileDocument document,
        TextureAtlas atlas,
        string clipName,
        AnimationPlaybackMode playbackMode = AnimationPlaybackMode.Loop,
        int initialPhase = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(atlas);
        ArgumentException.ThrowIfNullOrWhiteSpace(clipName);
        _document = document;
        _atlas = atlas;
        if (!document.ClipsByName.TryGetValue(clipName, out BileClip? clip))
        {
            throw new KeyNotFoundException($"BILE clip '{clipName}' was not found in '{document.SourcePath}'.");
        }

        _clip = clip;
        InitialPhase = initialPhase;
        _player = Instantiate(clip.Index, initialPhase, playbackMode, []);
    }

    public string ClipName => _clip.Name;
    public int FrameCount => _clip.FrameCount;
    public float FramesPerSecond => _document.FramesPerSecond;
    public int InitialPhase { get; }
    public int CurrentFrame => _player.CurrentFrame;
    public bool IsActive => _player.Active;
    public AnimationPlaybackMode PlaybackMode => _player.PlaybackMode;

    public bool Advance(TimeSpan elapsed, double speedMultiplier = 1.0)
    {
        if (elapsed < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        }

        if (!double.IsFinite(speedMultiplier) || speedMultiplier < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(speedMultiplier));
        }

        if (!_player.Active || _player.PlaybackMode == AnimationPlaybackMode.ManualFrameHold || speedMultiplier == 0)
        {
            return false;
        }

        _subFrameAccumulatorSeconds += elapsed.TotalSeconds * speedMultiplier;
        double secondsPerFrame = 1.0 / _document.FramesPerSecond;
        bool boundary = false;
        while (_subFrameAccumulatorSeconds + 1e-12 >= secondsPerFrame && _player.Active)
        {
            _subFrameAccumulatorSeconds -= secondsPerFrame;
            boundary |= StepFrame();
        }

        return boundary;
    }

    public bool StepFrame() => StepRuntimePlayer(_player);

    public void PreviousFrame()
    {
        int target = CurrentFrame <= 0 ? FrameCount - 1 : CurrentFrame - 1;
        SeekFrame(target);
    }

    public void SeekFrame(int frame)
    {
        if ((uint)frame >= (uint)_clip.FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), frame, $"Frame must be in [0,{_clip.FrameCount - 1}].");
        }

        AnimationPlaybackMode mode = _player.PlaybackMode;
        AnimationPlaybackMode seekMode = mode == AnimationPlaybackMode.ManualFrameHold
            ? AnimationPlaybackMode.Loop
            : mode;
        _player = Instantiate(_clip.Index, InitialPhase, seekMode, []);
        _subFrameAccumulatorSeconds = 0;
        int start = _player.CurrentFrame;
        int steps = frame >= start ? frame - start : _clip.FrameCount - start + frame;
        for (int index = 0; index < steps; index++)
        {
            StepRuntimePlayer(_player);
        }

        _player.PlaybackMode = mode;
        _player.Active = true;
    }

    public void Reset()
    {
        AnimationPlaybackMode mode = _player.PlaybackMode;
        _player = Instantiate(_clip.Index, InitialPhase, mode, []);
        _subFrameAccumulatorSeconds = 0;
    }

    public void Stop()
    {
        Reset();
        _player.Active = false;
    }

    public void Play() => _player.Active = true;

    public void SetPlaybackMode(AnimationPlaybackMode mode)
    {
        _player.PlaybackMode = mode;
        _player.Active = true;
        _subFrameAccumulatorSeconds = 0;
    }

    public AnimationSample Sample(
        Affine2D rootAffine,
        PackedColour rootColour,
        int formationInstanceIndex = 0,
        FormationSlotKind formationSlotKind = FormationSlotKind.Soldier,
        int formationSlotIndex = 0)
    {
        ImmutableArray<AnimationPartState>.Builder parts = ImmutableArray.CreateBuilder<AnimationPartState>();
        ImmutableArray<AnimationDrawCommand>.Builder draws = ImmutableArray.CreateBuilder<AnimationDrawCommand>();
        ImmutableArray<AnimationDiagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<AnimationDiagnostic>();
        Collect(
            _player,
            rootAffine,
            Affine2D.Identity,
            rootColour,
            ImmutableArray.Create(_clip.Index),
            parts,
            draws,
            diagnostics,
            formationInstanceIndex,
            formationSlotKind,
            formationSlotIndex,
            -1,
            -1,
            -1);

        return new AnimationSample(
            new AnimationPlaybackState(
                _player.CurrentFrame,
                _clip.FrameCount,
                _document.FramesPerSecond,
                _player.Active,
                _player.PlaybackMode,
                _subFrameAccumulatorSeconds),
            parts.ToImmutable(),
            draws.ToImmutable(),
            diagnostics.ToImmutable());
    }

    private RuntimePlayerState Instantiate(
        int clipIndex,
        int initialPhase,
        AnimationPlaybackMode playbackMode,
        ImmutableArray<int> ancestry)
    {
        if ((uint)clipIndex >= (uint)_document.Clips.Length)
        {
            throw new InvalidDataException($"Runtime clip index {clipIndex} is outside the BMTI table.");
        }

        if (!Enum.IsDefined(playbackMode))
        {
            throw new InvalidDataException($"Unsupported playback mode {(int)playbackMode}.");
        }

        if (ancestry.Contains(clipIndex))
        {
            throw new InvalidDataException($"Runtime recursive clip cycle: {string.Join(" -> ", ancestry.Append(clipIndex))}");
        }

        BileClip clip = _document.Clips[clipIndex];
        ImmutableArray<int> currentAncestry = ancestry.Add(clipIndex);
        if (clip.IsStaticImage)
        {
            return new RuntimePlayerState
            {
                ClipIndex = clipIndex,
                PlaybackMode = playbackMode,
                CurrentFrame = 0,
                Active = true,
                Layers = [],
                Ancestry = currentAncestry,
            };
        }

        if ((uint)initialPhase >= (uint)clip.FrameCount)
        {
            throw new InvalidDataException(
                $"Initial phase {initialPhase} is outside non-static clip '{clip.Name}' range [0,{clip.FrameCount - 1}].");
        }

        List<RuntimeLayerState> layerStates = [];
        foreach (BileLayer layer in _document.GetLayers(clip))
        {
            int position = SegmentPosition(layer, initialPhase);
            BileKeySegment segment = _document.GetSegments(layer)[position];
            layerStates.Add(new RuntimeLayerState
            {
                LayerIndex = layer.Index,
                CurrentFrame = initialPhase,
                SegmentPosition = position,
                Children = InstantiateChildren(segment, currentAncestry),
            });
        }

        return new RuntimePlayerState
        {
            ClipIndex = clipIndex,
            PlaybackMode = playbackMode,
            CurrentFrame = initialPhase,
            Active = true,
            Layers = layerStates,
            Ancestry = currentAncestry,
        };
    }

    private List<RuntimeChildState> InstantiateChildren(BileKeySegment segment, ImmutableArray<int> ancestry)
    {
        List<RuntimeChildState> states = [];
        foreach (BileChildReference reference in _document.GetChildren(segment))
        {
            RuntimePlayerState? player = null;
            if (reference.ChildClipIndex >= 0)
            {
                BileElement element = _document.Elements[reference.ElementIndex];
                BileClip childClip = _document.Clips[reference.ChildClipIndex];
                int phase = childClip.IsStaticImage ? 0 : element.InitialPhase;
                player = Instantiate(
                    reference.ChildClipIndex,
                    phase,
                    (AnimationPlaybackMode)element.PlaybackMode,
                    ancestry);
            }

            states.Add(new RuntimeChildState { ReferenceIndex = reference.Index, Player = player });
        }

        return states;
    }

    private int SegmentPosition(BileLayer layer, int frame)
    {
        ReadOnlySpan<BileKeySegment> segments = _document.GetSegments(layer);
        if (segments.IsEmpty)
        {
            throw new InvalidDataException($"Layer {layer.Index} has no key segments.");
        }

        int selected = 0;
        for (int position = 0; position < segments.Length; position++)
        {
            if (segments[position].FrameMarker > frame)
            {
                break;
            }

            selected = position;
        }

        return selected;
    }

    private bool StepRuntimePlayer(RuntimePlayerState player)
    {
        BileClip clip = _document.Clips[player.ClipIndex];
        if (!player.Active || clip.IsStaticImage || player.PlaybackMode == AnimationPlaybackMode.ManualFrameHold)
        {
            return false;
        }

        foreach (RuntimeLayerState layer in player.Layers)
        {
            StepRuntimeLayer(player, layer);
        }

        player.CurrentFrame++;
        if (player.CurrentFrame < clip.FrameCount)
        {
            return false;
        }

        if (player.PlaybackMode == AnimationPlaybackMode.OneShotStop)
        {
            player.Active = false;
        }

        player.CurrentFrame = 0;
        return true;
    }

    private void StepRuntimeLayer(RuntimePlayerState player, RuntimeLayerState layerState)
    {
        BileLayer layer = _document.Layers[layerState.LayerIndex];
        ReadOnlySpan<BileKeySegment> segments = _document.GetSegments(layer);
        int lastPosition = segments.Length - 1;
        AnimationPlaybackMode mode = player.PlaybackMode;

        if (mode == AnimationPlaybackMode.ManualFrameHold)
        {
            return;
        }

        if (mode == AnimationPlaybackMode.OneShotStop && layerState.SegmentPosition == lastPosition)
        {
            return;
        }

        layerState.CurrentFrame++;
        if (layerState.SegmentPosition == lastPosition)
        {
            if (layerState.CurrentFrame >= _document.Clips[player.ClipIndex].FrameCount)
            {
                if (mode == AnimationPlaybackMode.Loop)
                {
                    layerState.SegmentPosition = 0;
                    layerState.CurrentFrame = 0;
                }

                ResetLayerChildren(player, layerState);
                return;
            }
        }
        else
        {
            int nextPosition = layerState.SegmentPosition + 1;
            if (segments[nextPosition].FrameMarker <= layerState.CurrentFrame)
            {
                layerState.SegmentPosition = nextPosition;
                ResetLayerChildren(player, layerState);
                return;
            }
        }

        foreach (RuntimeChildState child in layerState.Children)
        {
            if (child.Player is not null)
            {
                StepRuntimePlayer(child.Player);
            }
        }
    }

    private void ResetLayerChildren(RuntimePlayerState player, RuntimeLayerState layerState)
    {
        BileLayer layer = _document.Layers[layerState.LayerIndex];
        BileKeySegment segment = _document.GetSegments(layer)[layerState.SegmentPosition];
        layerState.Children = InstantiateChildren(segment, player.Ancestry);
    }

    private bool IsOriginalNullOnlyStaticLeaf(BileClip clip)
    {
        bool foundNullReference = false;
        foreach (BileLayer layer in _document.GetLayers(clip))
        {
            foreach (BileKeySegment segment in _document.GetSegments(layer))
            {
                foreach (BileChildReference reference in _document.GetChildren(segment))
                {
                    if (reference.ChildClipIndex >= 0)
                    {
                        return false;
                    }

                    foundNullReference = true;
                }
            }
        }

        return foundNullReference;
    }

    private void Collect(
        RuntimePlayerState player,
        Affine2D rootAffine,
        Affine2D parentBileAffine,
        PackedColour parentColour,
        ImmutableArray<int> path,
        ImmutableArray<AnimationPartState>.Builder parts,
        ImmutableArray<AnimationDrawCommand>.Builder draws,
        ImmutableArray<AnimationDiagnostic>.Builder diagnostics,
        int formationInstanceIndex,
        FormationSlotKind formationSlotKind,
        int formationSlotIndex,
        int parentLayerIndex,
        int parentSegmentIndex,
        int parentElementIndex)
    {
        BileClip clip = _document.Clips[player.ClipIndex];
        if (clip.IsStaticImage)
        {
            if ((uint)clip.StaticTableIndex >= (uint)_document.Clips.Length)
            {
                diagnostics.Add(new AnimationDiagnostic(
                    "STATIC_TABLE_INDEX_OUT_OF_RANGE",
                    AnimationDiagnosticSeverity.Error,
                    $"Static clip '{clip.Name}' has BMTI static table index {clip.StaticTableIndex} outside [0,{_document.Clips.Length - 1}].",
                    _document.SourcePath,
                    clip.Name));
                return;
            }

            if (clip.StaticTableIndex != clip.Index)
            {
                diagnostics.Add(new AnimationDiagnostic(
                    "UNSUPPORTED_NON_IDENTITY_STATIC_TABLE_INDEX",
                    AnimationDiagnosticSeverity.Error,
                    $"Static clip '{clip.Name}' uses BMTI static table index {clip.StaticTableIndex}; the authenticated Android 1.28.0 v4 contract only validates identity bindings.",
                    _document.SourcePath,
                    clip.Name));
                return;
            }

            if (!_atlas.TryResolveStaticClip(clip, out AtlasFrame? frame) || frame is null)
            {
                if (IsOriginalNullOnlyStaticLeaf(clip))
                {
                    diagnostics.Add(new AnimationDiagnostic(
                        "ORIGINAL_EMPTY_STATIC_LEAF",
                        AnimationDiagnosticSeverity.Info,
                        $"Static clip '{clip.Name}' has no exact atlas frame and contains only legal child=-1 references; no draw command is submitted.",
                        _document.SourcePath,
                        clip.Name));
                    return;
                }

                diagnostics.Add(new AnimationDiagnostic(
                    "ATLAS_FRAME_NAME_NOT_FOUND",
                    AnimationDiagnosticSeverity.Error,
                    $"Static clip '{clip.Name}' has raw BMTI image index {clip.AtlasImageIndex}, but no exact atlas frame name match.",
                    _atlas.SourcePath,
                    clip.Name));
                return;
            }
            StaticImageLocalGeometry geometry;
            try
            {
                geometry = StaticImageLocalGeometry.Create(clip, frame);
            }
            catch (InvalidDataException exception)
            {
                diagnostics.Add(new AnimationDiagnostic(
                    "INVALID_STATIC_LOCAL_GEOMETRY",
                    AnimationDiagnosticSeverity.Error,
                    exception.Message,
                    _document.SourcePath,
                    clip.Name));
                return;
            }

            draws.Add(new AnimationDrawCommand(
                draws.Count,
                formationInstanceIndex,
                formationSlotKind,
                formationSlotIndex,
                _atlas.TexturePath,
                path,
                clip.Name,
                clip.Index,
                clip.AtlasImageIndex,
                frame.Index,
                frame,
                geometry,
                parentBileAffine,
                rootAffine,
                rootAffine.Compose(parentBileAffine),
                parentColour,
                parentLayerIndex,
                parentSegmentIndex,
                parentElementIndex));
            return;
        }

        for (int layerPosition = player.Layers.Count - 1; layerPosition >= 0; layerPosition--)
        {
            RuntimeLayerState layerState = player.Layers[layerPosition];
            BileLayer layer = _document.Layers[layerState.LayerIndex];
            BileKeySegment segment = _document.GetSegments(layer)[layerState.SegmentPosition];
            for (int childPosition = 0; childPosition < layerState.Children.Count; childPosition++)
            {
                RuntimeChildState childState = layerState.Children[childPosition];
                BileChildReference reference = _document.ChildReferences[childState.ReferenceIndex];
                BileElement element = _document.Elements[reference.ElementIndex];
                Affine2D bileWorldAffine = parentBileAffine.Compose(element.LocalAffine);
                Affine2D worldAffine = rootAffine.Compose(bileWorldAffine);
                PackedColour worldColour = parentColour.Multiply(element.Colour);
                ImmutableArray<int> childPath = path.Add(layer.Index).Add(segment.Index).Add(childPosition);
                string? childName = reference.ChildClipIndex >= 0 ? _document.Clips[reference.ChildClipIndex].Name : null;
                parts.Add(new AnimationPartState(
                    childPath,
                    clip.Name,
                    player.CurrentFrame,
                    layer.Index,
                    layerState.CurrentFrame,
                    segment.Index,
                    segment.FrameMarker,
                    reference.Index,
                    element.Index,
                    childName,
                    element.LocalAffine,
                    worldAffine,
                    element.Colour,
                    worldColour,
                    element.InitialPhase,
                    element.PlaybackMode,
                    childState.Player?.CurrentFrame,
                    childState.Player?.Active));

                if (childState.Player is null)
                {
                    diagnostics.Add(new AnimationDiagnostic(
                        "NULL_CHILD_CLIP",
                        AnimationDiagnosticSeverity.Info,
                        $"BXDI {reference.Index} has the original legal null child clip (-1).",
                        _document.SourcePath,
                        clip.Name));
                    continue;
                }

                Collect(
                    childState.Player,
                    rootAffine,
                    bileWorldAffine,
                    worldColour,
                    childPath,
                    parts,
                    draws,
                    diagnostics,
                    formationInstanceIndex,
                    formationSlotKind,
                    formationSlotIndex,
                    layer.Index,
                    segment.Index,
                    element.Index);
            }
        }
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Shared bounded project history, independent of frontend selection and gestures.</summary>
public sealed class SpriteEditHistory
{
    private readonly Stack<string> undo = new(), redo = new();
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public void Clear() { undo.Clear(); redo.Clear(); }
    public void Record(string before, SpriteTimelineAuthoringProject after)
    {
        if (before == after.Serialize()) return;
        undo.Push(before); redo.Clear();
        if (undo.Count > 50)
        {
            var retained = undo.Take(50).Reverse().ToArray();
            undo.Clear(); foreach (var s in retained) undo.Push(s);
        }
    }
    public SpriteTimelineAuthoringProject Undo(SpriteTimelineAuthoringProject current)
    {
        if (!CanUndo) return current;
        redo.Push(current.Serialize()); return SpriteTimelineAuthoringProject.Deserialize(undo.Pop());
    }
    public SpriteTimelineAuthoringProject Redo(SpriteTimelineAuthoringProject current)
    {
        if (!CanRedo) return current;
        undo.Push(current.Serialize()); return SpriteTimelineAuthoringProject.Deserialize(redo.Pop());
    }
}

/// <summary>Frontend-neutral timeline mutations; validate the containing project before committing an edit.</summary>
public static class SpriteEditCommands
{
    private static void Need(bool ok, string reason) { if (!ok) throw new InvalidDataException(reason); }
    public static string UniqueAction(SpriteTimelineAuthoringProject project, TextureAtlas atlas, string root)
    {
        string n = root; int i = 2;
        while (project.Actions.Any(a => a.Name == n) || atlas.FramesByName.ContainsKey(n + ".png")) n = root + "_" + i++;
        return n;
    }
    public static SpriteAction AddAction(SpriteTimelineAuthoringProject project, TextureAtlas atlas)
    {
        var action = new SpriteAction { Name = UniqueAction(project, atlas, "action") };
        project.Actions.Add(action); return action;
    }
    public static SpriteAction DuplicateAction(SpriteTimelineAuthoringProject project, TextureAtlas atlas, SpriteAction action)
    {
        Need(project.Actions.Contains(action), "Unknown action.");
        var clone = System.Text.Json.JsonSerializer.Deserialize<SpriteAction>(System.Text.Json.JsonSerializer.Serialize(action))!;
        clone.Id = Guid.NewGuid();
        clone.Name = UniqueAction(project, atlas, action.Name); project.Actions.Add(clone); return clone;
    }
    public static void DeleteAction(SpriteTimelineAuthoringProject project, SpriteAction action)
    {
        Need(project.Actions.Count > 1 && project.Actions.Contains(action), "Keep at least one action.");
        project.Actions.Remove(action);
    }
    public static SpriteLayer AddLayer(SpriteAction action, string sprite, int frame)
    {
        Need(frame >= 0 && frame < action.FrameCount, "Invalid frame.");
        var layer = new SpriteLayer { Name = sprite, Keys = [new(frame, new(sprite))] };
        action.Layers.Add(layer); return layer;
    }
    public static SpriteLayer DuplicateLayer(SpriteAction action, SpriteLayer layer)
    {
        Need(action.Layers.Contains(layer), "Unknown layer.");
        var clone = new SpriteLayer { Name = layer.Name + " copy", ParentId = layer.ParentId,
            Keys = layer.Keys.Select(k => k with { Id = Guid.NewGuid() }).ToList() };
        action.Layers.Insert(action.Layers.IndexOf(layer) + 1, clone); return clone;
    }
    public static void MoveLayer(SpriteAction action, SpriteLayer layer, int delta)
    {
        int i = action.Layers.IndexOf(layer);
        Need(i >= 0, "Unknown layer.");
        long target = (long)i + delta;
        if (target < 0 || target >= action.Layers.Count) return;
        action.Layers.RemoveAt(i); action.Layers.Insert((int)target, layer);
    }
    // Convert a canvas displacement through the parent basis; preserve the exact local affine and key flags.
    public static void TranslateWorld(SpriteAction action, SpriteLayer layer, int frame, float dx, float dy)
    {
        Need(action.Layers.Contains(layer) && frame >= 0 && frame < action.FrameCount, "Unknown layer or frame.");
        Need(float.IsFinite(dx) && float.IsFinite(dy) && Math.Abs(dx) <= 1_000_000 && Math.Abs(dy) <= 1_000_000, "Invalid displacement.");
        var pose = SpriteTimelineAuthoringProject.PoseAt(layer, frame) ?? throw new InvalidDataException("No pose at frame.");
        var basis = layer.ParentId is Guid parent ? SpriteTimelineAuthoringProject.WorldTransform(action, parent, frame) : Affine2D.Identity;
        float det = basis.Determinant;
        Need(float.IsFinite(det) && Math.Abs(det) >= 1e-8f, "Cannot translate through a singular parent.");
        float x = pose.X + (basis.D * dx - basis.C * dy) / det;
        float y = pose.Y + (-basis.B * dx + basis.A * dy) / det;
        Need(float.IsFinite(x) && float.IsFinite(y) && Math.Abs(x) <= 1_000_000 && Math.Abs(y) <= 1_000_000, "Translation exceeds bounds.");
        if (dx == 0 && dy == 0) return;
        bool interpolate = layer.Keys.Last(k => k.Frame <= frame).Interpolate;
        SpriteTimelineAuthoringProject.SetKey(layer, new(frame, pose with { X = x, Y = y }, interpolate));
    }

    // Rotate and uniformly scale in canvas space around the layer's world anchor.
    // Conjugating by the parent basis preserves true world motion even with shear/reflection.
    public static SpritePose TransformWorldPose(SpritePose pose, Affine2D parent, float degrees, float factor)
    {
        Need(float.IsFinite(degrees) && Math.Abs(degrees) <= 3600 && float.IsFinite(factor) &&
            factor is >= .001f and <= 1000f, "Invalid rotation or scale factor.");
        float det = parent.Determinant;
        Need(float.IsFinite(det) && Math.Abs(det) >= 1e-8f, "Cannot transform through a singular parent.");
        if (degrees == 0 && factor == 1) return pose;
        var local = pose.ToAffine();
        var inverse = new Affine2D(parent.D / det, -parent.B / det, -parent.C / det, parent.A / det, 0, 0);
        var basis = parent with { TranslateX = 0, TranslateY = 0 };
        float angle = degrees * MathF.PI / 180f;
        float c = MathF.Cos(angle) * factor, s = MathF.Sin(angle) * factor;
        var transformed = inverse.Compose(new(c, s, -s, c, 0, 0)).Compose(basis).Compose(local with { TranslateX = 0, TranslateY = 0 });
        transformed = transformed with { TranslateX = pose.X, TranslateY = pose.Y };
        var derived = SpritePose.FromDraw(new(pose.Sprite, transformed, PackedColour.FromRaw(pose.Colour)));
        var result = pose with { Rotation = derived.Rotation, ScaleX = derived.ScaleX, ScaleY = derived.ScaleY,
            Shear = derived.Shear, ImportedBasis = transformed };
        Need(new[] { result.Rotation, result.ScaleX, result.ScaleY, result.Shear, transformed.A, transformed.B,
            transformed.C, transformed.D }.All(v => float.IsFinite(v) && Math.Abs(v) <= 1_000_000), "Transform exceeds bounds.");
        return result;
    }

    public static void TransformWorld(SpriteAction action, SpriteLayer layer, int frame, float degrees, float factor)
    {
        Need(action.Layers.Contains(layer) && frame >= 0 && frame < action.FrameCount, "Unknown layer or frame.");
        var pose = SpriteTimelineAuthoringProject.PoseAt(layer, frame) ?? throw new InvalidDataException("No pose at frame.");
        var basis = layer.ParentId is Guid parent ? SpriteTimelineAuthoringProject.WorldTransform(action, parent, frame) : Affine2D.Identity;
        var updated = TransformWorldPose(pose, basis, degrees, factor);
        if (updated == pose) return;
        SpriteTimelineAuthoringProject.SetKey(layer, new(frame, updated, layer.Keys.Last(k => k.Frame <= frame).Interpolate));
    }

    // Plan every selected key movement before mutating any layer, including overlapping selected destinations.
    public static void ShiftKeys(SpriteAction action, IReadOnlyList<(Guid Layer, int Frame)> selection, int delta)
    {
        Need(selection.Count is > 0 and <= 256 && selection.Distinct().Count() == selection.Count, "Invalid key selection.");
        var changes = new List<(SpriteLayer Layer, List<SpriteKey> Keys)>();
        foreach (var group in selection.GroupBy(x => x.Layer))
        {
            var layer = action.Layers.SingleOrDefault(l => l.Id == group.Key) ?? throw new InvalidDataException("Unknown layer.");
            var frames = group.Select(x => x.Frame).ToHashSet();
            Need(frames.All(f => layer.Keys.Any(k => k.Frame == f)), "Unknown key.");
            Need(frames.All(f => (long)f + delta >= 0 && (long)f + delta < action.FrameCount), "Key target outside action.");
            var keys = layer.Keys.Select(k => frames.Contains(k.Frame) ? k with { Frame = k.Frame + delta } : k).OrderBy(k => k.Frame).ToList();
            Need(keys.Select(k => k.Frame).Distinct().Count() == keys.Count, "Key target occupied.");
            changes.Add((layer, keys));
        }
        foreach (var change in changes) change.Layer.Keys = change.Keys;
    }

    public static void PasteKeys(SpriteAction action, IReadOnlyList<(Guid Layer, SpriteKey Key)> keys, int start)
    {
        Need(keys.Count is > 0 and <= 256 && keys.Select(k => (k.Layer, k.Key.Frame)).Distinct().Count() == keys.Count,
            "Invalid clipboard selection.");
        Need(keys.Min(k => k.Key.Frame) == 0 && start >= 0, "Clipboard offsets must start at zero.");
        var changes = new List<(SpriteLayer Layer, List<SpriteKey> Keys)>();
        foreach (var group in keys.GroupBy(k => k.Layer))
        {
            var layer = action.Layers.SingleOrDefault(l => l.Id == group.Key) ?? throw new InvalidDataException("Clipboard layer missing.");
            var added = group.Select(k => {
                Need(k.Key.Frame >= 0 && (long)start + k.Key.Frame < action.FrameCount, "Clipboard target outside action.");
                return k.Key with { Frame = start + k.Key.Frame, Id = Guid.NewGuid() };
            }).ToList();
            Need(!added.Any(k => layer.Keys.Any(old => old.Frame == k.Frame)), "Clipboard target occupied.");
            changes.Add((layer, layer.Keys.Concat(added).OrderBy(k => k.Frame).ToList()));
        }
        foreach (var change in changes) change.Layer.Keys = change.Keys;
    }

    public static void DeleteKeys(SpriteAction action, IReadOnlyList<(Guid Layer, int Frame)> selection)
    {
        Need(selection.Count is > 0 and <= 256 && selection.Distinct().Count() == selection.Count, "Invalid key selection.");
        var changes = new List<(SpriteLayer Layer, List<SpriteKey> Keys)>();
        foreach (var group in selection.GroupBy(k => k.Layer))
        {
            var layer = action.Layers.SingleOrDefault(l => l.Id == group.Key) ?? throw new InvalidDataException("Unknown layer.");
            var frames = group.Select(k => k.Frame).ToHashSet();
            Need(frames.All(f => layer.Keys.Any(k => k.Frame == f)), "Unknown key.");
            var remaining = layer.Keys.Where(k => !frames.Contains(k.Frame)).ToList();
            Need(remaining.Count > 0, "Keep at least one key per layer.");
            changes.Add((layer, remaining));
        }
        foreach (var change in changes) change.Layer.Keys = change.Keys;
    }

    public static void MoveKey(SpriteAction action, SpriteLayer layer, SpriteKey key, int target)
    {
        Need(action.Layers.Contains(layer) && layer.Keys.Contains(key), "Unknown layer or key.");
        if (target == key.Frame) return;
        Need(target >= 0 && target < action.FrameCount && !layer.Keys.Any(k => k.Frame == target), "Key target occupied or outside action.");
        layer.Keys.Remove(key); SpriteTimelineAuthoringProject.SetKey(layer, key with { Frame = target });
    }
    public static void DeleteKey(SpriteLayer layer, int frame)
    {
        Need(layer.Keys.Count > 1, "Keep at least one key; delete the layer instead.");
        layer.Keys.RemoveAll(k => k.Frame == frame);
    }
    public static void DeleteLayer(SpriteAction action, SpriteLayer layer)
    {
        Need(action.Layers.Contains(layer) && !action.Layers.Any(x => x.ParentId == layer.Id), "Reassign child layers before deleting their parent.");
        action.Layers.Remove(layer);
    }
    public static void ChangeFrameCount(SpriteAction action, int frame, bool insert)
    {
        Need(frame >= 0 && frame < action.FrameCount, "Invalid frame.");
        if (insert)
        {
            Need(action.FrameCount < 65535, "Maximum frame count.");
            foreach (var l in action.Layers) l.Keys = l.Keys.Select(k => k.Frame >= frame ? k with { Frame = k.Frame + 1 } : k).ToList();
            action.FrameCount++;
        }
        else
        {
            Need(action.FrameCount > 1, "Keep at least one frame.");
            foreach (var l in action.Layers)
            {
                var last = l.Keys[0]; l.Keys = l.Keys.Where(k => k.Frame != frame)
                    .Select(k => k.Frame > frame ? k with { Frame = k.Frame - 1 } : k).ToList();
                if (l.Keys.Count == 0) l.Keys.Add(last with { Frame = Math.Min(frame, action.FrameCount - 2) });
            }
            action.FrameCount--;
        }
    }
}

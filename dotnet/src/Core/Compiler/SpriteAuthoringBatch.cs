// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Strict, transactional, versioned authoring commands for external frontends.</summary>
public static class SpriteAuthoringBatch
{
    public const string Schema = "WC4SpriteAuthoringBatch/v1";
    private static void Need(bool ok, string reason) { if (!ok) throw new InvalidDataException(reason); }

    public static SpriteTimelineAuthoringProject Apply(SpriteTimelineAuthoringProject source, string json)
    {
        Need(json.Length <= 4_000_000, "Batch size exceeds budget.");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Fields(root, "schema", "operations");
        Need(root.GetProperty("schema").GetString() == Schema, "Unsupported batch schema.");
        var ops = root.GetProperty("operations");
        Need(ops.ValueKind == JsonValueKind.Array && ops.GetArrayLength() is > 0 and <= 256, "Invalid operation count.");
        var project = SpriteTimelineAuthoringProject.Deserialize(source.Serialize());
        var (atlas, _, _) = SpriteAuthoringService.ReadVerifiedAtlas(project);
        project.Validate(atlas);
        foreach (var op in ops.EnumerateArray())
        {
            Need(op.ValueKind == JsonValueKind.Object, "Expected edit operation object.");
            string kind = op.GetProperty("kind").GetString() ?? "";
            var action = kind == "add-action" ? null : project.Actions.SingleOrDefault(x => x.Name == op.GetProperty("action").GetString());
            Need(kind == "add-action" || action != null, "Unknown action.");
            SpriteLayer Layer() => action!.Layers.SingleOrDefault(l => l.Id == op.GetProperty("layer").GetGuid()) ?? throw new InvalidDataException("Unknown layer.");
            int Frame() => op.GetProperty("frame").GetInt32();
            switch (kind)
            {
                case "add-action":
                    Fields(op, "kind", "name", "frames", "donor");
                    project.Actions.Add(new SpriteAction { Name = RequiredString(op, "name"), FrameCount = op.GetProperty("frames").GetInt32(), RootDonorIndex = op.GetProperty("donor").GetInt32() });
                    break;
                case "duplicate-action":
                    Fields(op, "kind", "action"); SpriteEditCommands.DuplicateAction(project, atlas, action!); break;
                case "delete-action":
                    Fields(op, "kind", "action"); SpriteEditCommands.DeleteAction(project, action!); break;
                case "update-action":
                    Fields(op, "kind", "action", "name", "frames", "donor");
                    action!.Name = RequiredString(op, "name"); action.FrameCount = op.GetProperty("frames").GetInt32(); action.RootDonorIndex = op.GetProperty("donor").GetInt32(); break;
                case "add-layer":
                    Fields(op, "kind", "action", "sprite", "frame", "id");
                    var added = SpriteEditCommands.AddLayer(action!, RequiredString(op, "sprite"), Frame());
                    added.Id = op.GetProperty("id").GetGuid(); break;
                case "duplicate-layer":
                    Fields(op, "kind", "action", "layer", "id");
                    SpriteEditCommands.DuplicateLayer(action!, Layer()).Id = op.GetProperty("id").GetGuid(); break;
                case "delete-layer":
                    Fields(op, "kind", "action", "layer"); SpriteEditCommands.DeleteLayer(action!, Layer()); break;
                case "move-layer":
                    Fields(op, "kind", "action", "layer", "delta"); SpriteEditCommands.MoveLayer(action!, Layer(), op.GetProperty("delta").GetInt32()); break;
                case "update-layer":
                    Fields(op, "kind", "action", "layer", "name", "parent");
                    var l = Layer(); l.Name = RequiredString(op, "name");
                    var parent = op.GetProperty("parent"); l.ParentId = parent.ValueKind == JsonValueKind.Null ? null : parent.GetGuid(); break;
                case "set-key":
                    Fields(op, "kind", "action", "layer", "frame", "pose", "interpolate");
                    var pose = op.GetProperty("pose");
                    Fields(pose, "Sprite", "X", "Y", "Rotation", "ScaleX", "ScaleY", "Colour", "Visible", "Shear", "PivotX", "PivotY", "DrawEnabled");
                    _ = RequiredString(pose, "Sprite");
                    var keyPose = pose.Deserialize<SpritePose>() ?? throw new InvalidDataException("Missing pose.");
                    var keyLayer = Layer();
                    keyPose = keyPose with { ImportedBasis = SpriteTimelineAuthoringProject.PoseAt(keyLayer, Frame())?.ImportedBasis };
                    SpriteTimelineAuthoringProject.SetKey(keyLayer, new SpriteKey(Frame(), keyPose, op.GetProperty("interpolate").GetBoolean())); break;
                case "delete-key":
                    Fields(op, "kind", "action", "layer", "frame"); SpriteEditCommands.DeleteKey(Layer(), Frame()); break;
                case "move-key":
                    Fields(op, "kind", "action", "layer", "frame", "target");
                    var layer = Layer(); var key = layer.Keys.SingleOrDefault(k => k.Frame == Frame()) ?? throw new InvalidDataException("Unknown key.");
                    SpriteEditCommands.MoveKey(action!, layer, key, op.GetProperty("target").GetInt32()); break;
                case "translate-world":
                    Fields(op, "kind", "action", "layer", "frame", "dx", "dy");
                    SpriteEditCommands.TranslateWorld(action!, Layer(), Frame(), op.GetProperty("dx").GetSingle(), op.GetProperty("dy").GetSingle()); break;
                case "transform-world":
                    Fields(op, "kind", "action", "layer", "frame", "degrees", "factor");
                    SpriteEditCommands.TransformWorld(action!, Layer(), Frame(), op.GetProperty("degrees").GetSingle(), op.GetProperty("factor").GetSingle()); break;
                case "shift-keys":
                    Fields(op, "kind", "action", "selection", "delta");
                    var selection = op.GetProperty("selection");
                    Need(selection.ValueKind == JsonValueKind.Array && selection.GetArrayLength() is > 0 and <= 256, "Invalid key selection.");
                    var keys = selection.EnumerateArray().Select(k => {
                        Fields(k, "layer", "frame");
                        return (k.GetProperty("layer").GetGuid(), k.GetProperty("frame").GetInt32());
                    }).ToArray();
                    SpriteEditCommands.ShiftKeys(action!, keys, op.GetProperty("delta").GetInt32()); break;
                case "paste-keys":
                    Fields(op, "kind", "action", "start", "keys");
                    var clipboard = op.GetProperty("keys");
                    Need(clipboard.ValueKind == JsonValueKind.Array && clipboard.GetArrayLength() is > 0 and <= 256, "Invalid clipboard.");
                    var pasted = clipboard.EnumerateArray().Select(k => {
                        Fields(k, "layer", "offset", "pose", "interpolate");
                        var p = k.GetProperty("pose");
                        Fields(p, "Sprite", "X", "Y", "Rotation", "ScaleX", "ScaleY", "Colour", "Visible", "Shear", "PivotX", "PivotY", "DrawEnabled", "ImportedBasis");
                        _ = RequiredString(p, "Sprite");
                        var basis = p.GetProperty("ImportedBasis");
                        if (basis.ValueKind != JsonValueKind.Null)
                            Fields(basis, "A", "B", "C", "D", "TranslateX", "TranslateY", "Determinant");
                        var parsed = p.Deserialize<SpritePose>() ?? throw new InvalidDataException("Missing clipboard pose.");
                        return (k.GetProperty("layer").GetGuid(), new SpriteKey(k.GetProperty("offset").GetInt32(), parsed, k.GetProperty("interpolate").GetBoolean()));
                    }).ToArray();
                    SpriteEditCommands.PasteKeys(action!, pasted, op.GetProperty("start").GetInt32()); break;
                case "delete-keys":
                    Fields(op, "kind", "action", "selection");
                    var deletes = op.GetProperty("selection");
                    Need(deletes.ValueKind == JsonValueKind.Array && deletes.GetArrayLength() is > 0 and <= 256, "Invalid selection.");
                    SpriteEditCommands.DeleteKeys(action!, deletes.EnumerateArray().Select(k => {
                        Fields(k, "layer", "frame"); return (k.GetProperty("layer").GetGuid(), k.GetProperty("frame").GetInt32());
                    }).ToArray()); break;
                case "insert-frame": case "delete-frame":
                    Fields(op, "kind", "action", "frame"); SpriteEditCommands.ChangeFrameCount(action!, Frame(), kind == "insert-frame"); break;
                default: throw new InvalidDataException("Unsupported edit: " + kind);
            }
            project.Validate(atlas);
        }
        _ = SpriteAuthoringService.Plan(project);
        return project;
    }

    private static string RequiredString(JsonElement element, string name)
    {
        string? value = element.GetProperty(name).GetString();
        Need(!string.IsNullOrWhiteSpace(value), "Missing or empty " + name);
        return value!;
    }

    private static void Fields(JsonElement element, params string[] allowed)
    {
        Need(element.ValueKind == JsonValueKind.Object, "Expected object.");
        var remaining = allowed.ToHashSet(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            Need(remaining.Remove(property.Name), "Unknown or duplicate field: " + property.Name);
        Need(remaining.Count == 0, "Missing fields: " + string.Join(", ", remaining));
    }
}

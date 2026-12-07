// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

public sealed record SpritePose(string Sprite, float X = 0, float Y = 0, float Rotation = 0,
    float ScaleX = 1, float ScaleY = 1, uint Colour = 4294967295, bool Visible = true, float Shear = 0, Affine2D? ImportedBasis = null, float PivotX = 0, float PivotY = 0, bool DrawEnabled = true)
{
    public Affine2D ToAffine()
    {
        if (ImportedBasis is { } raw)
        {
            var derived = FromDraw(new ResearchSpriteDraw(Sprite, raw, PackedColour.FromRaw(Colour)));
            if (Rotation == derived.Rotation && ScaleX == derived.ScaleX && ScaleY == derived.ScaleY && Shear == derived.Shear)
                return raw with { TranslateX = X, TranslateY = Y };
        }
        float angle = Rotation * (MathF.PI / 180f);
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return new(c * ScaleX, s * ScaleX, c * Shear - s * ScaleY,
            s * Shear + c * ScaleY, X, Y);
    }

    public static SpritePose FromDraw(ResearchSpriteDraw draw)
    {
        var a = draw.Affine;
        float sx = MathF.Sqrt(a.A * a.A + a.B * a.B);
        float angle = sx == 0 ? MathF.Atan2(-a.C, a.D) : MathF.Atan2(a.B, a.A);
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return new(draw.Sprite, a.TranslateX, a.TranslateY, angle * (180f / MathF.PI),
            sx, -s * a.C + c * a.D, draw.Colour.Raw, true, c * a.C + s * a.D, a);
    }
}

public sealed record SpriteKey(int Frame, SpritePose Pose, bool Interpolate = false)
{
    // Stable authoring identity survives frame/pose edits and project round trips.
    // It is not a native BILE record index or proof of native field semantics.
    public Guid Id { get; init; } = Guid.NewGuid();
}

public sealed class SpriteLayer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Layer";
    public Guid? ParentId { get; set; }
    public List<SpriteKey> Keys { get; set; } = [];
}

public sealed class SpriteAction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "standby";
    public int RootDonorIndex { get; set; } = 148;
    public int FrameCount { get; set; } = 24;
    public List<SpriteLayer> Layers { get; set; } = [];
}

public sealed class SpriteTimelineAuthoringProject
{
    public string Schema { get; set; } = "WC4SpriteTimelineAuthoring/v1";
    public string AtlasXml { get; set; } = "";
    public string AtlasPng { get; set; } = "";
    public string AtlasXmlSha256 { get; set; } = "";
    public string AtlasPngSha256 { get; set; } = "";
    public List<SpriteAction> Actions { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };

    public string Serialize()
    {
        ValidateIdentityGraph();
        return JsonSerializer.Serialize(this, JsonOptions);
    }
    public static SpriteTimelineAuthoringProject Deserialize(string json)
    {
        using var document = JsonDocument.Parse(json);
        static void RejectDuplicates(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in element.EnumerateObject())
                {
                    Need(names.Add(p.Name), "Duplicate JSON property: " + p.Name);
                    RejectDuplicates(p.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) RejectDuplicates(item);
        }
        RejectDuplicates(document.RootElement);
        Need(document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("Schema", out var schema) && schema.GetString() == "WC4SpriteTimelineAuthoring/v1" &&
            document.RootElement.TryGetProperty("Actions", out _), "Missing or unsupported authoring schema.");
        var project = JsonSerializer.Deserialize<SpriteTimelineAuthoringProject>(json, JsonOptions)
            ?? throw new InvalidDataException("Missing project.");
        project.ValidateIdentityGraph();
        return project;
    }

    private static void Need(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    private void ValidateIdentityGraph()
    {
        var actionIds = new HashSet<Guid>();
        foreach (var action in Actions)
        {
            Need(action.Id != Guid.Empty && actionIds.Add(action.Id), "Duplicate or empty action identity.");
            var layerIds = new HashSet<Guid>();
            foreach (var layer in action.Layers)
            {
                Need(layer.Id != Guid.Empty && layerIds.Add(layer.Id), "Duplicate or empty layer identity.");
                var keyIds = new HashSet<Guid>();
                foreach (var key in layer.Keys)
                    Need(key.Id != Guid.Empty && keyIds.Add(key.Id), "Duplicate or empty key identity.");
            }
        }
    }

    public void Validate(TextureAtlas atlas)
    {
        ValidateIdentityGraph();
        Need(Schema == "WC4SpriteTimelineAuthoring/v1", "Unsupported project schema.");
        Need(Actions.Count is > 0 and <= 256, "Action count must be 1–256.");
        Need(atlas.Frames.Length is > 0 and <= 4096 && atlas.Frames.All(f => f.Name.EndsWith(".png", StringComparison.Ordinal)), "Invalid atlas names or count.");
        var names = atlas.Frames.Select(f => f.Name[..^4]).ToHashSet(StringComparer.Ordinal);
        long keyBudget = 0;
        foreach (var action in Actions)
        {
            Need(!string.IsNullOrWhiteSpace(action.Name) && action.Name.IndexOf('\0') < 0 && names.Add(action.Name),
                "Empty or duplicate action name.");
            Need(action.RootDonorIndex is 148 or 149 or 150 or 151, "Unsupported root donor.");
            Need(action.FrameCount is > 0 and <= ushort.MaxValue && action.Layers.Count <= 512, "Frame or layer count outside bounds.");
            var ids = action.Layers.Select(l => l.Id).ToHashSet();
            Need(ids.Count == action.Layers.Count && !ids.Contains(Guid.Empty), "Duplicate or empty layer identity.");
            var lookup = action.Layers.ToDictionary(l => l.Id);
            foreach (var layer in action.Layers)
            {
                Need(!string.IsNullOrWhiteSpace(layer.Name) && layer.Keys.Count > 0, "Layer name or keys missing.");
                var ancestors = new HashSet<Guid> { layer.Id };
                Guid? parent = layer.ParentId;
                while (parent is Guid id)
                {
                    Need(lookup.ContainsKey(id) && ancestors.Add(id), "Unknown parent or cyclic hierarchy.");
                    parent = lookup[id].ParentId;
                }
                keyBudget += layer.Keys.Count;
                Need(keyBudget <= 100_000, "Authoring key budget exceeded.");
                int previous = -1;
                foreach (var key in layer.Keys)
                {
                    Need(key.Frame > previous && key.Frame < action.FrameCount, "Keys must be sorted, unique and in range.");
                    var p = key.Pose;
                    Need(atlas.FramesByName.ContainsKey(p.Sprite + ".png"), "Unknown sprite: " + p.Sprite);
                    Need(new[] { p.X, p.Y, p.Rotation, p.ScaleX, p.ScaleY, p.Shear, p.PivotX, p.PivotY }.All(
                        f => float.IsFinite(f) && Math.Abs(f) <= 1_000_000), "Invalid transform.");
                    if (p.ImportedBasis is { } imported)
                        Need(new[] { imported.A, imported.B, imported.C, imported.D, imported.TranslateX, imported.TranslateY }.All(
                            f => float.IsFinite(f) && Math.Abs(f) <= 1_000_000), "Invalid imported affine.");
                    var m = p.ToAffine();
                    Need(new[] { m.A, m.B, m.C, m.D, m.TranslateX, m.TranslateY }.All(f => float.IsFinite(f) && Math.Abs(f) <= 1_000_000), "Invalid affine.");
                    previous = key.Frame;
                }
            }
        }
    }

    public static SpritePose? PoseAt(SpriteLayer layer, int frame)
    {
        int lo = 0, hi = layer.Keys.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (layer.Keys[mid].Frame <= frame) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return null;
        SpriteKey left = layer.Keys[lo - 1];
        SpriteKey? right = lo < layer.Keys.Count ? layer.Keys[lo] : null;
        if (frame == left.Frame) return left.Pose;
        if (!left.Interpolate || right is null) return left.Pose;
        var a = left.Pose; var b = right.Pose;
        float t = (float)(frame - left.Frame) / (right.Frame - left.Frame);
        float L(float x, float y) => x + (y - x) * t;
        float rotationDelta = ((b.Rotation - a.Rotation) % 360 + 540) % 360 - 180;
        var ca = PackedColour.FromRaw(a.Colour); var cb = PackedColour.FromRaw(b.Colour);
        byte C(byte x, byte y) => (byte)Math.Clamp(MathF.Round(L(x, y)), 0, 255);
        return a with { ImportedBasis = null, X = L(a.X, b.X), Y = L(a.Y, b.Y), Rotation = a.Rotation + rotationDelta * t,
            ScaleX = L(a.ScaleX, b.ScaleX), ScaleY = L(a.ScaleY, b.ScaleY), Shear = L(a.Shear, b.Shear),
            PivotX = L(a.PivotX, b.PivotX), PivotY = L(a.PivotY, b.PivotY),
            Colour = new PackedColour(C(ca.Red, cb.Red), C(ca.Green, cb.Green), C(ca.Blue, cb.Blue), C(ca.Alpha, cb.Alpha)).Raw };
    }

    public static void SetKey(SpriteLayer layer, SpriteKey key)
    {
        int existingIndex = layer.Keys.FindIndex(k => k.Frame == key.Frame);
        if (existingIndex >= 0)
        {
            // Editing a key at the same timeline position is an in-place edit:
            // preserve its identity even when the UI supplies a fresh value object.
            key = key with { Id = layer.Keys[existingIndex].Id };
        }
        else if (key.Id == Guid.Empty)
            key = key with { Id = Guid.NewGuid() };

        Need(!layer.Keys.Any(k => k.Id == key.Id && k.Frame != key.Frame),
            "Key identity is already bound to another key; explicitly create a new key identity.");
        layer.Keys.RemoveAll(k => k.Frame == key.Frame);
        layer.Keys.Add(key);
        layer.Keys.Sort((a, b) => a.Frame.CompareTo(b.Frame));
    }

    public static IReadOnlyList<(Guid Id, ResearchSpriteDraw Draw)> Sample(SpriteAction action, int frame)
    {
        Need(frame >= 0 && frame < action.FrameCount, "Frame outside action.");
        var lookup = action.Layers.ToDictionary(l => l.Id);
        var results = new Dictionary<Guid, (Affine2D Affine, PackedColour Colour, bool Visible)>();
        var visiting = new HashSet<Guid>();
        (Affine2D Affine, PackedColour Colour, bool Visible) Resolve(Guid id)
        {
            if (results.TryGetValue(id, out var cached)) return cached;
            Need(visiting.Add(id) && lookup.ContainsKey(id), "Invalid parent hierarchy.");
            var layer = lookup[id];
            var pose = PoseAt(layer, frame);
            var local = pose?.ToAffine() ?? Affine2D.Identity;
            var colour = PackedColour.FromRaw(pose?.Colour ?? 0);
            var visible = pose?.Visible == true;
            if (layer.ParentId is Guid parent)
            {
                var p = Resolve(parent);
                local = p.Affine.Compose(local);
                colour = p.Colour.Multiply(colour);
                visible &= p.Visible;
            }
            visiting.Remove(id);
            return results[id] = (local, colour, visible);
        }
        var draws = new List<(Guid, ResearchSpriteDraw)>();
        foreach (var layer in action.Layers)
        {
            var r = Resolve(layer.Id);
            var pose = PoseAt(layer, frame);
            if (r.Visible && pose is { DrawEnabled: true })
            {
                var drawAffine = r.Affine;
                if (pose.PivotX != 0 || pose.PivotY != 0)
                {
                    var centre = r.Affine.Transform(-pose.PivotX, -pose.PivotY);
                    drawAffine = drawAffine with { TranslateX = centre.X, TranslateY = centre.Y };
                }
                draws.Add((layer.Id, new(pose.Sprite, drawAffine, r.Colour)));
            }
        }
        return draws;
    }

    public static Affine2D WorldTransform(SpriteAction action, Guid layerId, int frame)
    {
        Need(frame >= 0 && frame < action.FrameCount, "Frame outside action.");
        var lookup = action.Layers.ToDictionary(l => l.Id);
        var chain = new Stack<Affine2D>();
        var seen = new HashSet<Guid>();
        Guid? id = layerId;
        while (id is Guid next)
        {
            Need(lookup.ContainsKey(next) && seen.Add(next), "Invalid parent hierarchy.");
            var l = lookup[next];
            chain.Push(PoseAt(l, frame)?.ToAffine() ?? Affine2D.Identity);
            id = l.ParentId;
        }
        var world = Affine2D.Identity;
        while (chain.Count > 0) world = world.Compose(chain.Pop());
        return world;
    }

    public ResearchSpriteTimeline CompilePlan(TextureAtlas atlas, int width, int height)
    {
        Validate(atlas);
        long budget = Actions.Sum(a => (long)a.FrameCount * Math.Max(1, a.Layers.Count));
        Need(budget <= 1_000_000, "Authoring sample budget exceeded.");
        var actions = Actions.Select(a => new ResearchSpriteAction(a.Name, a.RootDonorIndex,
            Enumerable.Range(0, a.FrameCount).Select(f =>
                (IReadOnlyList<ResearchSpriteDraw>)Sample(a, f).Select(d => d.Draw).ToArray()).ToArray())).ToArray();
        var plan = new ResearchSpriteTimeline(atlas, width, height, actions);
        new DonorBackedSpriteTimelineResearchCompiler().ValidatePlan(plan);
        return plan;
    }

    // Import ordered draw streams as flat editable slot layers; no native structural identities are claimed.
    public static List<SpriteAction> FromResearchPlan(ResearchSpriteTimeline plan)
    {
        var actions = new List<SpriteAction>();
        foreach (var src in plan.Actions)
        {
            var a = new SpriteAction { Name = src.Name, RootDonorIndex = src.RootDonorIndex, FrameCount = src.Frames.Count };
            int count = src.Frames.Max(f => f.Count);
            Need(count <= 512, "Too many simultaneous draws for authoring UI.");
            for (int slot = 0; slot < count; slot++)
            {
                var layer = new SpriteLayer { Name = "Draw " + (slot + 1) };
                SpritePose? previous = null;
                for (int i = 0; i < src.Frames.Count; i++)
                {
                    var f = src.Frames[i];
                    SpritePose? pose = slot < f.Count ? SpritePose.FromDraw(f[slot]) :
                        previous is null ? null : previous with { Visible = false };
                    if (pose is not null && pose != previous) layer.Keys.Add(new(i, pose));
                    previous = pose;
                }
                a.Layers.Add(layer);
            }
            actions.Add(a);
        }
        return actions;
    }
}

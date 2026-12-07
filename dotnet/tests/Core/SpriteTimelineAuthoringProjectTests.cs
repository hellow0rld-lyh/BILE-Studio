// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Frozen;
using System.Collections.Immutable;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class SpriteTimelineAuthoringProjectTests
{
    private static TextureAtlas Atlas()
    {
        var attrs = new Dictionary<string, string>().ToFrozenDictionary();
        return new("atlas.xml", "atlas.png", "atlas.png", ImmutableArray.Create(
            new AtlasFrame(0, "body.png", 0, 0, 8, 6, 0, 0, attrs),
            new AtlasFrame(1, "arm.png", 8, 0, 6, 4, 0, 0, attrs)));
    }

    private static SpriteTimelineAuthoringProject Project()
    {
        var body = new SpriteLayer { Name = "Body", Keys = [new(0, new("body", 10, 20, 0, 2, 2, 0x80FFFFFF), true),
            new(4, new("body", 30, 40, 90, 2, 2, 0x80FFFFFF))] };
        var arm = new SpriteLayer { Name = "Arm", ParentId = body.Id,
            Keys = [new(0, new("arm", 3, 0, Colour: 0x80FFFFFF)), new(3, new("arm", Visible: false))] };
        return new() { Actions = [new() { Name = "custom", FrameCount = 5, Layers = [body, arm] }] };
    }

    [Fact]
    public void RoundTripPreservesStableKeysParentAndInterpolatedWorldDraws()
    {
        var p = Project();
        var clone = SpriteTimelineAuthoringProject.Deserialize(p.Serialize());
        Assert.Equal(p.Serialize(), clone.Serialize());
        var a = clone.Actions[0];
        Assert.Equal(a.Layers[0].Id, a.Layers[1].ParentId);
        var plan = clone.CompilePlan(Atlas(), 16, 16);
        var draws = plan.Actions[0].Frames[2];
        Assert.Equal(2, draws.Count);
        Assert.Equal("body", draws[0].Sprite);
        Assert.Equal("arm", draws[1].Sprite);
        Assert.Equal(20, draws[0].Affine.TranslateX);
        Assert.Equal(30, draws[0].Affine.TranslateY);
        Assert.Equal(20 + MathF.Sqrt(18), draws[1].Affine.TranslateX, 4);
        Assert.Equal(30 + MathF.Sqrt(18), draws[1].Affine.TranslateY, 4);
        Assert.Equal((byte)64, draws[1].Colour.Alpha);
        Assert.Single(plan.Actions[0].Frames[3]);
    }

    [Fact]
    public void KeyEditingRespectsHoldAndVisibilityBeforeFirstKey()
    {
        var layer = new SpriteLayer { Keys = [new(2, new("body", X: 5))] };
        Assert.Null(SpriteTimelineAuthoringProject.PoseAt(layer, 1));
        SpriteTimelineAuthoringProject.SetKey(layer, new(4, new("arm", X: 9)));
        Assert.Equal(5, SpriteTimelineAuthoringProject.PoseAt(layer, 3)!.X);
        SpriteTimelineAuthoringProject.SetKey(layer, new(2, new("body", X: 1), true));
        Assert.Equal(2, layer.Keys.Count);
        Assert.Equal(5, SpriteTimelineAuthoringProject.PoseAt(layer, 3)!.X);
        Assert.Equal("body", SpriteTimelineAuthoringProject.PoseAt(layer, 3)!.Sprite);
        Assert.Equal("arm", SpriteTimelineAuthoringProject.PoseAt(layer, 4)!.Sprite);
    }

    [Fact]
    public void RotationInterpolatesAlongShortestArc()
    {
        var layer = new SpriteLayer { Keys = [new(0, new("body", Rotation: 350), true), new(2, new("body", Rotation: 10))] };
        var middle = SpriteTimelineAuthoringProject.PoseAt(layer, 1)!;
        Assert.Equal(360, middle.Rotation);
        Assert.Equal(10, SpriteTimelineAuthoringProject.PoseAt(layer, 2)!.Rotation);
    }

    [Fact]
    public void ImportsArbitraryAffineWithoutLosingOriginalDrawValues()
    {
        var atlas = Atlas();
        var d0 = new ResearchSpriteDraw("body", new(1.1234567f, -.364f, .25f, -.7f, 2.5f, -3.25f), new(130, 90, 33, 240));
        var d1 = new ResearchSpriteDraw("arm", new(0, 0, .91f, 1.72f, 8, 9), PackedColour.White);
        IReadOnlyList<ResearchSpriteDraw>[] frames = [new[] { d0, d1 }, Array.Empty<ResearchSpriteDraw>(), new[] { d1, d0, d1 }, new[] { d1 }];
        var original = new ResearchSpriteTimeline(atlas, 16, 16, [new("test", 149, frames)]);
        var project = new SpriteTimelineAuthoringProject { Actions = SpriteTimelineAuthoringProject.FromResearchPlan(original) };
        var clone = SpriteTimelineAuthoringProject.Deserialize(project.Serialize());
        var compiled = clone.CompilePlan(atlas, 16, 16);
        for (int f = 0; f < frames.Length; f++)
            Assert.Equal(frames[f].ToArray(), compiled.Actions[0].Frames[f].ToArray());
        var key = clone.Actions[0].Layers[0].Keys[0];
        Assert.Equal(d0.Affine with { TranslateX = 17 }, (key.Pose with { X = 17 }).ToAffine());
        Assert.NotEqual(d0.Affine, (key.Pose with { Rotation = key.Pose.Rotation + 30 }).ToAffine());
    }

    [Theory]
    [InlineData("cycle")]
    [InlineData("missing-parent")]
    [InlineData("duplicate-id")]
    [InlineData("bad-key")]
    [InlineData("duplicate-key")]
    [InlineData("bad-sprite")]
    [InlineData("nan")]
    [InlineData("name-collision")]
    [InlineData("bad-donor")]
    public void InvalidAuthoringStateFailsClosed(string fault)
    {
        var p = Project();
        var a = p.Actions[0];
        var l = a.Layers[0];
        switch (fault)
        {
            case "cycle": l.ParentId = a.Layers[1].Id; break;
            case "missing-parent": l.ParentId = Guid.NewGuid(); break;
            case "duplicate-id": a.Layers[1].Id = l.Id; break;
            case "bad-key": l.Keys.Add(new(5, new("body"))); break;
            case "duplicate-key": l.Keys.Add(new(4, new("body"))); break;
            case "bad-sprite": l.Keys[0] = new(0, new("unknown")); break;
            case "nan": l.Keys[0] = new(0, new("body", X: float.NaN)); break;
            case "name-collision": a.Name = "body"; break;
            case "bad-donor": a.RootDonorIndex = 0; break;
        }
        Assert.Throws<InvalidDataException>(() => p.CompilePlan(Atlas(), 16, 16));
    }

    [Fact]
    public void EmptyActionCompilesToBlankFrames()
    {
        var p = new SpriteTimelineAuthoringProject { Actions = [new() { Name = "empty", FrameCount = 2 }] };
        var a = p.CompilePlan(Atlas(), 16, 16).Actions[0];
        Assert.All(a.Frames, f => Assert.Empty(f));
    }

    [Fact]
    public void CustomPivotAndAnchorOnlyLayerKeepChildCoordinatesIndependentOfSpriteCentre()
    {
        var root = new SpriteLayer { Name = "Pivot", Keys = [new(0, new("body", X: 10, Y: 20, ScaleX: 2, ScaleY: 2,
            PivotX: 3, PivotY: 4))] };
        var child = new SpriteLayer { ParentId = root.Id, Keys = [new(0, new("arm", X: 5, Y: 1))] };
        var a = new SpriteAction { FrameCount = 1, Layers = [root, child] };
        var sample = SpriteTimelineAuthoringProject.Sample(a, 0);
        Assert.Equal(4, sample[0].Draw.Affine.TranslateX);
        Assert.Equal(12, sample[0].Draw.Affine.TranslateY);
        Assert.Equal(20, sample[1].Draw.Affine.TranslateX);
        Assert.Equal(22, sample[1].Draw.Affine.TranslateY);
        Assert.Equal(10, SpriteTimelineAuthoringProject.WorldTransform(a, root.Id, 0).TranslateX);
        root.Keys[0] = root.Keys[0] with { Pose = root.Keys[0].Pose with { DrawEnabled = false } };
        Assert.Equal(child.Id, Assert.Single(SpriteTimelineAuthoringProject.Sample(a, 0)).Id);
        root.Keys[0] = root.Keys[0] with { Pose = root.Keys[0].Pose with { Visible = false } };
        Assert.Empty(SpriteTimelineAuthoringProject.Sample(a, 0));
    }

    [Fact]
    public void RejectsDuplicateJsonMembersAndMissingSchema()
    {
        Assert.Throws<InvalidDataException>(() => SpriteTimelineAuthoringProject.Deserialize("{\"Schema\":\"WC4SpriteTimelineAuthoring/v1\",\"Schema\":\"WC4SpriteTimelineAuthoring/v1\",\"Actions\":[]}"));
        Assert.Throws<InvalidDataException>(() => SpriteTimelineAuthoringProject.Deserialize("{\"Actions\":[]}"));
    }
}

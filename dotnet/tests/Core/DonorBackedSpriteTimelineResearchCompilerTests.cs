// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Frozen;
using System.Collections.Immutable;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class DonorBackedSpriteTimelineResearchCompilerTests
{
    private static ResearchSpriteTimeline Plan()
    {
        var atlas = new TextureAtlas("synthetic.xml", "synthetic.png", "synthetic.png",
            ImmutableArray.Create(new AtlasFrame(0, "body.png", 0, 0, 12, 8, 0, 0,
                new Dictionary<string, string>().ToFrozenDictionary())));
        var draw = new ResearchSpriteDraw("body", Affine2D.Identity, PackedColour.White);
        return new(atlas, 32, 32, new ResearchSpriteAction[] {
            new("idle", 148, new IReadOnlyList<ResearchSpriteDraw>[] { new[] { draw }, new[] { draw } })
        });
    }

    [Fact]
    public void AcceptsNonM88A2TimelineWithArbitraryActionName() =>
        new DonorBackedSpriteTimelineResearchCompiler().ValidatePlan(Plan());

    [Fact]
    public void RejectsUnqualifiedDonor()
    {
        Assert.Throws<InvalidDataException>(() => new DonorBackedSpriteTimelineResearchCompiler()
            .CompileInMemory(RawBileRoundTripTests.CreateFixture(), Plan()));
    }

    [Theory]
    [InlineData("unknown-sprite")]
    [InlineData("bad-root")]
    [InlineData("collision")]
    [InlineData("bad-affine")]
    [InlineData("no-frames")]
    [InlineData("atlas-bounds")]
    [InlineData("no-actions")]
    [InlineData("nul-name")]
    public void RejectsUnsupportedPlans(string fault)
    {
        var plan = Plan();
        var action = plan.Actions[0];
        var draw = action.Frames[0][0];
        ResearchSpriteAction WithDraw(ResearchSpriteDraw value) =>
            action with { Frames = new IReadOnlyList<ResearchSpriteDraw>[] { new[] { value } } };
        plan = fault switch
        {
            "unknown-sprite" => plan with { Actions = new[] { WithDraw(draw with { Sprite = "absent" }) } },
            "bad-root" => plan with { Actions = new[] { action with { RootDonorIndex = 0 } } },
            "collision" => plan with { Actions = new[] { action with { Name = "body" } } },
            "bad-affine" => plan with { Actions = new[] { WithDraw(draw with { Affine = new(float.NaN, 0, 0, 1, 0, 0) }) } },
            "no-frames" => plan with { Actions = new[] { action with { Frames = Array.Empty<IReadOnlyList<ResearchSpriteDraw>>() } } },
            "atlas-bounds" => plan with { AtlasWidth = 4 },
            "no-actions" => plan with { Actions = Array.Empty<ResearchSpriteAction>() },
            "nul-name" => plan with { Actions = new[] { action with { Name = "bad\0name" } } },
            _ => throw new ArgumentException(nameof(fault))
        };
        Assert.Throws<InvalidDataException>(() => new DonorBackedSpriteTimelineResearchCompiler().ValidatePlan(plan));
    }
}

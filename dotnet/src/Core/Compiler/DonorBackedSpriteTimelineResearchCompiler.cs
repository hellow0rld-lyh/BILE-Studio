// SPDX-License-Identifier: GPL-3.0-only

using System.Security.Cryptography;
using System.Text;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

public sealed record ResearchSpriteDraw(string Sprite, Affine2D Affine, PackedColour Colour);
public sealed record ResearchSpriteAction(string Name, int RootDonorIndex, IReadOnlyList<IReadOnlyList<ResearchSpriteDraw>> Frames);
public sealed record ResearchSpriteTimeline(TextureAtlas Atlas, int AtlasWidth, int AtlasHeight, IReadOnlyList<ResearchSpriteAction> Actions);

/// <summary>
/// Experimental flat sprite timelines, restricted to the exact qualified v4 donor.
/// No production export, native compatibility or arbitrary opaque-field initialization is implied.
/// </summary>
public sealed class DonorBackedSpriteTimelineResearchCompiler
{
    public const string DonorSha256 = "4335d1f179b1274d23595dd0027cf995f279b88f52d0391c790228032ba8e3b2";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private const int MaxDraws = 1_000_000;

    public void ValidatePlan(ResearchSpriteTimeline plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Need(plan.AtlasWidth is > 0 and <= 16384 && plan.AtlasHeight is > 0 and <= 16384, "atlas dimensions");
        Need(plan.Atlas.Frames.Length is > 0 and <= 4096, "atlas count");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var frame in plan.Atlas.Frames)
        {
            Need(frame.Name.EndsWith(".png", StringComparison.Ordinal), "atlas extension");
            string name = frame.Name[..^4];
            CheckName(name);
            Need(names.Add(name), "duplicate sprite");
            Need(frame.X >= 0 && frame.Y >= 0 && frame.Width > 0 && frame.Height > 0 &&
                (long)frame.X + frame.Width <= plan.AtlasWidth && (long)frame.Y + frame.Height <= plan.AtlasHeight &&
                frame.ReferenceX == 0 && frame.ReferenceY == 0, "atlas bounds or unsupported pivot");
        }
        Need(plan.Actions.Count is > 0 and <= 256, "action count");
        long total = 0;
        foreach (var action in plan.Actions)
        {
            CheckName(action.Name);
            Need(names.Add(action.Name), "duplicate clip or sprite name: " + action.Name);
            Need(action.RootDonorIndex is 148 or 149 or 150 or 151, "unqualified root donor");
            Need(action.Frames.Count is > 0 and <= ushort.MaxValue, "frame count");
            foreach (var frame in action.Frames)
            {
                Need(frame.Count <= ushort.MaxValue, "draw count");
                total += Math.Max(1, frame.Count);
                Need(total <= MaxDraws, "draw budget");
                foreach (var draw in frame)
                {
                    Need(plan.Atlas.FramesByName.ContainsKey(draw.Sprite + ".png"), "unknown sprite");
                    var a = draw.Affine;
                    Need(new[] { a.A, a.B, a.C, a.D, a.TranslateX, a.TranslateY }
                        .All(x => float.IsFinite(x) && Math.Abs(x) <= 1_000_000), "invalid affine");
                }
            }
        }
    }

    public byte[] CompileInMemory(byte[] donorBytes, ResearchSpriteTimeline plan)
    {
        return CompileQualifiedProfile(SpriteDonorProfile.Extract(donorBytes), plan);
    }

    /// <summary>Accept only the exact, externally extracted qualified profile; no new opaque initialization.</summary>
    public byte[] CompileProfileInMemory(byte[] profileBytes, ResearchSpriteTimeline plan) =>
        CompileQualifiedProfile(SpriteDonorProfile.ReadQualified(profileBytes), plan);

    private byte[] CompileQualifiedProfile(SpriteDonorProfile donor, ResearchSpriteTimeline plan)
    {
        ValidatePlan(plan);
        var reader = new BileRawImageReader();
        var leaf = donor.Leaf;
        var nullElement = donor.NullElement;
        var visible = donor.VisibleElement;
        var elements = new List<BileStructuralElement> { nullElement };
        var refs = new List<BileStructuralChildReference>();
        var segments = new List<BileStructuralKeySegment>();
        var layers = new List<BileStructuralLayer>();
        var clips = new List<BileStructuralClip>();
        using var strings = new MemoryStream();
        uint AddName(string name)
        {
            uint offset = checked((uint)strings.Position);
            strings.Write(StrictUtf8.GetBytes(name));
            strings.WriteByte(0);
            return offset;
        }
        static uint FloatBits(float value) => BitConverter.SingleToUInt32Bits(value);
        var spriteIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sprite in plan.Atlas.Frames)
        {
            string name = sprite.Name[..^4];
            int index = clips.Count;
            spriteIndices.Add(name, index);
            refs.Add(new(0, -1));
            segments.Add(donor.Segment with { FrameMarker = 0, ChildCount = 1 });
            layers.Add(donor.Layer with { KeySegmentCount = 1 });
            clips.Add(leaf with { AtlasImageIndex = index, Name = name, StringOffset = AddName(name),
                Raw08 = FloatBits(-sprite.Width / 2f), Raw0C = FloatBits(-sprite.Height / 2f),
                FrameCount = 1, LayerCount = 1, TotalKeySegmentCount = 1, TotalChildReferenceCount = 1 });
        }
        foreach (var action in plan.Actions)
        {
            int start = refs.Count;
            int segmentStart = segments.Count;
            IReadOnlyList<ResearchSpriteDraw>? previous = null;
            for (int frame = 0; frame < action.Frames.Count; frame++)
            {
                var draws = action.Frames[frame];
                if (previous is not null && previous.SequenceEqual(draws))
                    continue;
                segments.Add(donor.Segment with { FrameMarker = checked((ushort)frame), ChildCount = checked((ushort)Math.Max(1, draws.Count)) });
                if (draws.Count == 0)
                    refs.Add(new(0, -1));
                foreach (var draw in draws)
                {
                    refs.Add(new(elements.Count, spriteIndices[draw.Sprite]));
                    elements.Add(visible with { LocalAffine = draw.Affine, Colour = draw.Colour });
                }
                previous = draws;
            }
            int count = segments.Count - segmentStart;
            layers.Add(donor.Layer with { KeySegmentCount = checked((uint)count) });
            clips.Add(donor.Roots[action.RootDonorIndex - 148] with { AtlasImageIndex = clips.Count,
                Name = action.Name, StringOffset = AddName(action.Name), FrameCount = action.Frames.Count,
                LayerCount = 1, TotalKeySegmentCount = count, TotalChildReferenceCount = refs.Count - start });
        }
        var model = new BileStructuralModel(donor.Version, donor.SectionOffset, donor.FramesPerSecondBits,
            donor.PrefixPadding, donor.SectionLayout, elements, refs, segments, layers, clips, strings.ToArray());
        var writer = new BileStructuredRebuilder();
        byte[] bytes = writer.Rebuild(model);
        var readback = reader.Read(bytes, "<research-output>");
        Need(bytes.AsSpan().SequenceEqual(writer.Rebuild(readback)), "round trip");
        foreach (var action in plan.Actions)
        {
            var player = new AnimationPlayer(readback.SemanticDocument, plan.Atlas, action.Name);
            foreach (var expected in action.Frames)
            {
                var sample = player.Sample(Affine2D.Identity, PackedColour.White);
                Need(sample.DrawCommands.Length == expected.Count && (expected.Count == 0
                    ? sample.Diagnostics.Length == 1 && sample.Diagnostics[0].Code == "NULL_CHILD_CLIP"
                    : sample.Diagnostics.IsEmpty), "draw count or diagnostics");
                for (int i = 0; i < expected.Count; i++)
                {
                    var e = expected[i];
                    var d = sample.DrawCommands[i];
                    var sprite = plan.Atlas.FramesByName[e.Sprite + ".png"];
                    Need(d.ClipName == e.Sprite && d.WorldAffine == e.Affine && d.Colour == e.Colour &&
                        d.LocalGeometry.Left == -sprite.Width / 2f && d.LocalGeometry.Top == -sprite.Height / 2f &&
                        d.LocalGeometry.Width == sprite.Width && d.LocalGeometry.Height == sprite.Height, "frame replay mismatch");
                }
                player.StepFrame();
            }
            Need(player.CurrentFrame == 0 && player.IsActive, "loop closure");
        }
        return bytes;
    }

    private static void CheckName(string name)
    {
        Need(!string.IsNullOrWhiteSpace(name) && name.IndexOf('\0') < 0 &&
            StrictUtf8.GetByteCount(name) <= 4096, "invalid UTF-8 name");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}

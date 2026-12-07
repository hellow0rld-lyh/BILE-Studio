// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Minimal record profile derived locally from the exact evidence-qualified donor.
/// The profile contains original-derived opaque fields and stays external to source control.
/// It cannot qualify another donor or infer any new native field semantics.</summary>
public sealed record SpriteDonorProfile(
    string Schema, string DonorSha256, int Version, ushort SectionOffset, uint FramesPerSecondBits,
    byte[] PrefixPadding, List<BileStructuralSectionLayout> SectionLayout,
    BileStructuralElement NullElement, BileStructuralElement VisibleElement,
    BileStructuralKeySegment Segment, BileStructuralLayer Layer,
    BileStructuralClip Leaf, BileStructuralClip[] Roots)
{
    public const string ProfileSchema = "WC4ExactDonorSpriteProfile/v1";
    public const string ProfileSha256 = "26904d18d9ca3a9c32e40626665ee3d25a5de9cad2bce806c4e7800adbeec7c9";

    private static void Need(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    public static SpriteDonorProfile Extract(byte[] donorBytes)
    {
        ArgumentNullException.ThrowIfNull(donorBytes);
        Need(SpriteTimelineResearchInput.Hash(donorBytes) == DonorBackedSpriteTimelineResearchCompiler.DonorSha256,
            "unqualified donor hash");
        var donor = BileStructuralModel.Import(new BileRawImageReader().Read(donorBytes, "<exact-donor>"));
        Need(donor.Version == 4 && donor.FramesPerSecond == 24, "donor version/fps");
        var leaf = donor.Clips[243];
        var nullElement = donor.Elements[0];
        var visible = donor.Elements[8045];
        Need(leaf.IsStaticImage && nullElement.LocalAffine == Affine2D.Identity &&
            nullElement.Colour == PackedColour.White && visible.InitialPhase == 0 && visible.PlaybackMode == 0, "donor profile");
        static BileStructuralClip Normalize(BileStructuralClip c) => c with
        {
            AtlasImageIndex = 0, StringOffset = 0, Name = "", FrameCount = 1,
            LayerCount = 1, TotalKeySegmentCount = 1, TotalChildReferenceCount = 1
        };
        return new(ProfileSchema, DonorBackedSpriteTimelineResearchCompiler.DonorSha256, donor.Version,
            donor.SectionOffset, donor.FramesPerSecondBits, donor.PrefixPadding, donor.SectionLayout,
            nullElement, visible with { LocalAffine = Affine2D.Identity, Colour = PackedColour.White },
            donor.KeySegments[0] with { FrameMarker = 0, ChildCount = 1 },
            donor.Layers[0] with { KeySegmentCount = 1 },
            Normalize(leaf) with { Raw08 = 0, Raw0C = 0 },
            Enumerable.Range(148, 4).Select(i => Normalize(donor.Clips[i])).ToArray());
    }

    public byte[] Serialize() => JsonSerializer.SerializeToUtf8Bytes(this);

    public static SpriteDonorProfile ReadQualified(byte[] bytes)
    {
        Need(SpriteTimelineResearchInput.Hash(bytes) == ProfileSha256, "unqualified donor profile hash");
        var p = JsonSerializer.Deserialize<SpriteDonorProfile>(bytes) ?? throw new InvalidDataException("Empty profile.");
        Need(p.Schema == ProfileSchema && p.DonorSha256 == DonorBackedSpriteTimelineResearchCompiler.DonorSha256 &&
            p.Version == 4 && p.Roots.Length == 4, "Invalid qualified profile.");
        Need(bytes.AsSpan().SequenceEqual(p.Serialize()), "Profile round trip.");
        return p;
    }
}

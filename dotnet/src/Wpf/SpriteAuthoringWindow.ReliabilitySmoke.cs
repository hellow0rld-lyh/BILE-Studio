// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;

namespace WC4.AnimationStudio.Editor;

public sealed partial class SpriteAuthoringWindow
{
    // Self-authored pixels and timeline; only the exact qualified donor profile
    // is an external read-only input. Does not promote the structural writer.
    internal static void RunReliabilitySmoke(string receiptPath, string donor)
    {
        Need(!File.Exists(receiptPath) && !Directory.Exists(receiptPath), "Choose a new receipt.");
        string root = Path.Combine(Path.GetTempPath(), "wc4-sprite-reliability-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        SpriteAuthoringWindow? w = null;
        object? receipt = null;
        try
        {
            string P(string name) => Path.Combine(root, name);
            byte[] originalDonor = File.ReadAllBytes(donor);
            Need(SpriteTimelineResearchInput.Hash(originalDonor) == SpriteDonorProfile.ProfileSha256,
                "Expected the qualified read-only profile.");
            string body = P("body.png");
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII=");
            File.WriteAllBytes(body, png);
            string path = SpriteAtlasAuthoring.CreateOrRepack(null, [body], false, P("atlas-project"));
            var p = SpriteAuthoringService.Open(path);
            var action = p.Actions[0];
            action.Name = "idle_test";
            action.FrameCount = 4;
            var layer = SpriteEditCommands.AddLayer(action, "body", 0);
            layer.Keys[0] = new(0, new("body", X: 8, Y: 4), true);
            layer.Keys.Add(new(3, new("body", X: 20, Y: 4)));
            string saved = P("authored.wc4anim.json");
            SpriteAuthoringService.Save(p, saved);
            var reopened = SpriteAuthoringService.Open(saved);
            var plan = SpriteAuthoringService.Plan(reopened);
            string output = P("result.bin"), duplicate = P("duplicate.bin");
            string hash = SpriteAuthoringService.ExportBile(reopened, donor, output);
            Need(hash == SpriteAuthoringService.ExportBile(reopened, donor, duplicate), "BIN export is nondeterministic.");
            byte[] bytes = File.ReadAllBytes(output);
            Need(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(duplicate)), "BIN bytes differ.");
            var doc = new BileRawImageReader().Read(bytes, output).SemanticDocument;
            var (atlas, _, _) = SpriteAuthoringService.ReadVerifiedAtlas(reopened);
            var imported = SpriteAuthoringService.ReadBileActions(doc, atlas, [action.Name]);
            Need(imported.Count == 1 && imported[0].Frames.Count == 4, "BIN reopen frames.");
            for (int i = 0; i < 4; i++)
                Need(imported[0].Frames[i].SequenceEqual(plan.Actions[0].Frames[i]), "BIN reopen draw mismatch.");
            w = new SpriteAuthoringWindow { ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000, Width = 1280, Height = 800 };
            // Preview the recovered BIN draw stream, not just the authored project.
            var importedProject = SpriteTimelineAuthoringProject.Deserialize(reopened.Serialize());
            importedProject.Actions = SpriteTimelineAuthoringProject.FromResearchPlan(plan with { Actions = imported });
            w.LoadAtlas(importedProject, true); w.Activate(importedProject);
            w.Show(); w.UpdateLayout(); w.SetFrame(2);
            w._selected = null; w._zoom = 8; w.Render(); w.UpdateLayout();
            var shot = new RenderTargetBitmap((int)w._preview.ActualWidth, (int)w._preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            shot.Render(w._preview);
            byte[] pixels = new byte[shot.PixelWidth * shot.PixelHeight * 4];
            shot.CopyPixels(pixels, shot.PixelWidth * 4, 0);
            int red = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 2] > 200 && pixels[i + 1] < 30 && pixels[i] < 30) red++;
            Need(red > 0, "Authored pixels not visible in WPF preview.");
            var oldTexture = w._texture;
            var bad = SpriteTimelineAuthoringProject.Deserialize(reopened.Serialize());
            bad.AtlasPng = P("truncated.png");
            File.WriteAllBytes(bad.AtlasPng, png[..43]);
            bool rejected = false;
            try { w.LoadAtlas(bad, false); } catch (InvalidDataException) { rejected = true; }
            Need(rejected && ReferenceEquals(oldTexture, w._texture) && ReferenceEquals(importedProject, w._project),
                "Rejected resource replaced active preview.");
            w.StartPreview();
            w.LoadAtlas(importedProject, true);
            Need(!w._timer.IsEnabled && w._bitmaps.Count == 0 && w._bitmapCacheBytes == 0, "Atlas replacement did not clear preview cache.");
            w.Refresh();
            string bundle = P("result.zip");
            string bundleHash = SpriteAuthoringService.ExportBundle(reopened, donor, bundle);
            Need(SpriteAuthoringService.VerifyBundle(bundle).Contains("\"integrity\":\"Passed\""), "Bundle integrity failed.");
            Need(originalDonor.AsSpan().SequenceEqual(File.ReadAllBytes(donor)) && png.AsSpan().SequenceEqual(File.ReadAllBytes(body)),
                "Source changed.");
            Need(!Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Any(), "Temporary output retained.");
            w._savedJson = w._project.Serialize(); w.Close();
            Need(w._closed && !w._timer.IsEnabled && w._texture is null && w._atlas is null &&
                w._bitmaps.Count == 0 && w._bitmapCacheBytes == 0 && w._preview.Children.Count == 0 &&
                w._atlasChoices.Length == 0, "Close retained preview resources.");
            receipt = new { schema = "WC4SpriteReliabilitySmoke/v1", status = "PASS",
                profileSha256 = SpriteTimelineResearchInput.Hash(originalDonor), binSha256 = hash,
                bundleSha256 = bundleHash, frames = 4, verifiedDraws = imported[0].Frames.Sum(f => f.Count),
                redPreviewPixels = red, reopenedProject = true, reopenedBin = true, deterministicBin = true,
                invalidAtlasPreservedActivePreview = true, atlasReplacementClearedCache = true,
                closedPreviewResources = true, sourcePreserved = true, temporaryOutputs = 0,
                desktopManual = "NotRun", nativeGame = "NotRun", productionTemplateFreeExport = "NoGo" };
        }
        finally
        {
            if (w is not null && !w._closed) { w._savedJson = w._project.Serialize(); w.Close(); }
            Directory.Delete(root, recursive: true);
        }
        WriteNew(receiptPath, JsonSerializer.SerializeToUtf8Bytes(receipt,
            new JsonSerializerOptions { WriteIndented = true }));
    }
}

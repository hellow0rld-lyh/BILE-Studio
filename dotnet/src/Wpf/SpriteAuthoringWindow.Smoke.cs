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
    // Explicit opt-in automated WPF smoke. It writes only a new caller-chosen receipt
    // and its own temporary directory; no external asset is overwritten.
    internal static void RunAuthoringSmoke(string receiptPath, string donor, string candidate, string atlasXml, string atlasPng)
    {
        Need(!File.Exists(receiptPath), "Smoke receipt must be a new path.");
        string scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wc4-sprite-ui-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var externalPaths = new[] { donor, candidate, atlasXml, atlasPng };
        var hashes = externalPaths.Select(p => SpriteTimelineResearchInput.Hash(File.ReadAllBytes(p))).ToArray();
        var w = new SpriteAuthoringWindow { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000, Width = 1280, Height = 800 };
        try
        {
            static void Fixture(string path, int width, int height, byte r, byte g, byte b)
            {
                byte[] bytes = new byte[width * height * 4];
                for (int i = 0; i < bytes.Length; i += 4)
                { bytes[i] = b; bytes[i + 1] = g; bytes[i + 2] = r; bytes[i + 3] = 255; }
                var src = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(src));
                using var stream = new FileStream(path, FileMode.CreateNew); enc.Save(stream);
            }
            string P(string name) => System.IO.Path.Combine(scratch, name);
            string body = P("body.png"), arm = P("arm.png");
            Fixture(body, 24, 16, 240, 20, 10); Fixture(arm, 10, 8, 10, 220, 40);
            string sheet = P("atlas.png"), xml = P("atlas.xml");
            SpriteAtlasPacker.Pack([body, arm], sheet, xml);
            var p = new SpriteTimelineAuthoringProject { AtlasXml = xml, AtlasPng = sheet,
                Actions = [new() { Name = "idle_test", FrameCount = 8 }] };
            w.LoadAtlas(p, false); w.Activate(p);
            w.Show(); w.UpdateLayout();
            Need(w._preview.ActualWidth > 0 && w._preview.ActualHeight > 0, "WPF viewport has no layout.");
            w._sprites.SelectedValue = "body"; w.AddLayer();
            var bodyId = w.Layer!.Id;
            w._values[0].Text = "10"; w._values[1].Text = "12"; w._linear.IsChecked = true; w.SetKey();
            w.SetFrame(4); w._values[0].Text = "30"; w._values[1].Text = "12"; w.SetKey();
            w.SetFrame(2);
            Need(SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2)!.X == 20, "UI interpolation failed.");
            w._sprites.SelectedValue = "arm"; w.AddLayer();
            var armId = w.Layer!.Id;
            w._parent.SelectedItem = w._parent.Items.Cast<ParentItem>().Single(x => x.Id == bodyId); w.ApplyLayer();
            w._values[0].Text = "5"; w._values[1].Text = "0"; w.SetKey();
            var sample = SpriteTimelineAuthoringProject.Sample(w.Action!, 2);
            Need(sample.Count == 2 && sample[1].Draw.Affine.TranslateX == 25, "UI parent transform failed.");
            w.MoveLayer(-1);
            Need(w.Action!.Layers[0].Id == armId, "UI reorder failed.");
            w.Undo(); Need(w.Action!.Layers[1].Id == armId, "UI undo failed.");
            w.Redo(); Need(w.Action!.Layers[0].Id == armId, "UI redo failed.");
            w.MoveLayer(1);
            w.CopyPose(); w.SetFrame(3); w.PastePose(); w.MoveKey(1);
            Need(w.Layer!.Keys.Any(k => k.Frame == 4), "UI key move failed.");
            w.DeleteKey(); Need(!w.Layer!.Keys.Any(k => k.Frame == 4), "UI key delete failed.");
            w.ChangeFrameCount(true); Need(w.Action!.FrameCount == 9, "UI insert frame failed.");
            w.ChangeFrameCount(false); Need(w.Action!.FrameCount == 8, "UI delete frame failed.");
            w.DuplicateLayer(); Need(w.Action!.Layers.Count == 3, "UI layer clone failed."); w.DeleteLayer();
            w.DuplicateAction(); Need(w._project.Actions.Count == 2, "UI action clone failed."); w.DeleteAction();
            w._selected = bodyId; w.SetFrame(2); w.Refresh();
            // Exercise the direct canvas transformation logic with a synthetic drag delta.
            w._drag = true; w._dragChanged = false; w._dragPose = SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2);
            w._dragSnapshot = w._project.Serialize(); w._dragParent = Affine2D.Identity; w._dragMode = 0;
            SpriteTimelineAuthoringProject.SetKey(w.Layer!, new(2, w._dragPose! with { X = 21 }));
            w._dragChanged = true; w.FinishDrag(); w.Undo();
            Need(SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2)!.X == 20, "Canvas transaction undo failed.");
            // Drive the same delta path used by WPF mouse movement and verify the real undo history.
            w._drag = true; w._dragChanged = false; w._dragPose = SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2);
            w._dragSnapshot = w._project.Serialize(); w._dragParent = Affine2D.Identity; w._dragMode = 1; w._dragVector = (10, 0);
            var originalAffine = w._dragPose!.ToAffine();
            w.ApplyDragDelta(-10, 10); w.FinishDrag();
            var rotated = SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2)!.ToAffine();
            Need(Math.Abs(rotated.A + originalAffine.B) < .0001 && Math.Abs(rotated.B - originalAffine.A) < .0001, "Shared WPF rotate failed.");
            w.Undo();
            w._drag = true; w._dragChanged = false; w._dragPose = SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2);
            w._dragSnapshot = w._project.Serialize(); w._dragMode = 2; w._dragVector = (10, 0);
            w.ApplyDragDelta(10, 0); w.FinishDrag();
            var scaled = SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2)!.ToAffine();
            Need(Math.Abs(scaled.A - 2 * originalAffine.A) < .0001, "Shared WPF scale failed.");
            w.Undo();
            Need(SpriteTimelineAuthoringProject.PoseAt(w.Layer!, 2)!.ToAffine() == originalAffine, "Shared WPF transform undo failed.");
            w.SetFrame(2); w.UpdateLayout();
            var shot = new RenderTargetBitmap((int)w._preview.ActualWidth, (int)w._preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            shot.Render(w._preview);
            int stride = shot.PixelWidth * 4; var pixels = new byte[stride * shot.PixelHeight]; shot.CopyPixels(pixels, stride, 0);
            int red = 0, green = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            { if (pixels[i + 2] > 180 && pixels[i + 1] < 80) red++; if (pixels[i + 1] > 150 && pixels[i + 2] < 80) green++; }
            Need(red > 0 && green > 0, "Actual atlas pixel preview failed.");
            var clipLayer = w.Layer!;
            int sourceKey = clipLayer.Keys[0].Frame;
            int free = Enumerable.Range(0, w.Action!.FrameCount).FirstOrDefault(f => !clipLayer.Keys.Any(k => k.Frame == f), -1);
            Need(free >= 0, "Clipboard fixture has no free frame.");
            w._selectedKeys.Add((clipLayer.Id, sourceKey)); w.CopySelectedKeys(); w.SetFrame(free); w.PasteSelectedKeys();
            Need(w.Layer!.Keys.Any(k => k.Frame == free && k.Pose == clipLayer.Keys.Single(k => k.Frame == sourceKey).Pose), "Clipboard paste failed.");
            w._selectedKeys.Add((clipLayer.Id, free)); w.DeleteSelectedKeys();
            Need(!w.Layer!.Keys.Any(k => k.Frame == free), "Clipboard delete failed.");
            w.Undo(); Need(w.Layer!.Keys.Any(k => k.Frame == free), "Clipboard undo failed.");
            w.Undo(); Need(!w.Layer!.Keys.Any(k => k.Frame == free), "Clipboard paste undo failed.");
            w.SetPreviewRange(1, 2); w.SetFrame(0); w._loop.IsChecked = false;
            w.StartPreview(); Need(w._frame == 1 && w._timer.IsEnabled, "Preview range start failed.");
            w.AdvancePreview(); Need(w._frame == 2, "Preview range step failed.");
            w.AdvancePreview(); Need(!w._timer.IsEnabled && w._frame == 2, "Preview stop failed.");
            w._loop.IsChecked = true; w.StartPreview(); w.AdvancePreview();
            Need(w._frame == 1, "Preview loop failed."); w.Stop();
            w._previewSpeed.SelectedItem = 48; Need(Math.Abs(w._timer.Interval.TotalMilliseconds - 1000d/48) < .1, "Preview speed failed.");
            w._previewSpeed.SelectedItem = 24;
            w._onion.IsChecked = true; w._ghostDepth.SelectedItem = 2; w.SetFrame(2);
            Need(w._preview.Children.OfType<System.Windows.Controls.Image>().Any(image => !image.IsHitTestVisible), "Onion ghost missing.");
            w._onion.IsChecked = false; w.SetPreviewRange(0, w.Action!.FrameCount - 1);
            // Extend an existing atlas in a new target without changing stable layer identities.
            string tip = P("tip.png"); Fixture(tip, 6, 6, 40, 50, 200);
            string extendedPng = P("extended.png"), extendedXml = P("extended.xml");
            string oldPngHash = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(sheet));
            SpriteAtlasPacker.Pack([tip], extendedPng, extendedXml,
                w._atlasChoices.ToDictionary(x => x.Name, x => x.Preview, StringComparer.Ordinal));
            var extension = SpriteTimelineAuthoringProject.Deserialize(w._project.Serialize());
            extension.AtlasPng = extendedPng; extension.AtlasXml = extendedXml;
            w.LoadAtlas(extension, false); w._project = extension; w.Refresh();
            Need(w._atlas!.Frames.Length == 3 && w.Action!.Layers.Any(l => l.Id == bodyId) &&
                SpriteTimelineResearchInput.Hash(File.ReadAllBytes(sheet)) == oldPngHash, "Atlas extension lost identity or modified source.");
            sheet = extendedPng; xml = extendedXml;
            string projectPath = P("project.wc4anim.json");
            w.SaveProjectTo(projectPath, true);
            var saved = SpriteTimelineAuthoringProject.Deserialize(File.ReadAllText(projectPath));
            Need(saved.Serialize() == w._project.Serialize(), "UI save round trip failed.");
            w.SaveProjectTo(projectPath, false);
            var plan = w.Plan(); string planPath = P("plan.json"); w.ExportPlanTo(plan, planPath);
            var parsed = SpriteTimelineResearchInput.ReadPlan(File.ReadAllBytes(planPath), File.ReadAllBytes(xml),
                File.ReadAllBytes(sheet), System.IO.Path.GetFileName(sheet));
            Need(parsed.Actions.Count == plan.Actions.Count && parsed.Actions[0].Frames.Count == 8, "UI JSON export failed.");
            string output = P("result.bin"); string outHash = w.ExportBileTo(plan, donor, output);
            Need(SpriteTimelineResearchInput.Hash(File.ReadAllBytes(output)) == outHash, "UI binary export failed.");
            bool refused = false;
            try { w.ExportBileTo(plan, donor, output); } catch (InvalidDataException) { refused = true; }
            Need(refused, "UI binary overwrite accepted.");
            string bundleA = P("a.zip"), bundleB = P("b.zip");
            string bundleHash = w.ExportBundleTo(plan, donor, bundleA);
            Need(bundleHash == w.ExportBundleTo(plan, donor, bundleB), "Resource ZIP nondeterministic.");
            Need(SpriteAuthoringService.VerifyBundle(bundleA).Contains("\"integrity\":\"Passed\""), "Resource bundle integrity failed.");


            // Real M88A2: load exact restored art, flatten all six action draw streams
            // into editable layers, serialize/reopen and reproduce every draw exactly.
            var real = new SpriteTimelineAuthoringProject { AtlasXml = atlasXml, AtlasPng = atlasPng, Actions = [new()] };
            w.LoadAtlas(real, false);
            var original = new BileRawImageReader().Read(File.ReadAllBytes(candidate), candidate).SemanticDocument;
            var names = new[] { "standby", "move", "attack", "ready", "recover", "die" }.Select(x => "m88a2_" + x);
            var expected = ReadBileActions(original, w._atlas!, names);
            real.Actions = SpriteTimelineAuthoringProject.FromResearchPlan(new(w._atlas!, w._width, w._height, expected));
            w.Activate(real);
            string realPath = P("m88a2.wc4anim.json");
            w.SaveProjectTo(realPath, true);
            var restored = SpriteTimelineAuthoringProject.Deserialize(File.ReadAllText(realPath));
            w.LoadAtlas(restored, true); w.Activate(restored, realPath, SpriteTimelineResearchInput.Hash(File.ReadAllBytes(realPath)));
            var replay = w.Plan();
            string portable = P("m88a2.wc4anim.zip"), secondPortable = P("m88a2-copy.wc4anim.zip");
            string portableHash = w.PackProjectTo(portable);
            Need(portableHash == w.PackProjectTo(secondPortable), "Portable archive nondeterministic.");
            w.UnpackProjectFrom(portable, P("moved"));
            Need(System.IO.Path.GetFullPath(w._project.AtlasPng) == System.IO.Path.GetFullPath(P("moved/" +
                System.IO.Path.GetFileName(atlasPng))), "Portable atlas did not relocate.");
            var movedPlan = w.Plan();
            Need(SpriteAuthoringService.PlanJson(restored, replay).AsSpan().SequenceEqual(
                SpriteAuthoringService.PlanJson(w._project, movedPlan)), "Portable project changed draw plan.");
            replay = movedPlan;
            int frames = 0, draws = 0;
            for (int a = 0; a < expected.Count; a++)
                for (int f = 0; f < expected[a].Frames.Count; f++)
                {
                    Need(expected[a].Frames[f].SequenceEqual(replay.Actions[a].Frames[f]), "M88A2 authoring draw mismatch.");
                    frames++; draws += expected[a].Frames[f].Count;
                }
            Need(frames == 194 && draws == 4001, "Unexpected M88A2 draw counts.");
            w._action = 2; w._frame = 11; w.Refresh(); w.UpdateLayout();
            var realShot = new RenderTargetBitmap((int)w._preview.ActualWidth, (int)w._preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            realShot.Render(w._preview);
            int realStride = realShot.PixelWidth * 4; var realPixels = new byte[realStride * realShot.PixelHeight]; realShot.CopyPixels(realPixels, realStride, 0);
            Need(w._preview.Children.OfType<System.Windows.Controls.Image>().Any(), "M88A2 preview missing actual images.");
            var compiler = new DonorBackedSpriteTimelineResearchCompiler();
            var donorBytes = File.ReadAllBytes(donor);
            byte[] Compile() => SpriteTimelineResearchInput.Hash(donorBytes) == SpriteDonorProfile.ProfileSha256
                ? compiler.CompileProfileInMemory(donorBytes, replay) : compiler.CompileInMemory(donorBytes, replay);
            byte[] realBinary = Compile();
            Need(realBinary.AsSpan().SequenceEqual(Compile()), "M88A2 authoring export nondeterministic.");
            // Qualify the new shared-core atlas route against the real editable project.
            string extra = P("shared_core_extra.png");
            Fixture(extra, 7, 5, 55, 140, 230);
            string repackedPath = SpriteAtlasAuthoring.CreateOrRepack(w._project, [extra], false, P("shared-repacked"));
            var repacked = SpriteAuthoringService.Open(repackedPath);
            var oldFrames = w._atlas!.Frames.Length;
            w.LoadAtlas(repacked, true); w.Activate(repacked, repackedPath, SpriteTimelineResearchInput.Hash(File.ReadAllBytes(repackedPath)));
            var repackedPlan = w.Plan();
            Need(w._atlas!.Frames.Length == oldFrames + 1, "Shared atlas extension count mismatch.");
            for (int a = 0; a < expected.Count; a++)
                for (int f = 0; f < expected[a].Frames.Count; f++)
                    Need(expected[a].Frames[f].SequenceEqual(repackedPlan.Actions[a].Frames[f]), "Shared atlas changed M88A2 draws.");
            w._action = 2; w._frame = 11; w.Refresh(); w.UpdateLayout();
            Need(w._preview.Children.OfType<System.Windows.Controls.Image>().Any(), "Shared atlas preview missing images.");
            Need(hashes.SequenceEqual(externalPaths.Select(x => SpriteTimelineResearchInput.Hash(File.ReadAllBytes(x)))), "External source mutated.");
            var receipt = new { Schema = "SpriteAuthoringWpfSmoke/v1", Result = "Passed", ActualWpfLayout = true,
                SyntheticPreviewRedPixels = red, SyntheticPreviewGreenPixels = green, SyntheticExportSha256 = outHash,
                ProjectSaveReopen = true, ParentKeyInterpolation = true, UndoRedo = true, OverwriteRefused = true,
                AtlasExtended = true, KeyClipboardDeleteUndo = true, PreviewRangeLoopSpeedOnion = true, SharedCoreCanvasRotateScaleUndo = true, SharedCoreAtlasExtended = true, SharedCoreRealDrawsPreserved = true, ResourceBundleIntegrity = true, ResourceBundleSha256 = bundleHash, PortableProjectRelocated = true, PortableProjectSha256 = portableHash,
                RealM88A2Actions = expected.Count, RealFrames = frames, RealDraws = draws,
                RealWpfPreviewSha256 = SpriteTimelineResearchInput.Hash(realPixels), RealRecompiledSha256 = SpriteTimelineResearchInput.Hash(realBinary),
                ExternalSourcesPreserved = true, ManualDesktopAcceptance = "NotRun", NativeGame = "NotRun" };
            WriteNew(receiptPath, JsonSerializer.SerializeToUtf8Bytes(receipt, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            w._savedJson = w._project.Serialize(); w.Close();
            Directory.Delete(scratch, recursive: true);
        }
    }


    // Synthetic-only WPF identity smoke: no donor, APK, SO, or device input.
    // It drives the same editor commands used by the visible authoring window.
    internal static void RunIdentitySmoke(string receiptPath)
    {
        Need(!File.Exists(receiptPath), "Identity smoke receipt must be a new path.");
        string scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "wc4-sprite-identity-wpf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var w = new SpriteAuthoringWindow { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
            Width = 1280, Height = 800 };
        try
        {
            static void Fixture(string path, byte r, byte g, byte b)
            {
                const int width = 16, height = 16;
                byte[] bytes = new byte[width * height * 4];
                for (int i = 0; i < bytes.Length; i += 4)
                { bytes[i] = b; bytes[i + 1] = g; bytes[i + 2] = r; bytes[i + 3] = 255; }
                var src = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(src));
                using var stream = new FileStream(path, FileMode.CreateNew); enc.Save(stream);
            }
            string P(string name) => System.IO.Path.Combine(scratch, name);
            string[] images = new[] { "body.png", "arm.png", "spark.png", "temporary.png" }
                .Select(P).ToArray();
            Fixture(images[0], 240, 20, 10); Fixture(images[1], 10, 220, 40);
            Fixture(images[2], 40, 60, 240); Fixture(images[3], 220, 180, 20);
            string sheet = P("atlas.png"), xml = P("atlas.xml");
            SpriteAtlasPacker.Pack(images, sheet, xml);
            var project = new SpriteTimelineAuthoringProject
            {
                AtlasXml = xml, AtlasPng = sheet,
                Actions = [new() { Name = "identity_test", FrameCount = 6 }]
            };
            w.LoadAtlas(project, false); w.Activate(project);
            w.Show(); w.UpdateLayout();
            Need(w._preview.ActualWidth > 0 && w._preview.ActualHeight > 0,
                "Identity WPF viewport has no layout.");

            w._sprites.SelectedValue = "body"; w.SetFrame(0); w.AddLayer();
            Guid bodyId = w.Layer!.Id, actionId = w.Action!.Id;
            w._values[0].Text = "10"; w._values[1].Text = "20"; w._linear.IsChecked = true; w.SetKey();
            Guid bodyKey0 = w.Layer.Keys.Single(k => k.Frame == 0).Id;
            w.SetFrame(3); w._values[0].Text = "16"; w._values[1].Text = "26"; w.SetKey();
            Guid bodyKey3 = w.Layer.Keys.Single(k => k.Frame == 3).Id;

            w._sprites.SelectedValue = "arm"; w.SetFrame(0); w.AddLayer();
            Guid armId = w.Layer!.Id;
            w._parent.SelectedItem = w._parent.Items.Cast<ParentItem>().Single(x => x.Id == bodyId);
            w.ApplyLayer();
            w._values[0].Text = "3"; w._values[1].Text = "4"; w.SetKey();
            Guid armKey0 = w.Layer.Keys.Single(k => k.Frame == 0).Id;
            w.SetFrame(4); w._values[0].Text = "8"; w._values[1].Text = "9"; w.SetKey();
            Guid armKey4 = w.Layer.Keys.Single(k => k.Frame == 4).Id;

            w._sprites.SelectedValue = "temporary"; w.SetFrame(1); w.AddLayer();
            Guid temporaryId = w.Layer!.Id;
            w._selected = bodyId; w.Refresh(); w.SetFrame(0);
            w._values[0].Text = "12"; w._values[1].Text = "23"; w.SetKey();
            Need(w.Layer!.Keys.Single(k => k.Frame == 0).Id == bodyKey0,
                "WPF pose edit replaced the existing key identity.");

            w.SetFrame(3); w.MoveKey(1);
            Need(w.Layer!.Keys.Single(k => k.Frame == 4).Id == bodyKey3,
                "WPF timeline move changed the key identity.");
            w.SetFrame(2); w._values[0].Text = "22"; w._values[1].Text = "32"; w.SetKey();
            Guid addedBodyKey = w.Layer!.Keys.Single(k => k.Frame == 2).Id;
            w._values[0].Text = "24"; w._values[1].Text = "34"; w.SetKey();
            Need(w.Layer!.Keys.Single(k => k.Frame == 2).Id == addedBodyKey,
                "WPF same-frame edit changed the newly created key identity.");

            w._selected = armId; w.Refresh(); w.SetFrame(0); w.DeleteKey();
            Need(!w.Layer!.Keys.Any(k => k.Id == armKey0) &&
                w.Layer.Keys.Single(k => k.Frame == 4).Id == armKey4,
                "WPF key deletion changed a retained key identity.");
            w._selected = temporaryId; w.Refresh(); w.DeleteLayer();
            Need(!w.Action!.Layers.Any(l => l.Id == temporaryId), "WPF layer deletion failed.");
            w._sprites.SelectedValue = "spark"; w.SetFrame(2); w.AddLayer();
            Guid sparkId = w.Layer!.Id, sparkKey = w.Layer.Keys.Single().Id;
            w._selected = armId; w.Refresh(); w.MoveLayer(-1);
            w._name.Text = "identity_test_edited"; w.ApplyAction();

            string projectPath = P("identity.wc4anim.json");
            w.SaveProjectTo(projectPath, true);
            var saved = SpriteAuthoringService.Open(projectPath);
            var savedAction = saved.Actions.Single();
            var savedBody = savedAction.Layers.Single(l => l.Id == bodyId);
            var savedArm = savedAction.Layers.Single(l => l.Id == armId);
            var savedSpark = savedAction.Layers.Single(l => l.Id == sparkId);
            Need(savedAction.Id == actionId && savedBody.Keys.Single(k => k.Frame == 0).Id == bodyKey0 &&
                savedBody.Keys.Single(k => k.Frame == 2).Id == addedBodyKey &&
                savedBody.Keys.Single(k => k.Frame == 4).Id == bodyKey3 &&
                !savedArm.Keys.Any(k => k.Id == armKey0) && savedArm.Keys.Single().Id == armKey4 &&
                savedSpark.Keys.Single().Id == sparkKey &&
                !savedAction.Layers.Any(l => l.Id == temporaryId),
                "WPF save/reopen changed stable action/layer/key identities.");

            string projectHash = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(projectPath));
            w.LoadAtlas(saved, true); w.Activate(saved, projectPath, projectHash);
            var plan = w.Plan();
            string planPath = P("identity-plan.json"); w.ExportPlanTo(plan, planPath);
            var reopenedPlan = SpriteTimelineResearchInput.ReadPlan(File.ReadAllBytes(planPath),
                File.ReadAllBytes(xml), File.ReadAllBytes(sheet), System.IO.Path.GetFileName(sheet));
            Need(reopenedPlan.Actions.Count == 1 && reopenedPlan.Actions[0].Name == "identity_test_edited" &&
                reopenedPlan.Actions[0].Frames.Count == 6 &&
                reopenedPlan.Actions[0].Frames[4].Count == 3,
                "WPF re-exported plan does not match the reopened edited project.");

            w.SetFrame(4); w.UpdateLayout();
            var shot = new RenderTargetBitmap((int)w._preview.ActualWidth, (int)w._preview.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            shot.Render(w._preview);
            int stride = shot.PixelWidth * 4; byte[] pixels = new byte[stride * shot.PixelHeight];
            shot.CopyPixels(pixels, stride, 0);
            int red = 0, green = 0, blue = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 2] > 180 && pixels[i + 1] < 80) red++;
                if (pixels[i + 1] > 150 && pixels[i + 2] < 80) green++;
                if (pixels[i] > 150 && pixels[i + 2] < 80) blue++;
            }
            Need(red > 0 && green > 0 && blue > 0, "WPF preview did not render the three expected authored sprites.");
            var sample = JsonDocument.Parse(SpriteAuthoringService.SampleJson(saved, savedAction.Name, 4));
            Need(sample.RootElement.GetProperty("draws").GetArrayLength() == 3,
                "Reopened project sample does not contain all expected draws.");
            WriteNew(receiptPath, JsonSerializer.SerializeToUtf8Bytes(new
            {
                Schema = "SpriteAuthoringIdentityWpfSmoke/v1",
                Result = "Passed",
                ActionId = actionId,
                BodyLayerId = bodyId,
                ArmLayerId = armId,
                SparkLayerId = sparkId,
                TemporaryLayerDeleted = true,
                BodyKeyIds = new[] { bodyKey0, addedBodyKey, bodyKey3 },
                ArmRetainedKeyId = armKey4,
                LayerReorderPreservedIdentity = true,
                SaveReopen = true,
                PlanExportReopen = true,
                PreviewDraws = 3,
                PreviewRedPixels = red,
                PreviewGreenPixels = green,
                PreviewBluePixels = blue,
                ProjectSha256 = projectHash,
                PlanSha256 = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(planPath)),
                ManualDesktopAcceptance = "NotRun",
                NativeGame = "NotRun"
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            w._savedJson = w._project.Serialize();
            w.Close();
            Directory.Delete(scratch, recursive: true);
        }
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WC4.AnimationStudio.Compiler;

namespace WC4.AnimationStudio.Editor;

public sealed partial class SpriteAuthoringWindow
{
    // Synthetic-only desktop smoke. No donor, native code, device or BIN writer.
    internal static void RunBindingReviewSmoke(string receiptPath)
    {
        Need(!File.Exists(receiptPath), "Receipt must be new.");
        string scratch = Path.Combine(Path.GetTempPath(), "wc4-binding-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var w = new SpriteAuthoringWindow { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
            Width = 1280, Height = 800 };
        OpaqueBindingReviewWindow? dialog = null;
        try
        {
            string P(string name) => Path.Combine(scratch, name);
            static void Fixture(string path, byte r, byte g, byte b)
            {
                const int size = 16;
                var pixels = new byte[size * size * 4];
                for (int i = 0; i < pixels.Length; i += 4)
                { pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = 255; }
                var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(image));
                using var stream = new FileStream(path, FileMode.CreateNew); enc.Save(stream);
            }
            string bodyPng = P("body.png"), armPng = P("arm.png"), sheet = P("atlas.png"), xml = P("atlas.xml");
            Fixture(bodyPng, 240, 20, 10); Fixture(armPng, 10, 220, 40);
            SpriteAtlasPacker.Pack([bodyPng, armPng], sheet, xml);
            var assets = new[] { bodyPng, armPng, sheet, xml };
            var assetHashes = assets.Select(p => SpriteTimelineResearchInput.Hash(File.ReadAllBytes(p))).ToArray();
            var body = new SpriteLayer { Name = "Body", Keys = [new(0, new("body", X: -10)),
                new(2, new("body", X: -12))] };
            var arm = new SpriteLayer { Name = "Arm", Keys = [new(1, new("arm", X: 10))] };
            var project = new SpriteTimelineAuthoringProject { AtlasXml = xml, AtlasPng = sheet,
                Actions = [new() { Name = "march", FrameCount = 3, Layers = [body, arm] },
                    new() { Name = "idle", FrameCount = 1, Layers = [new() { Name = "Body", Keys = [new(0, new("body"))] }] }] };
            w.LoadAtlas(project, false); w.Activate(project); w.Show(); w.UpdateLayout();
            string beforeProject = P("before.wc4anim.json");
            w.SaveProjectTo(beforeProject, true);
            byte[] originalProject = File.ReadAllBytes(beforeProject);
            string previousLedger = P("before.wc4raw.json");
            string partialLedger = P("partial.wc4raw.json");
            string finalLedger = P("after.wc4raw.json");
            string badLedger = P("duplicate.wc4raw.json");

            void OpenReview()
            {
                dialog = w.CreateOpaqueBindingReview();
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Left = -16000; dialog.Top = -16000; dialog.ShowInTaskbar = false;
                dialog.Show(); dialog.UpdateLayout();
                Need(dialog.ActualWidth > 0 && dialog.ActualHeight > 0, "Review window has no layout.");
            }
            void CloseReview() { dialog!.CloseForSmoke(); dialog = null; }
            static string[] ExplicitFixtureWords(int n, int serial) =>
                Enumerable.Range(0, n).Select(i => (0xA1000000u + checked((uint)(serial * 16 + i))).ToString("X8")).ToArray();

            OpenReview();
            var initialRows = dialog!.Rows.ToArray();
            Need(initialRows.Length == 11 && initialRows.All(r => r.State == "缺失") && !dialog.Complete,
                "New review must start without guessed defaults.");
            var first = initialRows[0];
            dialog.SelectForSmoke(first.Identity);
            dialog.BindForSmoke("", "");
            Need(dialog.StatusText.Contains("已拒绝") && dialog.Rows.All(r => r.State == "缺失"), "Blank values accepted.");
            dialog.BindForSmoke("NOTAWORD", "00000000");
            Need(dialog.StatusText.Contains("已拒绝") && dialog.Rows.All(r => r.State == "缺失"), "Invalid hex accepted.");
            dialog.BindForSmoke("123456789", "00000000");
            Need(dialog.StatusText.Contains("已拒绝") && dialog.Rows.All(r => r.State == "缺失"), "Overlong hex accepted.");
            dialog.BindForSmoke("00000000", "00000001");
            Need(dialog.Rows.Single(r => r.Identity == first.Identity).Previous!.Words.SequenceEqual(
                new[] { "00000000", "00000001" }), "Explicit zero was not preserved.");
            dialog.ClearForSmoke();
            Need(dialog.Rows.All(r => r.State == "缺失"), "Explicit clear failed.");
            for (int i = 0; i < initialRows.Length; i++)
            {
                var r = initialRows[i];
                dialog.SelectForSmoke(r.Identity);
                dialog.BindForSmoke(ExplicitFixtureWords(r.Current!.WordCount, i + 1));
                Need(dialog.Rows.Single(x => x.Identity == r.Identity).State == "匹配", "Explicit bind failed.");
            }
            Need(dialog.Complete && dialog.CountsText.Contains("NoGo"), "Completeness must not imply BIN eligibility.");
            dialog.SaveTo(previousLedger);
            byte[] previousBytes = File.ReadAllBytes(previousLedger);
            bool overwriteRefused = false;
            try { dialog.SaveTo(previousLedger); } catch (InvalidDataException) { overwriteRefused = true; }
            Need(overwriteRefused && previousBytes.SequenceEqual(File.ReadAllBytes(previousLedger)), "Overwrite was not refused.");
            var previous = dialog.Rows.ToDictionary(r => r.Identity, r => r.Previous!);
            CloseReview();

            var reopened = SpriteAuthoringService.Open(beforeProject);
            w.LoadAtlas(reopened, true); w.Activate(reopened, beforeProject, SpriteTimelineResearchInput.Hash(originalProject));
            OpenReview(); dialog!.LoadFrom(previousLedger);
            Need(dialog.Complete && dialog.Rows.All(r => r.Previous!.Words.SequenceEqual(previous[r.Identity].Words)),
                "Saved project/ledger did not reopen with exact raw values.");
            CloseReview();

            // Real authoring commands: delete an old layer, add another with
            // the same sprite, edit a retained key and move a keyframe.
            w._selected = arm.Id; w.Refresh(); w.DeleteLayer();
            w._sprites.SelectedValue = "arm"; w.SetFrame(2); w.AddLayer();
            var newArmId = w.Layer!.Id;
            Need(newArmId != arm.Id, "Replacement layer reused identity.");
            w._selected = body.Id; w.Refresh(); w.SetFrame(0);
            w._values[0].Text = "-14"; w.SetKey();
            w.SetFrame(2); w.MoveKey(-1);
            string afterProject = P("after.wc4anim.json");
            w.SaveProjectTo(afterProject, true);
            byte[] editedProject = File.ReadAllBytes(afterProject);
            var after = SpriteAuthoringService.Open(afterProject);
            w.LoadAtlas(after, true); w.Activate(after, afterProject, SpriteTimelineResearchInput.Hash(editedProject));

            OpenReview(); dialog!.LoadFrom(previousLedger);
            var diff = dialog.Rows.ToArray();
            int matched = diff.Count(r => r.State == "匹配"), missing = diff.Count(r => r.State == "缺失"),
                changed = diff.Count(r => r.State == "内容变化"), stale = diff.Count(r => r.State == "已移除");
            // unchanged: null, two sprites, idle action & idle draw.
            Need(matched == 5 && missing == 2 && changed == 3 && stale == 3 && !dialog.Complete,
                $"Unexpected diff: matched={matched}, missing={missing}, changed={changed}, stale={stale}.");
            Need(diff.Where(r => r.State == "匹配").All(r => r.Previous!.Words.SequenceEqual(previous[r.Identity].Words)),
                "Unchanged associations lost their words.");
            foreach (var r in diff.Where(r => r.State is "内容变化" or "已移除"))
                Need(r.Previous!.Words.SequenceEqual(previous[r.Identity].Words), "Old raw values not preserved for review.");
            var changedRow = diff.First(r => r.State == "内容变化");
            dialog.SelectForSmoke(changedRow.Identity);
            Need(dialog.InputsEmpty, "Changed record was automatically prefilled.");
            dialog.BindForSmoke(Enumerable.Repeat("", changedRow.Current!.WordCount).ToArray());
            Need(dialog.StatusText.Contains("已拒绝") && !dialog.Complete &&
                dialog.Rows.Single(r => r.Identity == changedRow.Identity).State == "内容变化",
                "Changed record accepted without explicit words.");
            dialog.SaveTo(partialLedger);
            CloseReview();

            OpenReview(); dialog!.LoadFrom(partialLedger);
            Need(!dialog.Complete && dialog.Rows.Select(r => (r.Identity, r.State)).SequenceEqual(diff.Select(r => (r.Identity, r.State))),
                "Partial diff not preserved on reopen.");
            // Reject duplicate bindings without partially replacing the loaded map.
            var bad = JsonNode.Parse(File.ReadAllText(previousLedger))!.AsObject();
            var arr = bad["Entries"]!.AsArray(); arr.Add(arr[0]!.DeepClone());
            File.WriteAllText(badLedger, bad.ToJsonString(), new UTF8Encoding(false));
            bool duplicateRefused = false;
            try { dialog.LoadFrom(badLedger); } catch (InvalidDataException) { duplicateRefused = true; }
            Need(duplicateRefused && dialog.Rows.Select(r => (r.Identity, r.State)).SequenceEqual(diff.Select(r => (r.Identity, r.State))),
                "Duplicate load modified live review.");
            int serial = 100;
            foreach (var r in diff.Where(r => r.State is "缺失" or "内容变化"))
            {
                dialog.SelectForSmoke(r.Identity);
                Need(dialog.InputsEmpty, "Unresolved record prefilled.");
                dialog.BindForSmoke(ExplicitFixtureWords(r.Current!.WordCount, serial++));
                Need(dialog.Rows.Single(x => x.Identity == r.Identity).State == "匹配", "Rebind failed.");
            }
            Need(!dialog.Complete, "Stale records silently discarded.");
            foreach (var r in diff.Where(r => r.State == "已移除"))
            {
                dialog.SelectForSmoke(r.Identity); dialog.RemoveForSmoke();
                Need(!dialog.Rows.Any(x => x.Identity == r.Identity), "Explicit stale removal failed.");
            }
            Need(dialog.Complete && dialog.CountsText.Contains("NoGo"), "Review closure opened the production gate.");
            var finalRows = dialog.Rows.ToArray();
            dialog.SaveTo(finalLedger); CloseReview();
            OpenReview(); dialog!.LoadFrom(finalLedger);
            Need(dialog.Complete && dialog.Rows.All(r => r.Previous!.Words.SequenceEqual(
                finalRows.Single(x => x.Identity == r.Identity).Previous!.Words)), "Final raw words changed on reopen.");
            Need(dialog.Rows.Where(r => diff.Any(x => x.Identity == r.Identity && x.State == "匹配"))
                .All(r => r.Previous!.Words.SequenceEqual(previous[r.Identity].Words)), "Retained values changed during rebind.");
            CloseReview();

            w.SetFrame(2); w.UpdateLayout();
            var shot = new RenderTargetBitmap((int)w._preview.ActualWidth, (int)w._preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            shot.Render(w._preview);
            int stride = shot.PixelWidth * 4;
            var pixels = new byte[stride * shot.PixelHeight]; shot.CopyPixels(pixels, stride, 0);
            int red = 0, green = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 2] > 180 && pixels[i + 1] < 80) red++;
                if (pixels[i + 1] > 150 && pixels[i + 2] < 80) green++;
            }
            Need(red > 0 && green > 0, "Reopened authored project did not render both sprites.");
            var plan = w.Plan();
            string planPath = P("after-plan.json");
            w.ExportPlanTo(plan, planPath);
            var reopenedPlan = SpriteTimelineResearchInput.ReadPlan(File.ReadAllBytes(planPath), File.ReadAllBytes(xml),
                File.ReadAllBytes(sheet), Path.GetFileName(sheet));
            Need(reopenedPlan.Actions[0].Frames.Select(f => f.Count).SequenceEqual(new[] { 1, 1, 2 }),
                "Edited/reopened plan has wrong draw counts.");
            Need(originalProject.SequenceEqual(File.ReadAllBytes(beforeProject)) &&
                editedProject.SequenceEqual(File.ReadAllBytes(afterProject)) &&
                previousBytes.SequenceEqual(File.ReadAllBytes(previousLedger)) &&
                assetHashes.SequenceEqual(assets.Select(p => SpriteTimelineResearchInput.Hash(File.ReadAllBytes(p)))) &&
                !Directory.EnumerateFiles(scratch, "*.bin").Any() && !Directory.EnumerateFiles(scratch, "*.tmp").Any(),
                "Source or old review changed, or unexpected BIN/temp output.");
            var receipt = new { Schema = "SpriteOpaqueBindingReviewWpfSmoke/v1", Result = "Passed",
                InitialRecords = initialRows.Length, Matched = matched, Missing = missing, Changed = changed, Stale = stale,
                FinalRecords = finalRows.Length, ExplicitRebinds = serial - 100, BlankAndInvalidHexRefused = true,
                OverlongHexRefused = true, ExplicitZeroAndClear = true,
                DuplicateLoadRefusedWithoutMutation = true, OverwriteRefused = true, PartialSaveReopen = true,
                FinalSaveReopenExactWords = true, OldSourcesPreserved = true, PreviewRedPixels = red, PreviewGreenPixels = green,
                PlanDrawCounts = new[] { 1, 1, 2 }, BinWritten = false, NativeInitialization = "Unknown",
                ProductionExport = "NoGo", ManualDesktopAcceptance = "NotRun", NativeGame = "NotRun" };
            WriteNew(receiptPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(receipt,
                new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n"));
        }
        finally
        {
            dialog?.CloseForSmoke();
            w._savedJson = w._project.Serialize(); w.Close();
            Directory.Delete(scratch, true);
        }
    }
}

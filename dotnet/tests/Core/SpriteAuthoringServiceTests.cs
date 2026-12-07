// SPDX-License-Identifier: GPL-3.0-only

using WC4.Runtime.AnimationData;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class SpriteAuthoringServiceTests
{
    [Fact]
    public void BundleIntegrityRejectsTamperingAndUnsafeEntries()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            var names = new[] { "unit.bin", "unit.xml", "unit.png", "authoring-plan.json" };
            var bytes = new byte[] { 1, 2, 3 };
            using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var name in names) { using var stream = zip.CreateEntry(name).Open(); stream.Write(bytes); }
                using var manifest = zip.CreateEntry("research-manifest.json").Open();
                System.Text.Json.JsonSerializer.Serialize(manifest, new {
                    schema = "WC4SpriteResourceResearchBundle/v1", resource = "unit",
                    donorSha256 = DonorBackedSpriteTimelineResearchCompiler.DonorSha256, nativeCompatibility = "Unknown",
                    files = names.Select(n => new { name = n, bytes = bytes.Length, sha256 = SpriteTimelineResearchInput.Hash(bytes) })
                });
            }
            Assert.Contains("Passed", SpriteAuthoringService.VerifyBundle(path));
            using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Update))
            {
                zip.GetEntry("unit.bin")!.Delete();
                using var stream = zip.CreateEntry("unit.bin").Open(); stream.Write(new byte[] { 4, 5, 6 });
            }
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.VerifyBundle(path));
            using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Update))
            {
                zip.GetEntry("unit.bin")!.Delete();
                using var stream = zip.CreateEntry("../unit.bin").Open(); stream.Write(bytes);
            }
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.VerifyBundle(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PreflightReportsEmptyFramesWithoutNativePromotion()
    {
        string dir = Path.Combine(Path.GetTempPath(), "preflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var png = Path.Combine(dir, "body.png");
            File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII="));
            string path = SpriteAtlasAuthoring.CreateOrRepack(null, [png], false, Path.Combine(dir, "project"));
            var p = SpriteAuthoringService.Open(path);
            SpriteEditCommands.AddLayer(p.Actions[0], "body", 2);
            using var report = System.Text.Json.JsonDocument.Parse(SpriteAuthoringService.PreflightJson(p));
            var root = report.RootElement;
            Assert.Equal("Unknown", root.GetProperty("nativeCompatibility").GetString());
            Assert.Equal(2, root.GetProperty("actions")[0].GetProperty("emptyFrames").GetInt32());
            Assert.Equal(0, root.GetProperty("warnings")[0].GetProperty("frame").GetInt32());
            File.AppendAllText(p.AtlasXml, " ");
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.PreflightJson(p));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void KeyClipboardAndDeletionRejectPartialChanges()
    {
        var pose = SpritePose.FromDraw(new("body", new(1, .2f, .3f, -1, 5, 6), PackedColour.White));
        var a = new SpriteLayer { Keys = [new(0, pose, true), new(2, pose)] };
        var b = new SpriteLayer { Keys = [new(0, pose)] };
        var action = new SpriteAction { FrameCount = 8, Layers = [a, b] };
        var clipboard = new[] { (a.Id, new SpriteKey(0, pose, true)), (b.Id, new SpriteKey(1, pose)) };
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.PasteKeys(action, clipboard, 2));
        Assert.Equal(2, a.Keys.Count); Assert.Single(b.Keys);
        SpriteEditCommands.PasteKeys(action, clipboard, 3);
        Assert.Equal(pose, a.Keys.Last().Pose); Assert.True(a.Keys.Last().Interpolate);
        Assert.Equal(4, b.Keys.Last().Frame);
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.DeleteKeys(action, [(a.Id,3),(b.Id,0),(b.Id,4)]));
        Assert.Equal(3, a.Keys.Count); Assert.Equal(2, b.Keys.Count);
        SpriteEditCommands.DeleteKeys(action, [(a.Id,3),(b.Id,4)]);
        Assert.Equal(2, a.Keys.Count); Assert.Single(b.Keys);
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.PasteKeys(action, clipboard, 7));
        Assert.Equal(2, a.Keys.Count); Assert.Single(b.Keys);
    }

    [Fact]
    public void WorldTransformPreservesAnchorAndConjugatesShearedReflectedParent()
    {
        var parent = new SpriteLayer { Keys = [new(0, new("body", X: 10, Y: 20, Rotation: 37, ScaleX: -2, ScaleY: 3, Shear: .7f, DrawEnabled: false))] };
        var child = new SpriteLayer { ParentId = parent.Id, Keys = [new(0, new("body", X: 4, Y: 7, Rotation: 13, ScaleX: 2, ScaleY: 1, Shear: .2f, PivotX: 3, PivotY: -2), true)] };
        var action = new SpriteAction { FrameCount = 3, Layers = [parent, child] };
        var before = SpriteTimelineAuthoringProject.WorldTransform(action, child.Id, 1);
        var drawBefore = SpriteTimelineAuthoringProject.Sample(action, 1).Single().Draw.Affine;
        SpriteEditCommands.TransformWorld(action, child, 1, 90, 2);
        var after = SpriteTimelineAuthoringProject.WorldTransform(action, child.Id, 1);
        Assert.Equal(before.TranslateX, after.TranslateX, 4);
        Assert.Equal(before.TranslateY, after.TranslateY, 4);
        Assert.Equal(-2 * before.B, after.A, 4);
        Assert.Equal(2 * before.A, after.B, 4);
        Assert.Equal(-2 * before.D, after.C, 4);
        Assert.Equal(2 * before.C, after.D, 4);
        var drawAfter = SpriteTimelineAuthoringProject.Sample(action, 1).Single().Draw.Affine;
        Assert.Equal(after.TranslateX - 2 * (drawBefore.TranslateY-before.TranslateY), drawAfter.TranslateX, 4);
        Assert.Equal(after.TranslateY + 2 * (drawBefore.TranslateX-before.TranslateX), drawAfter.TranslateY, 4);
        Assert.True(child.Keys[1].Interpolate);
        Assert.Equal(3, child.Keys[1].Pose.PivotX);
        var keys = child.Keys.ToArray();
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.TransformWorld(action, child, 1, 0, 0));
        Assert.Equal(keys, child.Keys);
        parent.Keys[0] = new(0, new("body", ScaleX: 0));
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.TransformWorld(action, child, 1, 10, 1));
        Assert.Equal(keys, child.Keys);
    }

    [Fact]
    public void AtlasAuthoringCreatesReplacesAndPreservesIndependentProject()
    {
        string root = Path.Combine(Path.GetTempPath(), "wc4-atlas-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string red = Path.Combine(root, "body.png"), green = Path.Combine(root, "turret.png");
            File.WriteAllBytes(red, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII="));
            File.Copy(red, green);
            using var output = new StringWriter(); using var error = new StringWriter();
            string first = Path.Combine(root, "first"), second = Path.Combine(root, "second");
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-atlas", "--new", "add", first, red], output, error));
            string firstPath = Path.Combine(first, "project.wc4anim.json");
            var p = SpriteAuthoringService.Open(firstPath);
            var layer = SpriteEditCommands.AddLayer(p.Actions[0], "body", 0);
            string edited = Path.Combine(root, "edited.wc4anim.json");
            SpriteAuthoringService.Save(p, edited);
            byte[] before = File.ReadAllBytes(p.AtlasPng);
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-atlas", edited, "add", second, green], output, error));
            var next = SpriteAuthoringService.Open(Path.Combine(second, "project.wc4anim.json"));
            Assert.Equal(layer.Id, next.Actions[0].Layers[0].Id);
            Assert.Equal(2, SpriteAuthoringService.ReadVerifiedAtlas(next).Atlas.Frames.Length);
            Assert.Equal(SpriteTimelineAuthoringProject.Sample(p.Actions[0], 0), SpriteTimelineAuthoringProject.Sample(next.Actions[0], 0));
            Assert.Equal(before, File.ReadAllBytes(p.AtlasPng));
            string rejected = Path.Combine(root, "rejected");
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-atlas", edited, "add", rejected, red], output, error));
            Assert.False(Directory.Exists(rejected));
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-atlas", edited, "replace", second, red], output, error));
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-atlas", edited, "replace", rejected, red], output, error));
            var replaced = SpriteAuthoringService.Open(Path.Combine(rejected, "project.wc4anim.json"));
            Assert.Equal(p.AtlasPngSha256, replaced.AtlasPngSha256);
            File.AppendAllText(green, "bad");
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-atlas", edited, "add", Path.Combine(root, "invalid"), green], output, error));
            Assert.False(Directory.Exists(Path.Combine(root, "invalid")));
            Assert.Equal(before, File.ReadAllBytes(p.AtlasPng));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CanvasWorldTranslationAndAtomicKeyShiftPreserveHierarchy()
    {
        var parent = new SpriteLayer { Keys = [new(0, new("body", Rotation: 90, ScaleX: 2, ScaleY: 3, DrawEnabled: false))] };
        var child = new SpriteLayer { ParentId = parent.Id, Keys = [new(0, new("body"), true), new(2, new("body", X: 4)), new(5, new("body"))] };
        var action = new SpriteAction { FrameCount = 8, Layers = [parent, child] };
        var before = SpriteTimelineAuthoringProject.Sample(action, 1).Single().Draw.Affine;
        SpriteEditCommands.TranslateWorld(action, child, 1, 9, 6);
        var after = SpriteTimelineAuthoringProject.Sample(action, 1).Single().Draw.Affine;
        Assert.Equal(before.TranslateX + 9, after.TranslateX, 4);
        Assert.Equal(before.TranslateY + 6, after.TranslateY, 4);
        Assert.True(child.Keys.Single(k => k.Frame == 1).Interpolate);
        var prior = child.Keys.ToArray();
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.ShiftKeys(action, [(child.Id, 1), (child.Id, 2)], 3));
        Assert.Equal(prior, child.Keys);
        SpriteEditCommands.ShiftKeys(action, [(child.Id, 1), (child.Id, 2)], 1);
        Assert.Equal(new[] { 0, 2, 3, 5 }, child.Keys.Select(k => k.Frame));
        Assert.Equal(prior[1].Pose, child.Keys[1].Pose);
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.ShiftKeys(action, [(child.Id, 2), (child.Id, 2)], 1));
        parent.Keys[0] = new(0, new("body", ScaleX: 0, DrawEnabled: false));
        Assert.Throws<InvalidDataException>(() => SpriteEditCommands.TranslateWorld(action, child, 0, 1, 1));
    }

    [Fact]
    public void UnqualifiedDonorProfilesFailClosed()
    {
        Assert.Throws<InvalidDataException>(() => SpriteDonorProfile.ReadQualified("{}"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => SpriteDonorProfile.Extract(new byte[64]));
    }

    [Fact]
    public void HistoryAndFrameCommandsAreIndependentOfWpf()
    {
        var layer = new SpriteLayer { Keys = [new(0, new("body")), new(2, new("body"))] };
        var action = new SpriteAction { FrameCount = 3, Layers = [layer] };
        var p = new SpriteTimelineAuthoringProject { Actions = [action] };
        var history = new SpriteEditHistory();
        string before = p.Serialize();
        SpriteEditCommands.ChangeFrameCount(action, 1, true);
        Assert.Equal(4, action.FrameCount);
        SpriteEditCommands.MoveKey(action, layer, layer.Keys[1], 2);
        history.Record(before, p);
        Assert.True(history.CanUndo);
        string after = p.Serialize();
        p = history.Undo(p);
        Assert.Equal(before, p.Serialize());
        Assert.Equal(after, history.Redo(p).Serialize());
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(0, AnimationStudioCli.Run(["sprite-api"], output, error));
        using var api = System.Text.Json.JsonDocument.Parse(output.ToString());
        Assert.Equal("WC4AnimationStudioCli/v1", api.RootElement.GetProperty("schema").GetString());
    }

    [Fact]
    public void HeadlessProjectSaveValidateAndCliExportShareOneCore()
    {
        string root = Path.Combine(Path.GetTempPath(), "wc4-headless-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string png = Path.Combine(root, "test.png"), xml = Path.Combine(root, "test.xml");
            File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII="));
            File.WriteAllText(xml, "<Texture name=\"test.png\" w=\"2\" h=\"2\"/><Images><Image name=\"body.png\" x=\"0\" y=\"0\" w=\"2\" h=\"2\" refx=\"0\" refy=\"0\"/></Images>");
            var project = new SpriteTimelineAuthoringProject
            {
                AtlasPng = png, AtlasXml = xml,
                AtlasPngSha256 = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(png)),
                AtlasXmlSha256 = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(xml)),
                Actions = [new() { Name = "custom", FrameCount = 2, Layers = [new() { Keys = [new(0, new("body"))] }] }]
            };
            string path = Path.Combine(root, "test.wc4anim.json"), plan = Path.Combine(root, "plan.json");
            string hash = SpriteAuthoringService.Save(project, path);
            Assert.Equal(project.Serialize(), SpriteAuthoringService.Open(path).Serialize());
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.Save(project, path));
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.Save(project, path, "stale"));
            Assert.Equal(hash, SpriteAuthoringService.Save(project, path, hash));
            using var stdout = new StringWriter(); using var stderr = new StringWriter();
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-validate", path], stdout, stderr));
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-plan", path, plan], stdout, stderr));
            Assert.Equal(SpriteAuthoringService.PlanJson(project, SpriteAuthoringService.Plan(project)), File.ReadAllBytes(plan));
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-plan", path, plan], stdout, stderr));
            string fresh = Path.Combine(root, "fresh.wc4anim.json");
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-new", xml, png, fresh], stdout, stderr));
            var freshProject = SpriteAuthoringService.Open(fresh);
            string batch = Path.Combine(root, "batch.json"), edited = Path.Combine(root, "edited.wc4anim.json");
            var layerId = Guid.NewGuid();
            var operations = new object[] {
                new { kind = "add-action", name = "attack", frames = 4, donor = 149 },
                new { kind = "add-layer", action = "attack", sprite = "body", frame = 0, id = layerId },
                new { kind = "set-key", action = "attack", layer = layerId, frame = 2,
                    pose = new { Sprite = "body", X = 12, Y = 3, Rotation = 0, ScaleX = 1, ScaleY = 1,
                        Colour = uint.MaxValue, Visible = true, Shear = 0, PivotX = 0, PivotY = 0, DrawEnabled = true }, interpolate = false },
                new { kind = "insert-frame", action = "attack", frame = 1 },
                new { kind = "move-key", action = "attack", layer = layerId, frame = 3, target = 2 }
            };
            string Batch(object[] ops) => System.Text.Json.JsonSerializer.Serialize(new { schema = SpriteAuthoringBatch.Schema, operations = ops });
            File.WriteAllText(batch, Batch(operations));
            string freshHash = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(fresh));
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-edit", fresh, batch, edited], stdout, stderr));
            var result = SpriteAuthoringService.Open(edited);
            Assert.Equal(5, result.Actions[1].FrameCount);
            Assert.Equal(12f, result.Actions[1].Layers[0].Keys[1].Pose.X);
            Assert.Equal(2, result.Actions[1].Layers[0].Keys[1].Frame);
            using var frameOutput = new StringWriter();
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-sample", edited, "attack", "2"], frameOutput, stderr));
            using var sample = System.Text.Json.JsonDocument.Parse(frameOutput.ToString());
            Assert.Equal("WC4SpriteFrameSample/v1", sample.RootElement.GetProperty("schema").GetString());
            Assert.Equal(12f, sample.RootElement.GetProperty("draws")[0].GetProperty("affine")[4].GetSingle());
            string changed = Path.Combine(root, "translated.wc4anim.json");
            File.WriteAllText(batch, Batch([
                new { kind = "translate-world", action = "attack", layer = layerId, frame = 2, dx = 3, dy = -2 },
                new { kind = "shift-keys", action = "attack", selection = new[] { new { layer = layerId, frame = 2 } }, delta = 1 }
            ]));
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-edit", edited, batch, changed], stdout, stderr));
            var translated = SpriteAuthoringService.Open(changed).Actions[1].Layers[0].Keys[1];
            Assert.Equal(3, translated.Frame);
            Assert.Equal(15, translated.Pose.X);
            Assert.Equal(1, translated.Pose.Y);
            File.WriteAllText(batch, Batch(operations));
            string copy = Path.Combine(root, "copy.wc4anim.json");
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-save", edited, copy], stdout, stderr));
            Assert.Equal(File.ReadAllBytes(edited), File.ReadAllBytes(copy));
            Assert.Equal(freshHash, SpriteTimelineResearchInput.Hash(File.ReadAllBytes(fresh)));
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-edit", fresh, batch, edited], stdout, stderr));
            string bad = Path.Combine(root, "bad.wc4anim.json");
            File.WriteAllText(batch, Batch([..operations, new { kind = "update-layer", action = "attack", layer = layerId, name = "cycle", parent = layerId }]));
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-edit", fresh, batch, bad], stdout, stderr));
            Assert.False(File.Exists(bad));
            Assert.Equal(freshHash, SpriteTimelineResearchInput.Hash(File.ReadAllBytes(fresh)));
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringBatch.Apply(freshProject, Batch([new { kind = "add-action", name = "bad", frames = 2, donor = 148, unknown = true }])));
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringBatch.Apply(freshProject, "{\"schema\":\"WC4SpriteAuthoringBatch/v1\",\"schema\":\"WC4SpriteAuthoringBatch/v1\",\"operations\":[]}"));
            string archive = Path.Combine(root, "portable.wc4anim.zip"), otherArchive = Path.Combine(root, "portable2.wc4anim.zip");
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-pack-project", edited, archive], stdout, stderr));
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-pack-project", edited, otherArchive], stdout, stderr));
            Assert.Equal(File.ReadAllBytes(archive), File.ReadAllBytes(otherArchive));
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-pack-project", edited, archive], stdout, stderr));
            string hostArchive = Path.Combine(root, "host-edited.wc4anim.zip");
            using (var stream = File.OpenRead(archive))
            using (var session = PortableCoreSession.Open(stream, root))
            {
                using var report = System.Text.Json.JsonDocument.Parse(session.Inspect());
                Assert.Equal(PortableCoreSession.Protocol, report.RootElement.GetProperty("schema").GetString());
                Assert.Equal(2, report.RootElement.GetProperty("actions").GetArrayLength());
                using var sampleReport = System.Text.Json.JsonDocument.Parse(session.Sample("attack", 2));
                Assert.Equal(1, sampleReport.RootElement.GetProperty("draws").GetInt32());
                Assert.DoesNotContain(root, session.Sample("attack", 2));
                using var editBatch = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                    Batch([new { kind = "insert-frame", action = "attack", frame = 1 }])));
                session.EditToNewArchive(editBatch, hostArchive);
                Assert.Throws<InvalidDataException>(() => session.Sample("missing", 0));
            }
            Assert.Empty(Directory.GetDirectories(root, "core-session-*"));
            string hostProject = SpritePortableProject.Extract(hostArchive, Path.Combine(root, "host-moved"));
            Assert.Equal(6, SpriteAuthoringService.Open(hostProject).Actions[1].FrameCount);
            using (var badArchive = new MemoryStream(new byte[] { 1, 2, 3 }))
                Assert.ThrowsAny<Exception>(() => PortableCoreSession.Open(badArchive, root));
            Assert.Empty(Directory.GetDirectories(root, "core-session-*"));
            string destination = Path.Combine(root, "moved");
            Assert.Equal(0, AnimationStudioCli.Run(["sprite-unpack-project", archive, destination], stdout, stderr));
            string moved = Path.Combine(destination, "project.wc4anim.json");
            var movedProject = SpriteAuthoringService.Open(moved);
            Assert.Equal(Path.Combine(destination, "test.png"), movedProject.AtlasPng);
            Assert.Equal(SpriteAuthoringService.PlanJson(result, SpriteAuthoringService.Plan(result)),
                SpriteAuthoringService.PlanJson(movedProject, SpriteAuthoringService.Plan(movedProject)));
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-unpack-project", archive, destination], stdout, stderr));
            using (var zip = System.IO.Compression.ZipFile.Open(otherArchive, System.IO.Compression.ZipArchiveMode.Update))
            {
                zip.GetEntry("texture.png")!.Delete();
                using var corrupt = zip.CreateEntry("texture.png").Open(); corrupt.WriteByte(0);
            }
            string rejected = Path.Combine(root, "rejected");
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-unpack-project", otherArchive, rejected], stdout, stderr));
            Assert.False(Directory.Exists(rejected));
            string traversal = Path.Combine(root, "traversal.wc4anim.zip");
            File.Copy(archive, traversal);
            using (var zip = System.IO.Compression.ZipFile.Open(traversal, System.IO.Compression.ZipArchiveMode.Update))
            {
                zip.GetEntry("texture.png")!.Delete();
                using var badEntry = zip.CreateEntry("../outside.png").Open(); badEntry.WriteByte(0);
            }
            Assert.Equal(2, AnimationStudioCli.Run(["sprite-unpack-project", traversal, rejected], stdout, stderr));
            Assert.False(Directory.Exists(rejected));
            Assert.False(File.Exists(Path.Combine(root, "outside.png")));
            File.AppendAllText(xml, " ");
            Assert.Throws<InvalidDataException>(() => SpriteAuthoringService.Plan(project));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RawPixelPackerIsDeterministicWithoutWindowsOrImageCodec()
    {
        var a = new SpritePixelBuffer("a", 2, 2, Enumerable.Repeat((byte)29, 16).ToArray());
        var b = new SpritePixelBuffer("b", 1, 3, Enumerable.Repeat((byte)77, 12).ToArray());
        var first = SpriteAtlasPackingCore.Pack([a, b]);
        var second = SpriteAtlasPackingCore.Pack([b, a]);
        Assert.Equal(first.Rectangles, second.Rectangles);
        Assert.Equal(first.Bgra32, second.Bgra32);
        Assert.Equal(first.CreateXml("atlas.png"), second.CreateXml("atlas.png"));
        foreach (var rect in first.Rectangles)
            Assert.Equal(rect.Name == "a" ? (byte)29 : (byte)77, first.Bgra32[(rect.Y * first.Width + rect.X) * 4]);
        Assert.Throws<InvalidDataException>(() => SpriteAtlasPackingCore.Pack([a, a]));
        Assert.Throws<InvalidDataException>(() => SpriteAtlasPackingCore.Pack([a with { Bgra32 = [] }]));
    }
}

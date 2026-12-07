// SPDX-License-Identifier: GPL-3.0-only

using System.IO.Compression;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Platform-independent authoring workflow. The exact-donor research gate is unchanged.</summary>
public static class SpriteAuthoringService
{
    private static void Need(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    public static (TextureAtlas Atlas, int Width, int Height) ReadVerifiedAtlas(SpriteTimelineAuthoringProject project)
    {
        byte[] xml = SpriteTimelineResearchInput.ReadBoundedFile(project.AtlasXml, SpriteTimelineResearchInput.AtlasXmlByteLimit),
            png = SpriteTimelineResearchInput.ReadBoundedFile(project.AtlasPng, SpriteTimelineResearchInput.PngByteLimit);
        Need(SpriteTimelineResearchInput.Hash(xml) == project.AtlasXmlSha256 &&
            SpriteTimelineResearchInput.Hash(png) == project.AtlasPngSha256, "Atlas source changed on disk.");
        return SpriteTimelineResearchInput.ReadAtlas(xml, png, Path.GetFileName(project.AtlasPng));
    }

    public static ResearchSpriteTimeline Plan(SpriteTimelineAuthoringProject project)
    {
        var (atlas, w, h) = ReadVerifiedAtlas(project);
        return project.CompilePlan(atlas, w, h);
    }

    public static string PreflightJson(SpriteTimelineAuthoringProject project)
    {
        var (atlas, w, h) = ReadVerifiedAtlas(project);
        var plan = project.CompilePlan(atlas, w, h);
        var actions = plan.Actions.Select((a, i) => new {
            name = a.Name, frames = a.Frames.Count, layers = project.Actions[i].Layers.Count,
            keys = project.Actions[i].Layers.Sum(l => l.Keys.Count),
            draws = a.Frames.Sum(f => f.Count), emptyFrames = a.Frames.Count(f => f.Count == 0),
            firstEmptyFrame = Enumerable.Range(0, a.Frames.Count).Where(f => a.Frames[f].Count == 0).Select(f => (int?)f).FirstOrDefault()
        }).ToArray();
        return System.Text.Json.JsonSerializer.Serialize(new {
            schema = "WC4SpritePreflight/v1", authoringValidation = "Passed", nativeCompatibility = "Unknown",
            experimentalExport = "ExactDonorOrProfileRequired", fps = 24,
            atlas = new { width = w, height = h, sprites = atlas.Frames.Length },
            actions, warnings = actions.Where(a => a.emptyFrames > 0)
                .Select(a => new { action = a.name, frame = a.firstEmptyFrame, code = "EmptyFrames", message = "Action contains frames with no visible draws; inspect intentional visibility." })
        });
    }

    public static SpriteTimelineAuthoringProject Open(string path) =>
        SpriteTimelineAuthoringProject.Deserialize(new System.Text.UTF8Encoding(false, true).GetString(
            SpriteTimelineResearchInput.ReadBoundedFile(path, SpriteTimelineResearchInput.ProjectByteLimit)));

    public static byte[] SampleJson(SpriteTimelineAuthoringProject project, string actionName, int frame)
    {
        var (atlas, w, h) = ReadVerifiedAtlas(project);
        project.Validate(atlas);
        var action = project.Actions.SingleOrDefault(a => a.Name == actionName)
            ?? throw new InvalidDataException("Unknown action.");
        var draws = SpriteTimelineAuthoringProject.Sample(action, frame);
        var obj = new
        {
            schema = "WC4SpriteFrameSample/v1", action = actionName, frame,
            atlasPng = Path.GetFullPath(project.AtlasPng), atlasPngSha256 = project.AtlasPngSha256,
            atlasWidth = w, atlasHeight = h,
            sprites = atlas.Frames.Select(f => new { name = f.Name[..^4], x = f.X, y = f.Y, width = f.Width, height = f.Height }),
            poses = action.Layers.Select(l => new { id = l.Id, pose = SpriteTimelineAuthoringProject.PoseAt(l, frame) }),
            draws = draws.Select(d => new { id = d.Id, sprite = d.Draw.Sprite,
                affine = new[] { d.Draw.Affine.A, d.Draw.Affine.B, d.Draw.Affine.C, d.Draw.Affine.D,
                    d.Draw.Affine.TranslateX, d.Draw.Affine.TranslateY }, colour = d.Draw.Colour.Raw })
        };
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(obj);
    }

    public static string Save(SpriteTimelineAuthoringProject project, string path, string? expectedExistingHash = null)
    {
        var (atlas, _, _) = ReadVerifiedAtlas(project);
        project.Validate(atlas);
        Need(path.EndsWith(".wc4anim.json", StringComparison.OrdinalIgnoreCase), "Use .wc4anim.json.");
        byte[] data = System.Text.Encoding.UTF8.GetBytes(project.Serialize() + "\n");
        if (expectedExistingHash is null) return PublishNew(path, data);
        Need(File.Exists(path) && expectedExistingHash == SpriteTimelineResearchInput.Hash(File.ReadAllBytes(path)),
            "Existing project changed; use a new Save As target.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            WriteNew(temp, data, ref created);
            Need(data.AsSpan().SequenceEqual(File.ReadAllBytes(temp)), "Write readback failed.");
            Need(expectedExistingHash == SpriteTimelineResearchInput.Hash(File.ReadAllBytes(path)), "Existing project changed.");
            File.Replace(temp, path, null);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
        return SpriteTimelineResearchInput.Hash(data);
    }

    private static void WriteNew(string path, byte[] data, ref bool created)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created = true;
        file.Write(data); file.Flush(true);
    }

    private static string PublishNew(string path, byte[] bytes)
    {
        Need(!File.Exists(path) && !Directory.Exists(path), "Choose a new output target.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            WriteNew(temp, bytes, ref created);
            Need(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(temp)), "Write readback failed.");
            File.Move(temp, path, false);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
        return SpriteTimelineResearchInput.Hash(bytes);
    }

    public static string ExportPlan(SpriteTimelineAuthoringProject project, string path)
    {
        Need(path.EndsWith(".json", StringComparison.OrdinalIgnoreCase), "Use .json.");
        return PublishNew(path, PlanJson(project, Plan(project)));
    }

    public static string ExportBile(SpriteTimelineAuthoringProject project, string donor, string path)
    {
        Need(path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && !File.Exists(path), "Choose a new .bin target.");
        return PublishNew(path, CompileBile(project, Plan(project), donor));
    }

    public static string ExportDonorProfile(string donor, string path)
    {
        Need(path.EndsWith(".json", StringComparison.OrdinalIgnoreCase), "Use a new profile .json path.");
        byte[] source = File.ReadAllBytes(donor);
        byte[] profile = SpriteDonorProfile.Extract(source).Serialize();
        _ = SpriteDonorProfile.ReadQualified(profile);
        Need(source.AsSpan().SequenceEqual(File.ReadAllBytes(donor)), "Donor changed.");
        return PublishNew(path, profile);
    }

    private static byte[] CompileBile(SpriteTimelineAuthoringProject project, ResearchSpriteTimeline p, string donor)
    {
        byte[] source = File.ReadAllBytes(donor);
        var compiler = new DonorBackedSpriteTimelineResearchCompiler();
        byte[] Compile() => SpriteTimelineResearchInput.Hash(source) == SpriteDonorProfile.ProfileSha256
            ? compiler.CompileProfileInMemory(source, p) : compiler.CompileInMemory(source, p);
        byte[] result = Compile();
        Need(result.AsSpan().SequenceEqual(Compile()), "Nondeterministic export.");
        Need(source.AsSpan().SequenceEqual(File.ReadAllBytes(donor)), "Donor changed.");
        _ = ReadVerifiedAtlas(project);
        return result;
    }

    public static List<ResearchSpriteAction> ReadBileActions(BileDocument doc, TextureAtlas atlas, IEnumerable<string> names)
    {
        Need(doc.FramesPerSecond == 24, "Only 24 FPS BILE import is currently qualified.");
        var actions = new List<ResearchSpriteAction>();
        long budget = 0;
        foreach (string name in names)
        {
            var player = new AnimationPlayer(doc, atlas, name);
            Need(player.FrameCount is > 0 and <= 65535, "Unsupported frame count.");
            var frames = new List<IReadOnlyList<ResearchSpriteDraw>>();
            for (int f = 0; f < player.FrameCount; f++)
            {
                var sample = player.Sample(Affine2D.Identity, PackedColour.White);
                Need(!sample.Diagnostics.Any(d => d.Severity == AnimationDiagnosticSeverity.Error), "Recovered player rejected " + name);
                budget += Math.Max(1, sample.DrawCommands.Length);
                Need(budget <= 1_000_000, "Import sample budget exceeded.");
                frames.Add(sample.DrawCommands.Select(d =>
                {
                    var m = d.WorldAffine;
                    float dx = d.LocalGeometry.Left + d.LocalGeometry.Width / 2, dy = d.LocalGeometry.Top + d.LocalGeometry.Height / 2;
                    if (dx != 0 || dy != 0)
                    {
                        var position = m.Transform(dx, dy);
                        m = m with { TranslateX = position.X, TranslateY = position.Y };
                    }
                    return new ResearchSpriteDraw(d.ClipName, m, d.Colour);
                }).ToArray());
                player.StepFrame();
            }
            int donor = name.EndsWith("_attack", StringComparison.Ordinal) ? 149 : name.EndsWith("_move", StringComparison.Ordinal) ? 150 :
                name.EndsWith("_die", StringComparison.Ordinal) ? 151 : 148;
            actions.Add(new(name, donor, frames));
        }
        return actions;
    }

    public static byte[] PlanJson(SpriteTimelineAuthoringProject project, ResearchSpriteTimeline p)
    {
        var obj = new { schema = "WC4SpriteTimelineResearch/v1", donorSha256 = DonorBackedSpriteTimelineResearchCompiler.DonorSha256,
            atlasXmlSha256 = project.AtlasXmlSha256, atlasPngSha256 = project.AtlasPngSha256,
            actions = p.Actions.Select(a => new { name = a.Name, rootDonorIndex = a.RootDonorIndex, frames = a.Frames.Select(f =>
                f.Select(d => new { sprite = d.Sprite, affine = new[] { d.Affine.A, d.Affine.B, d.Affine.C, d.Affine.D, d.Affine.TranslateX, d.Affine.TranslateY }, colour = d.Colour.Raw })) }) };
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(obj, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    // Read-only integrity check, not an authenticity signature or native acceptance.
    public static string VerifyBundle(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        Need(zip.Entries.Count == 5, "Expected five research bundle entries.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var caseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            Need(!string.IsNullOrWhiteSpace(e.FullName) && e.FullName.IndexOfAny(['/', '\\', ':', '\0']) < 0 &&
                e.FullName != "." && e.FullName != ".." && caseNames.Add(e.FullName) && entries.TryAdd(e.FullName, e), "Unsafe or duplicate bundle entry.");
            Need(e.Length >= 0 && e.Length <= 256L * 1024 * 1024, "Bundle entry exceeds integrity-check budget.");
        }
        Need(entries.Values.Sum(e => e.Length) <= 512L * 1024 * 1024, "Bundle exceeds integrity-check budget.");
        Need(entries.TryGetValue("research-manifest.json", out var manifest) && manifest.Length <= 65536, "Missing or oversized manifest.");
        using var ms = manifest!.Open();
        byte[] manifestBytes = new byte[checked((int)manifest.Length)];
        ms.ReadExactly(manifestBytes); Need(ms.ReadByte() == -1, "Manifest length overflow.");
        using var document = System.Text.Json.JsonDocument.Parse(manifestBytes);
        void UniqueProperties(System.Text.Json.JsonElement element)
        {
            if (element.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    Need(names.Add(property.Name), "Duplicate manifest property.");
                    UniqueProperties(property.Value);
                }
            }
            else if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) UniqueProperties(item);
        }
        UniqueProperties(document.RootElement);
        var root = document.RootElement;
        Need(root.GetProperty("schema").GetString() == "WC4SpriteResourceResearchBundle/v1" &&
            root.GetProperty("nativeCompatibility").GetString() == "Unknown" &&
            root.GetProperty("donorSha256").GetString() == DonorBackedSpriteTimelineResearchCompiler.DonorSha256,
            "Unexpected research manifest.");
        string name = root.GetProperty("resource").GetString() ?? "";
        Need(!string.IsNullOrWhiteSpace(name) && name.IndexOfAny(['/', '\\', ':', '\0']) < 0 && name != "." && name != "..", "Unsafe resource name.");
        var expected = new HashSet<string>([name + ".bin", name + ".xml", name + ".png", "authoring-plan.json"], StringComparer.Ordinal);
        var files = root.GetProperty("files");
        Need(files.ValueKind == System.Text.Json.JsonValueKind.Array && files.GetArrayLength() == 4, "Invalid manifest file count.");
        foreach (var f in files.EnumerateArray())
        {
            string file = f.GetProperty("name").GetString() ?? "";
            Need(expected.Remove(file) && entries.ContainsKey(file), "Unexpected manifest entry.");
            var e = entries[file];
            Need(f.GetProperty("bytes").GetInt64() == e.Length, "Bundle size mismatch: " + file);
            using var stream = e.Open();
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            byte[] buffer = new byte[65536]; long total = 0; int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                total += read; Need(total <= e.Length, "Bundle entry length overflow.");
                sha.AppendData(buffer, 0, read);
            }
            string digest = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            Need(total == e.Length && digest == f.GetProperty("sha256").GetString(), "Bundle hash mismatch: " + file);
        }
        Need(expected.Count == 0, "Missing resource entry.");
        return System.Text.Json.JsonSerializer.Serialize(new { schema = "WC4SpriteBundleIntegrity/v1", integrity = "Passed",
            nativeCompatibility = "Unknown", resource = name, verifiedFiles = 4 });
    }

    public static string ExportBundle(SpriteTimelineAuthoringProject project, string donor, string path)
    {
        Need(path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !File.Exists(path), "Choose a new ZIP target.");
        var p = Plan(project);
        byte[] binary = CompileBile(project, p, donor),
            xml = SpriteTimelineResearchInput.ReadBoundedFile(project.AtlasXml, SpriteTimelineResearchInput.AtlasXmlByteLimit),
            png = SpriteTimelineResearchInput.ReadBoundedFile(project.AtlasPng, SpriteTimelineResearchInput.PngByteLimit);
        Need(SpriteTimelineResearchInput.Hash(xml) == project.AtlasXmlSha256 &&
            SpriteTimelineResearchInput.Hash(png) == project.AtlasPngSha256, "Atlas changed.");
        string name = System.IO.Path.GetFileNameWithoutExtension(project.AtlasPng);
        Need(!string.IsNullOrWhiteSpace(name) && name != "." && name != "..", "Invalid resource basename.");
        var entries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [name + ".bin"] = binary, [name + ".xml"] = xml, [name + ".png"] = png,
            ["authoring-plan.json"] = PlanJson(project, p)
        };
        entries.Add("research-manifest.json", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
            schema = "WC4SpriteResourceResearchBundle/v1", resource = name, donorSha256 = DonorBackedSpriteTimelineResearchCompiler.DonorSha256,
            nativeCompatibility = "Unknown", actionNames = p.Actions.Select(a => a.Name), files = entries.Select(e => new { name = e.Key, bytes = e.Value.Length,
                sha256 = SpriteTimelineResearchInput.Hash(e.Value) }).ToArray() }));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var entry in entries)
                {
                    var e = zip.CreateEntry(entry.Key, CompressionLevel.Optimal);
                    e.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var es = e.Open(); es.Write(entry.Value);
                }
            }
            using (var zip = ZipFile.OpenRead(temp))
            {
                Need(zip.Entries.Count == entries.Count, "ZIP entry count.");
                foreach (var e in zip.Entries)
                {
                    using var stream = e.Open(); using var data = new MemoryStream(); stream.CopyTo(data);
                    Need(entries.TryGetValue(e.FullName, out var bytes) && bytes.AsSpan().SequenceEqual(data.ToArray()), "ZIP readback.");
                }
            }
            string hash = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(temp));
            File.Move(temp, path, false);
            return hash;
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Portable editable project, not a native BILE export or a donor bundle.</summary>
public static class SpritePortableProject
{
    public const string Schema = "WC4SpritePortableProject/v1";
    private const int ProjectLimit = 32 * 1024 * 1024, XmlLimit = 4 * 1024 * 1024, PngLimit = 128 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static void Need(bool condition, string reason) { if (!condition) throw new InvalidDataException(reason); }

    private static string PngName(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Need(value.Length is > 4 and <= 128 && value.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            && value[0] != '.', "Portable atlas requires a simple ASCII PNG filename.");
        string stem = value.Split('.')[0].ToUpperInvariant();
        Need(stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
            stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3])), "Reserved atlas filename.");
        return value;
    }

    private static byte[] ReadFile(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Need(stream.Length <= limit, "Portable project input exceeds budget.");
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        Need(stream.ReadByte() == -1, "Input length changed.");
        return data;
    }

    private static void WriteVerified(string path, byte[] data)
    {
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { stream.Write(data); stream.Flush(true); }
        Need(data.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "Portable write readback mismatch.");
    }

    public static string Export(SpriteTimelineAuthoringProject source, string output)
    {
        Need(output.EndsWith(".wc4anim.zip", StringComparison.OrdinalIgnoreCase), "Use a new .wc4anim.zip target.");
        Need(!File.Exists(output) && !Directory.Exists(output), "Portable target already exists.");
        var project = SpriteTimelineAuthoringProject.Deserialize(source.Serialize());
        byte[] xml = ReadFile(project.AtlasXml, XmlLimit), png = ReadFile(project.AtlasPng, PngLimit);
        string name = PngName(Path.GetFileName(project.AtlasPng));
        Need(SpriteTimelineResearchInput.Hash(xml) == project.AtlasXmlSha256 &&
            SpriteTimelineResearchInput.Hash(png) == project.AtlasPngSha256, "Atlas identity changed.");
        var (atlas, width, height) = SpriteTimelineResearchInput.ReadAtlas(xml, png, name);
        _ = project.CompilePlan(atlas, width, height);
        project.AtlasXml = "atlas.xml"; project.AtlasPng = name;
        byte[] json = Utf8.GetBytes(project.Serialize() + "\n");
        Need(json.Length <= ProjectLimit, "Portable project JSON exceeds budget.");
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal) {
            ["atlas.xml"] = xml, ["project.wc4anim.json"] = json, ["texture.png"] = png
        };
        files["manifest.json"] = JsonSerializer.SerializeToUtf8Bytes(new {
            schema = Schema, files = files.Select(f => new { name = f.Key, sha256 = SpriteTimelineResearchInput.Hash(f.Value), bytes = f.Value.Length }).ToArray()
        });
        string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                foreach (var f in files)
                {
                    var entry = zip.CreateEntry(f.Key, CompressionLevel.Optimal);
                    entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var destination = entry.Open(); destination.Write(f.Value);
                }
            }
            var readback = Read(temporary);
            Need(readback.Json.AsSpan().SequenceEqual(json) && readback.Xml.AsSpan().SequenceEqual(xml) &&
                readback.Png.AsSpan().SequenceEqual(png), "Portable archive readback mismatch.");
            Need(SpriteTimelineResearchInput.Hash(ReadFile(source.AtlasXml, XmlLimit)) == source.AtlasXmlSha256 &&
                SpriteTimelineResearchInput.Hash(ReadFile(source.AtlasPng, PngLimit)) == source.AtlasPngSha256, "Atlas changed during export.");
            string hash = SpriteTimelineResearchInput.Hash(File.ReadAllBytes(temporary));
            File.Move(temporary, output, false);
            return hash;
        }
        finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed record Contents(byte[] Json, byte[] Xml, byte[] Png, SpriteTimelineAuthoringProject Project);

    private static Contents Read(string input)
    {
        using var stream = File.OpenRead(input);
        Need(stream.Length <= (long)ProjectLimit + XmlLimit + PngLimit + 1024 * 1024, "Portable archive exceeds budget.");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var limits = new Dictionary<string, int>(StringComparer.Ordinal) {
            ["manifest.json"] = 4096, ["project.wc4anim.json"] = ProjectLimit, ["atlas.xml"] = XmlLimit, ["texture.png"] = PngLimit
        };
        Need(zip.Entries.Count == limits.Count, "Unexpected archive entries.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            Need(limits.TryGetValue(entry.FullName, out int limit) && !files.ContainsKey(entry.FullName) &&
                entry.Length >= 0 && entry.Length <= limit, "Unexpected, duplicate or oversized entry.");
            using var data = entry.Open();
            var buffer = new byte[checked((int)entry.Length)];
            data.ReadExactly(buffer);
            Need(data.ReadByte() == -1, "Archive entry length mismatch.");
            files.Add(entry.FullName, buffer);
        }
        byte[] json = files["project.wc4anim.json"], xml = files["atlas.xml"], png = files["texture.png"];
        byte[] expected = JsonSerializer.SerializeToUtf8Bytes(new {
            schema = Schema, files = files.Where(f => f.Key != "manifest.json").OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => new { name = f.Key, sha256 = SpriteTimelineResearchInput.Hash(f.Value), bytes = f.Value.Length }).ToArray()
        });
        Need(expected.AsSpan().SequenceEqual(files["manifest.json"]), "Portable manifest mismatch.");
        var project = SpriteTimelineAuthoringProject.Deserialize(Utf8.GetString(json));
        Need(project.AtlasXml == "atlas.xml", "Unexpected portable XML path.");
        string name = PngName(project.AtlasPng);
        Need(SpriteTimelineResearchInput.Hash(xml) == project.AtlasXmlSha256 &&
            SpriteTimelineResearchInput.Hash(png) == project.AtlasPngSha256, "Portable atlas hash mismatch.");
        var (atlas, width, height) = SpriteTimelineResearchInput.ReadAtlas(xml, png, name);
        _ = project.CompilePlan(atlas, width, height);
        return new(json, xml, png, project);
    }

    public static string Extract(string input, string newDirectory)
    {
        string root = Path.GetFullPath(newDirectory);
        Need(!File.Exists(root) && !Directory.Exists(root), "Choose a new project directory.");
        string parent = Path.GetDirectoryName(root) ?? throw new InvalidDataException("Invalid project directory.");
        Need(Directory.Exists(parent), "Project parent directory must exist.");
        var c = Read(input);
        string staging = Path.Combine(parent, ".wc4anim-" + Guid.NewGuid().ToString("N"));
        Need(!Directory.Exists(staging) && !File.Exists(staging), "Staging collision.");
        Directory.CreateDirectory(staging);
        try
        {
            WriteVerified(Path.Combine(staging, "atlas.xml"), c.Xml);
            WriteVerified(Path.Combine(staging, c.Project.AtlasPng), c.Png);
            string projectPath = Path.Combine(root, "project.wc4anim.json");
            c.Project.AtlasXml = Path.Combine(root, "atlas.xml");
            c.Project.AtlasPng = Path.Combine(root, c.Project.AtlasPng);
            WriteVerified(Path.Combine(staging, "project.wc4anim.json"), Utf8.GetBytes(c.Project.Serialize() + "\n"));
            Directory.Move(staging, root);
            return projectPath;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}

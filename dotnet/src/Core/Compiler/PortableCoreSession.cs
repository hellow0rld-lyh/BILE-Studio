// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using System.Text.Json;

namespace WC4.AnimationStudio.Compiler;

/// <summary>Local portable-project session for a host; consumes a granted stream, never caller paths.</summary>
public sealed class PortableCoreSession : IDisposable
{
    public const string Protocol = "WC4PortableCoreHost/v1";
    private const int MaxArchiveBytes = 64 * 1024 * 1024;
    private const int MaxBatchBytes = 4_000_000;
    private readonly string scratch;
    private readonly SpriteTimelineAuthoringProject project;
    private bool disposed;

    private PortableCoreSession(string scratch, SpriteTimelineAuthoringProject project)
    {
        this.scratch = scratch; this.project = project;
    }

    public static PortableCoreSession Open(Stream input, string trustedScratchParent)
    {
        if (!Directory.Exists(trustedScratchParent)) throw new DirectoryNotFoundException("Host private directory unavailable.");
        string scratch = Path.Combine(trustedScratchParent, "core-session-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(scratch) || File.Exists(scratch)) throw new IOException("Session collision.");
        Directory.CreateDirectory(scratch);
        try
        {
            string archive = Path.Combine(scratch, "input.wc4anim.zip");
            using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[64 * 1024]; long count = 0; int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    count += read;
                    if (count > MaxArchiveBytes) throw new InvalidDataException("Mobile archive exceeds 64 MiB.");
                    output.Write(buffer, 0, read);
                }
            }
            string path = SpritePortableProject.Extract(archive, Path.Combine(scratch, "project"));
            return new(scratch, SpriteAuthoringService.Open(path));
        }
        catch { Directory.Delete(scratch, true); throw; }
    }

    private void Alive() { ObjectDisposedException.ThrowIf(disposed, this); }

    public string Inspect()
    {
        Alive();
        var plan = SpriteAuthoringService.Plan(project);
        return JsonSerializer.Serialize(new {
            schema = Protocol, operation = "inspect", nativeCompatibility = "Unknown",
            actions = plan.Actions.Select(a => new { name = a.Name, frames = a.Frames.Count,
                draws = a.Frames.Sum(f => (long)f.Count) }).ToArray()
        });
    }

    public string Sample(string action, int frame)
    {
        Alive();
        using var json = JsonDocument.Parse(SpriteAuthoringService.SampleJson(project, action, frame));
        var root = json.RootElement;
        // Never disclose host-private absolute paths through the app-to-app protocol.
        var draws = root.GetProperty("draws");
        return JsonSerializer.Serialize(new {
            schema = Protocol, operation = "sample", nativeCompatibility = "Unknown",
            action, frame, draws = draws.GetArrayLength(),
            drawSha256 = SpriteTimelineResearchInput.Hash(Encoding.UTF8.GetBytes(draws.GetRawText()))
        });
    }

    public string EditToNewArchive(Stream batch, string trustedNewArchive)
    {
        Alive();
        using var data = new MemoryStream();
        byte[] buffer = new byte[32 * 1024]; int read;
        while ((read = batch.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (data.Length + read > MaxBatchBytes) throw new InvalidDataException("Batch exceeds mobile budget.");
            data.Write(buffer, 0, read);
        }
        var edited = SpriteAuthoringBatch.Apply(project, new UTF8Encoding(false, true).GetString(data.ToArray()));
        return SpritePortableProject.Export(edited, trustedNewArchive);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Directory.Delete(scratch, true);
    }
}

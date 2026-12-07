// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WC4.AnimationStudio.Compiler;

// Internal authoring review metadata. No production BILE writer consumes this ledger.
// Matching means exact authored context, never qualified native initialization.
internal sealed class OpaqueBindingReview
{
    internal const string Schema = "WC4OpaqueBindingReview/v1";
    internal const int RecordLimit = 10000;
    internal const int ByteLimit = 8 * 1024 * 1024;
    internal sealed record Target(string Identity, string Context, string Label, int WordCount);
    internal sealed record Entry(string Identity, string Context, string Label, string[] Words);
    internal sealed record Row(string Identity, string Label, string State, Target? Current, Entry? Previous)
    {
        public string Summary => $"{State}  |  {Label}";
    }

    private readonly Dictionary<string, Target> targets;
    private Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    internal OpaqueBindingReview(SpriteTimelineAuthoringProject project)
    {
        var plan = SpriteAuthoringService.Plan(project);
        targets = new(StringComparer.Ordinal);
        string atlasContext = Digest(new { project.AtlasXmlSha256, project.AtlasPngSha256 });
        void Add(string id, string context, string label, int count)
        {
            if (id.Length > 2048 || label.Length > 4096 || id.Any(char.IsControl) || label.Any(char.IsControl))
                throw new InvalidDataException("审阅记录身份或显示名称超出安全范围。");
            if (targets.Count >= RecordLimit)
                throw new InvalidDataException("原值审阅最多支持 10000 条记录；普通工程编辑与导出计划不受此限制。");
            if (!targets.TryAdd(id, new(id, context, label, count)))
                throw new InvalidDataException("重复的审阅记录身份。");
        }
        Add("element:null", Digest(new { Kind = "explicit-null", atlasContext }),
            "BELE / 空子项共用记录", 2);
        foreach (var sprite in plan.Atlas.Frames)
            Add("clip:sprite:" + sprite.Name, Digest(new { atlasContext, sprite.Name, sprite.X, sprite.Y,
                sprite.Width, sprite.Height }), "BMTI / 精灵 " + sprite.Name, 3);

        foreach (var action in project.Actions)
        {
            string aid = action.Id.ToString("N");
            // Deliberately conservative: even unchanged draws in an edited
            // action require confirmation. No proof that opaque words ignore
            // ordering, hierarchy, timing, pose, names or neighbouring draws.
            string context = Digest(new { atlasContext, action });
            Add("clip:action:" + aid, context, "BMTI / 动作 " + action.Name, 3);
            var layers = action.Layers.ToDictionary(l => l.Id);
            for (int frame = 0; frame < action.FrameCount; frame++)
                foreach (var sample in SpriteTimelineAuthoringProject.Sample(action, frame))
                {
                    var layer = layers[sample.Id];
                    var key = layer.Keys.Last(k => k.Frame <= frame);
                    string id = $"element:{aid}/{layer.Id:N}/{key.Id:N}/{frame.ToString(CultureInfo.InvariantCulture)}";
                    Add(id, context, $"BELE / {action.Name} / {layer.Name} / 帧 {frame} / {sample.Draw.Sprite}", 2);
                }
        }
    }

    private static string Digest<T>(T value) =>
        SpriteTimelineResearchInput.Hash(JsonSerializer.SerializeToUtf8Bytes(value));

    internal IReadOnlyList<Row> Rows()
    {
        var rows = new List<Row>(targets.Count + entries.Count);
        foreach (var t in targets.Values)
        {
            entries.TryGetValue(t.Identity, out var e);
            rows.Add(new(t.Identity, t.Label, e is null ? "缺失" :
                e.Context == t.Context ? "匹配" : "内容变化", t, e));
        }
        foreach (var e in entries.Values.Where(e => !targets.ContainsKey(e.Identity)))
            rows.Add(new(e.Identity, e.Label, "已移除", null, e));
        return rows;
    }

    internal bool Complete => targets.Count == entries.Count &&
        targets.Values.All(t => entries.TryGetValue(t.Identity, out var e) && e.Context == t.Context);

    // Explicit values only. A changed record is never prefilled/accepted by
    // this method; the caller supplies every word again.
    internal void Bind(string id, IReadOnlyList<string> words)
    {
        if (!targets.TryGetValue(id, out var t))
            throw new InvalidDataException("目标记录不存在，不能绑定。");
        string[] normalized = Normalize(words, t.WordCount);
        entries[id] = new(id, t.Context, t.Label, normalized);
    }

    internal void RemoveStale(string id)
    {
        if (targets.ContainsKey(id) || !entries.Remove(id))
            throw new InvalidDataException("只能移除已不存在的旧绑定。");
    }

    internal void ClearCurrent(string id)
    {
        if (!targets.ContainsKey(id) || !entries.Remove(id))
            throw new InvalidDataException("当前记录没有可撤销的绑定。");
    }

    private static string[] Normalize(IReadOnlyList<string> words, int count)
    {
        if (words.Count != count) throw new InvalidDataException("字段数量不正确。");
        return words.Select(w =>
        {
            if (w is null || w.Length != 8 || !uint.TryParse(w, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out uint value))
                throw new InvalidDataException("每个原值必须明确输入 8 位十六进制字符；空值不是 0。");
            return value.ToString("X8", CultureInfo.InvariantCulture);
        }).ToArray();
    }

    private static int WordCount(string id)
    {
        if (id == "element:null") return 2;
        if (id.StartsWith("element:", StringComparison.Ordinal))
        {
            string[] parts = id[8..].Split('/');
            if (parts.Length == 4 && parts.Take(3).All(p => Guid.TryParseExact(p, "N", out var g) && g != Guid.Empty)
                && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int f) && f >= 0 && f < 65535
                && f.ToString(CultureInfo.InvariantCulture) == parts[3])
                return 2;
        }
        if (id.StartsWith("clip:action:", StringComparison.Ordinal) &&
            Guid.TryParseExact(id[12..], "N", out var a) && a != Guid.Empty) return 3;
        if (id.StartsWith("clip:sprite:", StringComparison.Ordinal) &&
            id.Length > 12 && id.EndsWith(".png", StringComparison.Ordinal)) return 3;
        throw new InvalidDataException("无法识别的记录身份。");
    }

    private static void ExactProperties(JsonElement obj, params string[] expected)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new InvalidDataException("审阅文件对象无效。");
        var names = obj.EnumerateObject().Select(p => p.Name).ToArray();
        if (names.Length != expected.Length || !names.ToHashSet(StringComparer.Ordinal).SetEquals(expected))
            throw new InvalidDataException("审阅文件存在缺失、重复或未知属性。");
    }

    private static string ReadString(JsonElement obj, string name, int max)
    {
        var value = obj.GetProperty(name);
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not string s ||
            s.Length == 0 || s.Length > max || s.Any(char.IsControl))
            throw new InvalidDataException("审阅文件字符串无效：" + name);
        return s;
    }

    // Parse into a new map, then replace only after the whole file validates.
    internal void Load(string path)
    {
        byte[] bytes = SpriteTimelineResearchInput.ReadBoundedFile(path, ByteLimit);
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
        var root = doc.RootElement;
        ExactProperties(root, "Schema", "Entries");
        if (ReadString(root, "Schema", 64) != Schema)
            throw new InvalidDataException("不支持的原值审阅版本。");
        var list = root.GetProperty("Entries");
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > RecordLimit)
            throw new InvalidDataException("审阅文件记录数量超限。");
        var next = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateArray())
        {
            ExactProperties(item, "Identity", "Context", "Label", "Words");
            string id = ReadString(item, "Identity", 2048);
            string context = ReadString(item, "Context", 64);
            string label = ReadString(item, "Label", 4096);
            if (context.Length != 64 || context.Any(c => !Uri.IsHexDigit(c)) || context != context.ToLowerInvariant())
                throw new InvalidDataException("审阅上下文摘要无效。");
            var words = item.GetProperty("Words");
            if (words.ValueKind != JsonValueKind.Array || words.GetArrayLength() != WordCount(id) ||
                words.EnumerateArray().Any(w => w.ValueKind != JsonValueKind.String))
                throw new InvalidDataException("原值字段数量或类型无效。");
            var normalized = Normalize(words.EnumerateArray().Select(w => w.GetString()!).ToArray(), WordCount(id));
            if (!next.TryAdd(id, new(id, context, label, normalized)))
                throw new InvalidDataException("重复的原值绑定身份。");
        }
        entries = next;
    }

    // A partial review is worth saving, but can never be reported complete.
    // Always create a new target; preserve old ledger and project/atlas bytes.
    internal void SaveNew(string path)
    {
        if (!path.EndsWith(".wc4raw.json", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(path) || Directory.Exists(path))
            throw new InvalidDataException("请选择新的 .wc4raw.json 文件。");
        if (entries.Count > RecordLimit) throw new InvalidDataException("审阅文件记录数量超限；请先清除旧记录。");
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            Schema,
            Entries = entries.Values.OrderBy(e => e.Identity, StringComparer.Ordinal)
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        if (bytes.Length > ByteLimit) throw new InvalidDataException("审阅文件大小超限。");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool owned = false;
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                f.Write(bytes);
                f.Flush(true);
            }
            if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(temp)))
                throw new IOException("审阅文件写入校验失败。");
            File.Move(temp, path, false);
        }
        finally { if (owned && File.Exists(temp)) File.Delete(temp); }
    }
}

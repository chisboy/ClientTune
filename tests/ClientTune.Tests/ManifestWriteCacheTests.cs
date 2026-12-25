using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClientTune.Core;
using Xunit;

namespace ClientTune.Tests;

/// <summary>增量写出器必须与整份清单的一次性序列化逐字节一致，否则会改变持久化格式。</summary>
public sealed class ManifestWriteCacheTests
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static QuarantineEntry Entry(int i, string suffix = "") => new()
    {
        EntryId = $"entry-{i}-{Guid.NewGuid()}",
        ItemId = i % 2 == 0 ? "logs.game" : "addon.feedback",
        DisplayName = i % 3 == 0 ? $"中文名称 {i} “引号” \\ 反斜杠{suffix}" : $"name-{i}{suffix}",
        Tier = i % 4,
        OriginalPath = $"D:\\游戏\\英雄联盟\\Game\\Logs\\目录 {i}\\文件 {i}.log",
        QuarantineRelativePath = i % 5 == 0 ? $"payload/dir {i}/sub" : $"payload/logs.game/文件 {i}.log",
        Kind = i % 5 == 0 ? "directory" : "file",
        Bytes = i * 1024L,
        Sha256 = i % 5 == 0 ? string.Empty : new string('a', 64),
        Restorable = true,
        RestoredAt = null,
    };

    private static QuarantineManifest NewManifest(params QuarantineEntry[] entries) => new()
    {
        SchemaVersion = QuarantineStore.CurrentSchemaVersion,
        OperationId = "op-中文-\"q\"",
        CreatedAt = DateTimeOffset.Parse("2026-01-02T03:04:05+08:00"),
        MachineRootVolume = "D:\\",
        GameRoot = "D:\\游戏\\英雄联盟",
        Entries = new List<QuarantineEntry>(entries),
    };

    private static void AssertByteIdentical(QuarantineManifest manifest, byte[] actual)
    {
        byte[] expected = JsonSerializer.SerializeToUtf8Bytes(manifest, Opts);
        Assert.Equal(expected, actual);
        Assert.Equal(expected, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, Opts)));
    }

    [Fact]
    public void Compose_EmptyManifest_IsByteIdentical()
    {
        var manifest = NewManifest();
        var cache = new ManifestWriteCache(manifest);
        AssertByteIdentical(manifest, cache.Compose());
    }

    [Fact]
    public void Compose_AfterEachAppend_IsByteIdenticalToFullSerialization()
    {
        var manifest = NewManifest();
        var cache = new ManifestWriteCache(manifest);
        AssertByteIdentical(manifest, cache.Compose());
        for (int i = 0; i < 12; i++)
        {
            manifest.Entries.Add(Entry(i));
            AssertByteIdentical(manifest, cache.Compose());
        }
        // 追加后再次序列化，确认缓存命中路径与首次序列化路径输出一致。
        AssertByteIdentical(manifest, cache.Compose());
    }

    [Fact]
    public void Compose_EscapedAndUnicodeValues_AreByteIdentical()
    {
        var entries = new List<QuarantineEntry>
        {
            Entry(0, " 😀 <tag> & 'x' \t tab \u0001"),
            Entry(1, " \"quoted\" \\\\ double"),
            new() { EntryId = "d", ItemId = "addon.feedback", DisplayName = "😀 空目录", Tier = 2, OriginalPath = "D:\\游戏\\反馈", QuarantineRelativePath = "payload/addon.feedback/反馈", Kind = "directory", Bytes = 0, Sha256 = string.Empty },
        };
        var manifest = NewManifest(entries.ToArray());
        var cache = new ManifestWriteCache(manifest);
        AssertByteIdentical(manifest, cache.Compose());
    }

    [Fact]
    public void Compose_EntriesRemovedAfterAppend_StillMatchesFullSerialization()
    {
        var manifest = NewManifest();
        var cache = new ManifestWriteCache(manifest);
        for (int i = 0; i < 5; i++) { manifest.Entries.Add(Entry(i)); cache.Compose(); }
        manifest.Entries.RemoveRange(2, 2);
        AssertByteIdentical(manifest, cache.Compose());
        manifest.Entries.Clear();
        AssertByteIdentical(manifest, cache.Compose());
    }
}

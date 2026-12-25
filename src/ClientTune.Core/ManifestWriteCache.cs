using System.Text.Json;

namespace ClientTune.Core;

/// <summary>执行阶段的清单增量写出器：每次落盘仍原子重写完整 manifest.json，字节内容与落盘时机不变；仅对新增条目序列化一次，其余复用首次序列化的 UTF-8 片段。只适用于只追加条目的执行会话；恢复、回滚等会改动既有条目的路径仍走 SaveManifestAtomic 全量序列化。</summary>
internal sealed class ManifestWriteCache
{
    private static readonly byte[] EntriesMarker = "\"entries\": []"u8.ToArray();
    private static readonly byte[] EntryIndent = "    "u8.ToArray();
    private static readonly byte[] ClosingBracket = "  ]"u8.ToArray();

    private readonly QuarantineManifest _manifest;
    private readonly byte[] _prefix;   // 到 "entries": [ 为止（含 [）
    private readonly byte[] _suffix;   // ] 之后的换行与 }
    private readonly byte[] _newLine;
    private readonly Dictionary<QuarantineEntry, byte[]> _entries = new(ReferenceEqualityComparer.Instance);

    public ManifestWriteCache(QuarantineManifest manifest)
    {
        _manifest = manifest;
        // 以空清单经同一序列化器输出的字节为骨架，换行序列与字段布局由 System.Text.Json 决定，不手写字段。
        var skeleton = new QuarantineManifest
        {
            SchemaVersion = manifest.SchemaVersion,
            OperationId = manifest.OperationId,
            CreatedAt = manifest.CreatedAt,
            MachineRootVolume = manifest.MachineRootVolume,
            GameRoot = manifest.GameRoot,
            Entries = new List<QuarantineEntry>(),
        };
        byte[] template = JsonSerializer.SerializeToUtf8Bytes(skeleton, QuarantineStore.ManifestJsonOptions);
        int marker = template.AsSpan().IndexOf(EntriesMarker);
        if (marker < 0) throw new InvalidOperationException("清单骨架缺少 entries 字段");
        int openBracket = marker + EntriesMarker.Length - 2; // [] 中 [ 的位置
        _prefix = template.AsSpan(0, openBracket + 1).ToArray();
        _suffix = template.AsSpan(openBracket + 2).ToArray();
        int nl = 1;
        while (nl < template.Length && (template[nl] == (byte)'\r' || template[nl] == (byte)'\n')) nl++;
        _newLine = template.AsSpan(1, nl - 1).ToArray();
    }

    /// <summary>返回与 JsonSerializer.SerializeToUtf8Bytes(manifest) 逐字节一致的当前清单。</summary>
    public byte[] Compose()
    {
        var list = _manifest.Entries;
        using var ms = new MemoryStream(4096);
        ms.Write(_prefix);
        if (list.Count == 0)
        {
            ms.WriteByte((byte)']');
        }
        else
        {
            ms.Write(_newLine);
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) { ms.WriteByte((byte)','); ms.Write(_newLine); }
                ms.Write(GetIndentedEntry(list[i]));
            }
            ms.Write(_newLine);
            ms.Write(ClosingBracket);
        }
        ms.Write(_suffix);
        return ms.ToArray();
    }

    private byte[] GetIndentedEntry(QuarantineEntry entry)
    {
        if (_entries.TryGetValue(entry, out byte[]? cached)) return cached;
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(entry, QuarantineStore.ManifestJsonOptions);
        // 条目对象缩进为第 2 层：在单对象序列化结果的每行前补 4 个空格。
        var indented = new byte[EntryIndent.Length + raw.Length + CountNewLines(raw) * EntryIndent.Length];
        int w = 0;
        EntryIndent.CopyTo(indented, 0);
        w += EntryIndent.Length;
        for (int i = 0; i < raw.Length; i++)
        {
            indented[w++] = raw[i];
            if (raw[i] == _newLine[0] && i + _newLine.Length <= raw.Length && raw.AsSpan(i, _newLine.Length).SequenceEqual(_newLine))
            {
                // 原样复制换行序列（CRLF 或 LF），再为新行补条目缩进。
                for (int k = 1; k < _newLine.Length; k++) indented[w++] = raw[i + k];
                i += _newLine.Length - 1;
                if (i + 1 < raw.Length) // 末尾无换行；仅当换行后还有内容时补缩进
                {
                    EntryIndent.CopyTo(indented, w);
                    w += EntryIndent.Length;
                }
            }
        }
        byte[] result = w == indented.Length ? indented : indented.AsSpan(0, w).ToArray();
        _entries[entry] = result;
        return result;
    }

    private int CountNewLines(byte[] raw)
    {
        int count = 0;
        for (int i = 0; i + _newLine.Length <= raw.Length; i++)
        {
            if (raw.AsSpan(i, _newLine.Length).SequenceEqual(_newLine)) { count++; i += _newLine.Length - 1; }
        }
        return count;
    }
}

using System.IO.Enumeration;

namespace ClientTune.Core;

/// <summary>只读扫描器：不跟随重解析点，不执行任何写入；按条目聚合字节数与文件数。</summary>
public sealed class Scanner : IScanner
{
    private readonly IPathPolicy _policy;

    public Scanner(IPathPolicy policy)
    {
        _policy = policy;
    }

    public Task<IReadOnlyList<ScannedItem>> ScanAsync(string root, IEnumerable<CleanItemDefinition> items, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var list = items.ToList();
        return Task.Run(() => ScanCore(root, list, progress, ct), ct);
    }

    private sealed class TreeStats
    {
        public long Bytes;
        public int Files;
        public bool PermissionLimited;
        public bool SawReparse;
        public int NotableSkips;
        public readonly List<string> Notes = new();
        public void Note(string text, int cap = 4)
        {
            if (Notes.Count < cap) Notes.Add(text);
        }
    }

    private IReadOnlyList<ScannedItem> ScanCore(string root, List<CleanItemDefinition> defs, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var results = new List<ScannedItem>();
        string? normRoot = _policy.NormalizeRoot(root);
        int total = defs.Count;
        int done = 0;
        foreach (var def in defs)
        {
            ct.ThrowIfCancellationRequested();
            var item = normRoot == null ? NotFound(def, "游戏根无效") : ScanOne(def, normRoot, ct);
            results.Add(item);
            done++;
            progress?.Report(new ScanProgress(done, total, def.Id));
        }
        return results;
    }

    private static ScannedItem NotFound(CleanItemDefinition def, string? note, bool permissionLimited = false)
        => new(def, string.Empty, 0, 0, false, !def.IsProtected && def.Kind != CleanActionKind.ReplaceWithPlaceholder, permissionLimited, note) { DisplayPath = def.RelativePath };

    private ScannedItem ScanOne(CleanItemDefinition def, string root, CancellationToken ct)
    {
        var targets = _policy.GetTargetPaths(def, root);
        string display = def.RelativePath;
        string fullJoin = string.Join("; ", targets);
        bool supported = !def.IsProtected && def.Kind != CleanActionKind.ReplaceWithPlaceholder;
        if (targets.Count == 0) return NotFound(def, "条目的目标路径无效") with { DisplayPath = display };

        switch (def.Kind)
        {
            case CleanActionKind.MoveSingleFile:
            {
                string path = targets[0];
                if (!File.Exists(path)) return NotFound(def, null) with { DisplayPath = display };
                if (_policy.IsReparsePoint(path)) return NotFound(def, "目标文件是重解析点，已跳过") with { DisplayPath = display };
                var verdict = _policy.Evaluate(def, path, root);
                if (!verdict.Allowed) return NotFound(def, verdict.Message) with { DisplayPath = display };
                try
                {
                    long len = new FileInfo(path).Length;
                    return new ScannedItem(def, fullJoin, len, 1, true, supported, false, null) { DisplayPath = display };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return NotFound(def, "文件属性读取失败，按拒绝处理：" + ex.Message, true) with { DisplayPath = display };
                }
            }
            case CleanActionKind.DeleteMatchingFiles:
            {
                var stats = new TreeStats();
                bool sawDir = false;
                foreach (var dir in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Directory.Exists(dir)) continue;
                    if (_policy.IsReparsePoint(dir)) { stats.SawReparse = true; stats.Note($"重解析点不进入：{dir}"); continue; }
                    var dv = _policy.Evaluate(def, dir, root);
                    if (!dv.Allowed) { stats.Note(dv.Message); continue; }
                    sawDir = true;
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                        {
                            ct.ThrowIfCancellationRequested();
                            string name = Path.GetFileName(f);
                            if (string.IsNullOrEmpty(def.SearchPattern) || !FileSystemName.MatchesSimpleExpression(def.SearchPattern, name, ignoreCase: true)) continue;
                            if (_policy.IsReparsePoint(f)) { stats.SawReparse = true; stats.Note($"重解析点文件不处理：{name}"); continue; }
                            var v = _policy.Evaluate(def, f, root);
                            if (!v.Allowed) { stats.NotableSkips++; stats.Note($"{name}：{v.Message}"); continue; }
                            try { stats.Bytes += new FileInfo(f).Length; stats.Files++; }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stats.PermissionLimited = true; stats.Note($"文件属性读取失败：{name}"); }
                        }
                    }
                    catch (UnauthorizedAccessException) { stats.PermissionLimited = true; stats.Note($"权限不足，可能低估：{dir}"); }
                    catch (IOException ex) { stats.Note($"枚举失败：{ex.Message}"); }
                }
                if (!sawDir || stats.Files == 0)
                {
                    string? note = stats.Notes.Count > 0 ? string.Join("；", stats.Notes) : null;
                    return NotFound(def, note, stats.PermissionLimited) with { DisplayPath = display };
                }
                return new ScannedItem(def, fullJoin, stats.Bytes, stats.Files, true, supported, stats.PermissionLimited, JoinNotes(stats)) { DisplayPath = display };
            }
            default:
            {
                var stats = new TreeStats();
                bool foundDir = false;
                foreach (var dir in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Directory.Exists(dir)) continue;
                    if (_policy.IsReparsePoint(dir)) { stats.SawReparse = true; stats.Note($"重解析点不进入：{dir}"); continue; }
                    if (!def.IsProtected)
                    {
                        var dv = _policy.Evaluate(def, dir, root);
                        if (!dv.Allowed) { stats.Note(dv.Message); continue; }
                    }
                    foundDir = true;
                    MeasureTree(def, dir, root, stats, ct);
                }
                bool filesOnly = def.Kind is CleanActionKind.DeleteContentsKeepDirectory or CleanActionKind.DeleteFilesRecursiveKeepTree;
                bool exists = filesOnly ? foundDir && stats.Files > 0 : foundDir;
                if (!exists)
                {
                    string? note = stats.Notes.Count > 0 ? JoinNotes(stats) : null;
                    return NotFound(def, note, stats.PermissionLimited) with { DisplayPath = display };
                }
                return new ScannedItem(def, fullJoin, stats.Bytes, stats.Files, true, supported, stats.PermissionLimited, JoinNotes(stats)) { DisplayPath = display };
            }
        }
    }

    private static string? JoinNotes(TreeStats stats)
    {
        if (stats.Notes.Count == 0) return null;
        string s = string.Join("；", stats.Notes);
        if (stats.NotableSkips > stats.Notes.Count) s += $"；等共 {stats.NotableSkips} 项被否决";
        return s;
    }

    private void MeasureTree(CleanItemDefinition def, string dir, string root, TreeStats stats, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string cur = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(cur).ToList(); }
            catch (UnauthorizedAccessException) { stats.PermissionLimited = true; stats.Note($"权限不足，可能低估：{cur}"); continue; }
            catch (IOException ex) { stats.Note($"枚举失败：{ex.Message}"); continue; }
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                FileAttributes? maybeAttrs = _policy.TryGetAttributes(e);
                if (!maybeAttrs.HasValue)
                {
                    // INV-03：属性读取失败一律按拒绝处理并计数，不静默跳过。
                    stats.PermissionLimited = true; stats.SawReparse = true; stats.Note($"属性读取失败，按拒绝处理：{e}");
                    continue;
                }
                FileAttributes attrs = maybeAttrs.Value;
                if ((attrs & FileAttributes.ReparsePoint) != 0) { stats.SawReparse = true; stats.Note($"重解析点不进入：{Path.GetFileName(e)}"); continue; }
                if ((attrs & FileAttributes.Directory) != 0) { stack.Push(e); continue; }
                // 受保护研究项仅只读测量体量用于展示，永不进入清理计划。
                var v = def.IsProtected ? ProtectionVerdict.Allow() : _policy.Evaluate(def, e, root);
                if (!v.Allowed) { stats.NotableSkips++; stats.Note($"{Path.GetFileName(e)}：{v.Message}"); continue; }
                try { stats.Bytes += new FileInfo(e).Length; stats.Files++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stats.PermissionLimited = true; stats.Note($"文件属性读取失败，按拒绝处理：{Path.GetFileName(e)}"); }
            }
        }
    }
}


using System.IO.Enumeration;

namespace ClientTune.Core;

/// <summary>按计划逐条执行清理：所有动作均为移入隔离区；单文件失败不中断整体；可取消；取消或失败只报告真实结果。</summary>
public sealed class CleanExecutor : ICleanExecutor
{
    private readonly IPathPolicy _policy;
    private readonly TimeProvider _time;

    public CleanExecutor(IPathPolicy policy, TimeProvider? time = null)
    {
        _policy = policy;
        _time = time ?? TimeProvider.System;
    }

    public Task<CleanReport> ExecuteAsync(CleanPlan plan, CleanExecutionOptions options, IProgress<ExecutionProgress>? progress = null, CancellationToken ct = default)
        => Task.Run(() => new Run(_policy, _time, plan, options, progress, ct).Execute(), CancellationToken.None);

    private sealed class ManifestWriteFailureException : Exception
    {
        public ManifestWriteFailureException(Exception inner) : base("清单写入失败", inner) { }
    }

    private sealed class EntryAcc
    {
        public long MovedBytes;
        public int MovedFiles;
        public int FailedFiles;
        public string? FirstError;
        public string? FirstCategory;
        public bool EntryCancelled;
        public int ProtectedSkips;
        public int OtherSkips;
        public int OccupiedSkips;
        public int EmptyDirRecords;
    }

    private sealed class Run
    {
        private readonly IPathPolicy _policy;
        private readonly TimeProvider _time;
        private readonly CleanPlan _plan;
        private readonly CleanExecutionOptions _options;
        private readonly IProgress<ExecutionProgress>? _progress;
        private readonly CancellationToken _ct;
        private readonly QuarantineStore _store;
        private readonly List<ItemResult> _results = new();
        private readonly string _opId = Guid.NewGuid().ToString();
        private readonly string _root;
        private string? _normRoot;
        private bool _clientRunning;
        private QuarantineStore.SessionHandle? _session;
        private QuarantineManifest? _manifest;
        private ManifestWriteCache? _manifestCache;
        private bool _sessionFailed;
        private string? _sessionFailureMessage;

        public Run(IPathPolicy policy, TimeProvider time, CleanPlan plan, CleanExecutionOptions options, IProgress<ExecutionProgress>? progress, CancellationToken ct)
        {
            _policy = policy;
            _time = time;
            _plan = plan;
            _options = options;
            _progress = progress;
            _ct = ct;
            _store = options.Store;
            _root = plan.RootPath;
        }

        public CleanReport Execute()
        {
            var started = _time.GetUtcNow();
            _normRoot = _policy.NormalizeRoot(_root);
            bool rootOk = _normRoot != null && Directory.Exists(_normRoot);
            try { _clientRunning = (_options.ProcessGuard?.ListRelatedProcesses().Count ?? 0) > 0; }
            catch (Exception) { _clientRunning = true; } // 运行状态未知时，对 Tier 2/3 保守拒绝

            IDisposable? writerLock = null;
            bool lockFailed = false;
            if (rootOk)
            {
                try { writerLock = _store.AcquireWriterLock(); }
                catch (QuarantineBusyException ex)
                {
                    lockFailed = true;
                    foreach (var pe in _plan.Entries)
                        AddItem(pe.Definition, TargetText(pe), ItemState.Failed, 0, FailureCategories.Other, ex.Message, null);
                }
            }
            if (rootOk && !lockFailed)
            {
                try { RunEntries(); }
                finally { writerLock?.Dispose(); }
            }
            var ended = _time.GetUtcNow();
            long succeeded = _results.LongCount(r => r.IsItemLevel && r.State == ItemState.Succeeded);
            long failed = _results.LongCount(r => r.IsItemLevel && r.State == ItemState.Failed);
            long freed = _results.Where(r => r.IsItemLevel).Sum(r => r.Bytes);
            bool cancelled = _ct.IsCancellationRequested || _results.Any(r => r.IsItemLevel && r.State == ItemState.Cancelled);
            return new CleanReport(_opId, started, ended, succeeded + failed, succeeded, failed, freed, _results, cancelled, _session?.SessionId, _store.RootPath);
        }

        private void RunEntries()
        {
            var entries = _plan.Entries;
            int total = entries.Count;
            for (int i = 0; i < total; i++)
            {
                var pe = entries[i];
                var def = pe.Definition;
                if (_sessionFailed)
                {
                    AddItem(def, TargetText(pe), ItemState.Cancelled, 0, null, "清单写入失败，本次操作已回滚并中止", null);
                    continue;
                }
                if (_ct.IsCancellationRequested)
                {
                    AddItem(def, TargetText(pe), ItemState.Cancelled, 0, null, "已取消，未处理", null);
                    continue;
                }
                if (_normRoot == null || !Directory.Exists(_normRoot))
                {
                    AddItem(def, TargetText(pe), ItemState.SkippedOutOfRoot, 0, null, "游戏根不存在或无效", null);
                    continue;
                }
                if (def.IsProtected)
                {
                    AddSkip(def, TargetText(pe), ItemState.SkippedProtected, "受保护的研究项，不执行");
                    continue;
                }
                if (def.Kind == CleanActionKind.ReplaceWithPlaceholder)
                {
                    AddSkip(def, TargetText(pe), ItemState.SkippedNotAllowed, "占位文件方案默认不启用");
                    continue;
                }
                if (def.Tier >= RiskTier.TencentAddons && _clientRunning)
                {
                    AddSkip(def, TargetText(pe), ItemState.SkippedNotAllowed, "客户端或相关进程正在运行，Tier 2/3 不执行；请先退出");
                    continue;
                }
                _options.Log.Info("execute", $"开始处理条目 {def.Id}", def.Id);
                ProcessEntry(pe);
                _progress?.Report(new ExecutionProgress(i + 1, total, def.Id, null, 0));
            }
        }

        private static string TargetText(PlannedEntry pe) => pe.TargetPaths.Count == 0 ? pe.Definition.RelativePath : string.Join("; ", pe.TargetPaths);

        private void AddItem(CleanItemDefinition def, string path, ItemState state, long bytes, string? category, string? message, string? entryId)
        {
            _results.Add(new ItemResult(def.Id, path, state, bytes, category, message, entryId) { IsItemLevel = true });
        }

        private void AddSkip(CleanItemDefinition def, string path, ItemState state, string message)
        {
            _results.Add(new ItemResult(def.Id, path, state, 0, null, message, null) { IsItemLevel = false });
        }

        private void RecordFailed(EntryAcc acc, string path, string category, string message)
        {
            acc.FailedFiles++;
            acc.FirstCategory ??= category;
            acc.FirstError ??= $"{path}：{message}";
            _results.Add(new ItemResult(_currentItemId ?? string.Empty, path, ItemState.Failed, 0, category, message, null) { IsItemLevel = false });
        }

        private string? _currentItemId;
        private CleanItemDefinition? _currentDefinition;

        private void SkipOccupied(EntryAcc acc, string path, string message)
        {
            acc.OccupiedSkips++;
            // 复用当前条目定义，避免为被占用的文件临时构造仅含 Id 的占位定义。
            AddSkip(_currentDefinition ?? new CleanItemDefinition(_currentItemId ?? string.Empty, string.Empty, string.Empty, RiskTier.LogsAndTemp, CleanActionKind.MoveSingleFile, string.Empty, null, true, false, string.Empty, string.Empty), path, ItemState.SkippedOccupied, message);
        }

        private void ProcessEntry(PlannedEntry pe)
        {
            var def = pe.Definition;
            _currentItemId = def.Id;
            _currentDefinition = def;
            var acc = new EntryAcc();
            try
            {
                if (pe.TargetPaths.Count == 0)
                {
                    AddSkip(def, def.RelativePath, ItemState.SkippedNotAllowed, "条目的目标路径无效或越出允许范围");
                    return;
                }
                switch (def.Kind)
                {
                    case CleanActionKind.MoveSingleFile:
                    {
                        string file = pe.TargetPaths[0];
                        if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; break; }
                        if (!File.Exists(file)) { AddSkip(def, file, ItemState.SkippedMissing, "文件不存在"); break; }
                        if (_policy.IsReparsePoint(file)) { AddSkip(def, file, ItemState.SkippedReparsePoint, "目标文件是重解析点，跳过"); break; }
                        string baseDir = Path.GetDirectoryName(file) ?? _normRoot!;
                        TryMoveFile(def, baseDir, file, acc);
                        break;
                    }
                    case CleanActionKind.DeleteMatchingFiles:
                    {
                        foreach (var dir in pe.TargetPaths)
                        {
                            if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; break; }
                            if (!Directory.Exists(dir)) { AddSkip(def, dir, ItemState.SkippedMissing, "目录不存在"); continue; }
                            if (_policy.IsReparsePoint(dir)) { AddSkip(def, dir, ItemState.SkippedReparsePoint, "目录是重解析点，不进入"); continue; }
                            var dv = _policy.Evaluate(def, dir, _normRoot!);
                            if (!dv.Allowed) { AddSkip(def, dir, dv.DenyState, dv.Message); continue; }
                            List<string> files;
                            try { files = Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly).ToList(); }
                            catch (UnauthorizedAccessException ex) { RecordFailed(acc, dir, FailureCategories.PermissionDenied, "无法枚举目录：" + ex.Message); continue; }
                            catch (IOException ex) { RecordFailed(acc, dir, FailureCategories.Other, "无法枚举目录：" + ex.Message); continue; }
                            foreach (var f in files)
                            {
                                if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; break; }
                                string name = Path.GetFileName(f);
                                if (string.IsNullOrEmpty(def.SearchPattern) || !FileSystemName.MatchesSimpleExpression(def.SearchPattern, name, ignoreCase: true)) continue;
                                if (_policy.IsReparsePoint(f)) { AddSkip(def, f, ItemState.SkippedReparsePoint, "文件是重解析点，跳过"); continue; }
                                TryMoveFile(def, _normRoot!, f, acc);
                            }
                        }
                        break;
                    }
                    default:
                    {
                        foreach (var dir in pe.TargetPaths)
                        {
                            if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; break; }
                            if (!Directory.Exists(dir)) { AddSkip(def, dir, ItemState.SkippedMissing, "目录不存在"); continue; }
                            if (_policy.IsReparsePoint(dir)) { AddSkip(def, dir, ItemState.SkippedReparsePoint, "目录是重解析点，不进入"); continue; }
                            var dv = _policy.Evaluate(def, dir, _normRoot!);
                            if (!dv.Allowed) { AddSkip(def, dir, dv.DenyState, dv.Message); continue; }
                            // keepTree 条目（WeGame 日志型）只移走文件，保留整棵目录树。
                            Walk(def, dir, dir, acc, keepTree: def.Kind == CleanActionKind.DeleteFilesRecursiveKeepTree);
                            // 整目录移入隔离区或整目录清空型：搬空后移除已空的基目录；仅清空内容的条目保留基目录本身。
                            if ((def.Kind == CleanActionKind.DeleteDirectoryTree || def.Kind == CleanActionKind.MoveSingleDirectory) && !_ct.IsCancellationRequested && !acc.EntryCancelled)
                            {
                                TryDeleteEmptyDirectory(dir, acc);
                            }
                        }
                        break;
                    }
                }
            }
            catch (ManifestWriteFailureException mf)
            {
                HandleManifestFailure(acc, mf);
            }
            finally
            {
                _currentItemId = null;
                _currentDefinition = null;
            }

            // 条目级结果仅计 Succeeded / Failed / Cancelled
            string itemPath = TargetText(pe);
            if (acc.FailedFiles > 0)
            {
                string msg = acc.MovedFiles > 0 ? $"{acc.MovedFiles} 个文件已隔离，{acc.FailedFiles} 个文件失败：{acc.FirstError}" : $"{acc.FailedFiles} 个文件失败：{acc.FirstError}";
                if (acc.ProtectedSkips + acc.OtherSkips + acc.OccupiedSkips > 0) msg += $"；另有 {acc.ProtectedSkips + acc.OtherSkips + acc.OccupiedSkips} 项被跳过";
                AddItem(def, itemPath, ItemState.Failed, acc.MovedBytes, acc.FirstCategory ?? FailureCategories.Other, msg, null);
            }
            else if (acc.EntryCancelled)
            {
                string msg = acc.MovedFiles > 0 ? $"已取消；取消前已隔离 {acc.MovedFiles} 个文件（可在恢复中心还原）" : "已取消，未移动任何文件";
                AddItem(def, itemPath, ItemState.Cancelled, acc.MovedBytes, null, msg, null);
            }
            else if (acc.MovedFiles > 0)
            {
                string? msg = acc.ProtectedSkips + acc.OtherSkips + acc.OccupiedSkips > 0 ? $"已隔离 {acc.MovedFiles} 个文件；另有 {acc.ProtectedSkips + acc.OtherSkips + acc.OccupiedSkips} 项被跳过（受保护/不允许/被占用）" : null;
                AddItem(def, itemPath, ItemState.Succeeded, acc.MovedBytes, null, msg, null);
            }
            else if (_sessionFailed)
            {
                AddItem(def, itemPath, ItemState.Failed, 0, FailureCategories.Other, _sessionFailureMessage ?? "清单写入失败，本次操作已回滚", null);
            }
            // 没有任何可移动文件（全部跳过或本来为空）：不产生条目级成功/失败计数。
        }

        private static bool IsOccupied(IOException ex)
        {
            int code = ex.HResult & 0xFFFF;
            return code == 32 || code == 33; // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION
        }

        private bool EnsureSession(EntryAcc acc)
        {
            if (_session != null) return true;
            try
            {
                _session = _store.CreateSession(_normRoot!, _opId, _time.GetLocalNow());
                _manifest = _session.Manifest;
                _manifestCache = new ManifestWriteCache(_manifest);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or QuarantineFormatException)
            {
                RecordFailed(acc, _normRoot!, ex is UnauthorizedAccessException ? FailureCategories.PermissionDenied : FailureCategories.Other, "创建隔离会话失败：" + ex.Message);
                return false;
            }
        }

        private bool PersistOrThrow(EntryAcc acc, QuarantineEntry entry)
        {
            try
            {
                // 每次落盘仍原子重写完整 manifest.json，仅复用未变条目的序列化片段。
                QuarantineStore.SaveManifestAtomic(_session!.SessionDir, _manifest!, _manifestCache!);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _manifest!.Entries.Remove(entry);
                throw new ManifestWriteFailureException(ex);
            }
        }

        private void HandleManifestFailure(EntryAcc acc, ManifestWriteFailureException mf)
        {
            var problems = RollbackSession();
            _sessionFailed = true;
            _sessionFailureMessage = "清单写入失败，已回滚本次操作已移动项：" + mf.InnerException?.Message;
            // 撤销之前的成功计数：这些文件已移回原位。
            for (int i = 0; i < _results.Count; i++)
            {
                var r = _results[i];
                if (!r.IsItemLevel) continue;
                if (r.State == ItemState.Succeeded)
                    _results[i] = r with { State = ItemState.Failed, FailureCategory = FailureCategories.Other, Message = "清单写入失败，本次操作已回滚", Bytes = 0 };
                else if (r.Bytes != 0)
                    _results[i] = r with { Bytes = 0 };
            }
            string msg = _sessionFailureMessage;
            if (problems.Count > 0) msg += "；以下项回滚失败，需人工检查：" + string.Join("；", problems.Take(5));
            acc.FailedFiles++;
            acc.FirstCategory ??= FailureCategories.Other;
            acc.FirstError ??= msg;
            acc.MovedBytes = 0;
            acc.MovedFiles = 0;
            acc.EntryCancelled = false;
        }

        private List<string> RollbackSession()
        {
            var problems = new List<string>();
            if (_session == null || _manifest == null) return problems;
            for (int i = _manifest.Entries.Count - 1; i >= 0; i--)
            {
                var e = _manifest.Entries[i];
                if (e.RestoredAt != null) continue;
                string src = Path.Combine(_session.SessionDir, e.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (e.Kind == "directory")
                    {
                        if (Directory.Exists(src) && !Directory.Exists(e.OriginalPath))
                        {
                            string? p = Path.GetDirectoryName(e.OriginalPath);
                            if (p != null) Directory.CreateDirectory(p);
                            Directory.Move(src, e.OriginalPath);
                        }
                    }
                    else if (File.Exists(src) && !File.Exists(e.OriginalPath))
                    {
                        string? p = Path.GetDirectoryName(e.OriginalPath);
                        if (p != null) Directory.CreateDirectory(p);
                        File.Move(src, e.OriginalPath);
                    }
                    else if (File.Exists(src) && File.Exists(e.OriginalPath))
                    {
                        problems.Add($"{e.OriginalPath}：原位置已出现同名文件，隔离副本保留在 {src}");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{e.OriginalPath}：{ex.Message}");
                }
            }
            _manifest.Entries.RemoveAll(e => e.RestoredAt == null);
            try { QuarantineStore.SaveManifestAtomic(_session.SessionDir, _manifest); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add("回滚后的清单写入失败：" + ex.Message); }
            return problems;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static bool VerifyFile(string path, long expectedLength, string expectedHash, out string error)
        {
            error = string.Empty;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) { error = "目标文件不存在"; return false; }
                if (fi.Length != expectedLength) { error = "大小不一致"; return false; }
                string actual = QuarantineStore.HashFile(path);
                if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase)) { error = "SHA-256 不一致"; return false; }
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; return false; }
        }

        private void TryMoveFile(CleanItemDefinition def, string baseDir, string filePath, EntryAcc acc)
        {
            if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; return; }
            var verdict = _policy.Evaluate(def, filePath, _normRoot!);
            if (!verdict.Allowed)
            {
                AddSkip(def, filePath, verdict.DenyState, verdict.Message);
                if (verdict.DenyState == ItemState.SkippedProtected) acc.ProtectedSkips++; else acc.OtherSkips++;
                return;
            }
            long length;
            string hash;
            try
            {
                length = new FileInfo(filePath).Length;
                hash = QuarantineStore.HashFile(filePath, _ct);
            }
            catch (OperationCanceledException) { acc.EntryCancelled = true; return; }
            catch (UnauthorizedAccessException ex) { RecordFailed(acc, filePath, FailureCategories.PermissionDenied, "读取源文件失败：" + ex.Message); return; }
            catch (IOException ex)
            {
                if (IsOccupied(ex)) SkipOccupied(acc, filePath, "文件被占用，已跳过：" + ex.Message);
                else RecordFailed(acc, filePath, FailureCategories.Other, "读取源文件失败：" + ex.Message);
                return;
            }
            string rel = Path.GetRelativePath(baseDir, filePath);
            if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
            {
                AddSkip(def, filePath, ItemState.SkippedOutOfRoot, "文件不在条目目标目录内，拒绝处理");
                acc.OtherSkips++;
                return;
            }
            if (!EnsureSession(acc)) return;

            string destRel = "payload/" + def.Id + "/" + rel.Replace('\\', '/');
            string dest = Path.Combine(_session!.SessionDir, destRel.Replace('/', Path.DirectorySeparatorChar));
            string? destParent = Path.GetDirectoryName(dest);
            try
            {
                if (destParent != null) Directory.CreateDirectory(destParent);
                var attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
            }
            catch (UnauthorizedAccessException ex) { RecordFailed(acc, filePath, FailureCategories.PermissionDenied, "准备移动失败：" + ex.Message); return; }
            catch (IOException ex) { if (IsOccupied(ex)) SkipOccupied(acc, filePath, "文件被占用，已跳过：" + ex.Message); else RecordFailed(acc, filePath, FailureCategories.Other, "准备移动失败：" + ex.Message); return; }

            bool sameVolume = string.Equals(Path.GetPathRoot(filePath), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase);
            bool moved = false;
            if (sameVolume)
            {
                try
                {
                    File.Move(filePath, dest);
                    moved = true;
                }
                catch (UnauthorizedAccessException ex)
                {
                    RecordFailed(acc, filePath, FailureCategories.PermissionDenied, "同卷移动失败：" + ex.Message);
                    return;
                }
                catch (IOException ex)
                {
                    if (IsOccupied(ex)) { SkipOccupied(acc, filePath, "文件被占用，已跳过：" + ex.Message); return; }
                    if (!File.Exists(filePath)) { RecordFailed(acc, filePath, FailureCategories.Other, "同卷移动失败：" + ex.Message); return; }
                    // 其余 IO 错误降级为跨卷的复制—校验—删除流程
                }
            }
            if (!moved)
            {
                try
                {
                    File.Copy(filePath, dest, overwrite: false);
                    string verifyError;
                    if (!VerifyFile(dest, length, hash, out verifyError))
                    {
                        TryDelete(dest);
                        RecordFailed(acc, filePath, FailureCategories.Other, "复制到隔离区后校验失败：" + verifyError);
                        return;
                    }
                    try
                    {
                        File.Delete(filePath);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        TryDelete(dest);
                        RecordFailed(acc, filePath, FailureCategories.PermissionDenied, "校验通过但无法删除源文件：" + ex.Message);
                        return;
                    }
                    catch (IOException ex)
                    {
                        TryDelete(dest);
                        if (IsOccupied(ex)) SkipOccupied(acc, filePath, "文件被占用，已跳过：" + ex.Message);
                        else RecordFailed(acc, filePath, FailureCategories.Other, "校验通过但无法删除源文件：" + ex.Message);
                        return;
                    }
                }
                catch (UnauthorizedAccessException ex) { TryDelete(dest); RecordFailed(acc, filePath, FailureCategories.PermissionDenied, "复制到隔离区失败：" + ex.Message); return; }
                catch (IOException ex) { TryDelete(dest); if (IsOccupied(ex)) SkipOccupied(acc, filePath, "文件被占用，已跳过：" + ex.Message); else RecordFailed(acc, filePath, FailureCategories.Other, "复制到隔离区失败：" + ex.Message); return; }
            }
            else
            {
                // 同卷重命名后，再次校验隔离位置的大小与哈希（INV-11）。
                string verifyError;
                if (!VerifyFile(dest, length, hash, out verifyError))
                {
                    try { if (!File.Exists(filePath)) File.Move(dest, filePath); } catch (Exception) { }
                    RecordFailed(acc, filePath, FailureCategories.Other, "隔离后校验失败，已尝试放回原处：" + verifyError);
                    return;
                }
            }

            var entry = new QuarantineEntry
            {
                EntryId = Guid.NewGuid().ToString(),
                ItemId = def.Id,
                DisplayName = def.DisplayName,
                Tier = (int)def.Tier,
                OriginalPath = filePath,
                QuarantineRelativePath = destRel,
                Kind = "file",
                Bytes = length,
                Sha256 = hash,
                Restorable = true,
                RestoredAt = null,
            };
            _manifest!.Entries.Add(entry);
            PersistOrThrow(acc, entry);
            acc.MovedBytes += length;
            acc.MovedFiles++;
        }

        /// <summary>后序遍历目录树：文件按白名单与否决表逐个移入隔离区；不进入重解析点；原本为空的子目录保留可恢复记录。</summary>
        private void Walk(CleanItemDefinition def, string baseDir, string cur, EntryAcc acc, bool keepTree = false)
        {
            if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; return; }
            List<string> children;
            try { children = Directory.EnumerateFileSystemEntries(cur).ToList(); }
            catch (UnauthorizedAccessException ex) { RecordFailed(acc, cur, FailureCategories.PermissionDenied, "无法枚举目录：" + ex.Message); return; }
            catch (IOException ex) { RecordFailed(acc, cur, FailureCategories.Other, "无法枚举目录：" + ex.Message); return; }

            if (children.Count == 0)
            {
                if (!keepTree && !string.Equals(cur, baseDir, StringComparison.OrdinalIgnoreCase))
                {
                    RecordEmptyDirectory(def, baseDir, cur, acc);
                }
                return;
            }

            foreach (var child in children)
            {
                if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; break; }
                FileAttributes? maybeAttrs = _policy.TryGetAttributes(child);
                if (!maybeAttrs.HasValue)
                {
                    // INV-03：属性读取失败按拒绝处理并计数。
                    AddSkip(def, child, ItemState.SkippedProtected, "属性读取失败，按拒绝处理");
                    acc.ProtectedSkips++;
                    continue;
                }
                FileAttributes attrs = maybeAttrs.Value;
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    AddSkip(def, child, ItemState.SkippedReparsePoint, "重解析点不进入、不处理");
                    acc.OtherSkips++;
                    continue;
                }
                if ((attrs & FileAttributes.Directory) != 0)
                {
                    Walk(def, baseDir, child, acc, keepTree);
                    if (keepTree) continue;
                    if (_ct.IsCancellationRequested) { acc.EntryCancelled = true; continue; }
                    bool emptyNow;
                    try { emptyNow = !Directory.EnumerateFileSystemEntries(child).Any(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RecordFailed(acc, child, ex is UnauthorizedAccessException ? FailureCategories.PermissionDenied : FailureCategories.Other, "检查目录是否为空失败：" + ex.Message); continue; }
                    if (emptyNow) TryDeleteEmptyDirectory(child, acc);
                }
                else
                {
                    TryMoveFile(def, baseDir, child, acc);
                }
            }
        }

        private bool RecordEmptyDirectory(CleanItemDefinition def, string baseDir, string dirPath, EntryAcc acc)
        {
            if (!EnsureSession(acc)) return false;
            string rel = Path.GetRelativePath(baseDir, dirPath);
            string destRel = "payload/" + def.Id + "/" + rel.Replace('\\', '/');
            string dest = Path.Combine(_session!.SessionDir, destRel.Replace('/', Path.DirectorySeparatorChar));
            try { Directory.CreateDirectory(dest); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RecordFailed(acc, dirPath, ex is UnauthorizedAccessException ? FailureCategories.PermissionDenied : FailureCategories.Other, "创建空目录的隔离记录失败：" + ex.Message);
                return false;
            }
            var entry = new QuarantineEntry
            {
                EntryId = Guid.NewGuid().ToString(),
                ItemId = def.Id,
                DisplayName = def.DisplayName,
                Tier = (int)def.Tier,
                OriginalPath = dirPath,
                QuarantineRelativePath = destRel,
                Kind = "directory",
                Bytes = 0,
                Sha256 = string.Empty,
                Restorable = true,
                RestoredAt = null,
            };
            _manifest!.Entries.Add(entry);
            PersistOrThrow(acc, entry);
            acc.EmptyDirRecords++;
            return true;
        }

        private void TryDeleteEmptyDirectory(string dir, EntryAcc acc)
        {
            try
            {
                var attrs = File.GetAttributes(dir);
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(dir, attrs & ~FileAttributes.ReadOnly);
                Directory.Delete(dir, false);
            }
            catch (DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException ex) { RecordFailed(acc, dir, FailureCategories.PermissionDenied, "无法移除已清空的目录：" + ex.Message); }
            catch (IOException ex) { RecordFailed(acc, dir, FailureCategories.Other, "无法移除已清空的目录：" + ex.Message); }
        }
    }
}


using System.Text;
using System.Text.Json;
using ClientTune.Core;
using ClientTune.Infrastructure.Tuning;

namespace ClientTune.Infrastructure.Cli;

public sealed class CliServices
{
    public required IItemCatalog Catalog { get; init; }
    public required IRootDetector RootDetector { get; init; }
    public required IPathPolicy Policy { get; init; }
    public required IScanner Scanner { get; init; }
    public required IProcessGuard ProcessGuard { get; init; }
    public IItemCatalog? WeGameCatalog { get; init; }
    public IPathPolicy? WeGamePolicy { get; init; }
    public IRootDetector? WeGameRootDetector { get; init; }
    public IScanner? WeGameScanner { get; init; }
    public IProcessGuard? WeGameProcessGuard { get; init; }
    public required ISettingsStore SettingsStore { get; init; }
    public required IOperationLog Log { get; init; }
    public required QuarantineLocator Locator { get; init; }
    /// <summary>可选注入：兼容性标记存储（空则写真实 HKCU）；游戏设置属性存储（空则操作真实文件属性）。</summary>
    public ICompatibilityFlagStore? CompatibilityFlags { get; init; }
    public IFileAttributeStore? FileAttributeStore { get; init; }
    public TextWriter Out { get; init; } = Console.Out;
    public TextWriter Error { get; init; } = Console.Error;
    public string? LastReportPath { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

public sealed class CliProcessor
{
    private readonly CliServices _s;

    public CliProcessor(CliServices services) => _s = services;

    public int Run(string[] args)
    {
        var o = CommandLineOptions.Parse(args);
        if (o.Errors.Count > 0)
        {
            foreach (var e in o.Errors) _s.Error.WriteLine("参数错误：" + e);
            _s.Error.WriteLine("使用 --help 查看用法。");
            return 2;
        }
        if (o.Help) { _s.Out.WriteLine(CommandLineOptions.HelpText); return 0; }
        if (o.Version) { _s.Out.WriteLine($"{ToolInfo.Name} {ToolInfo.Version}"); return 0; }
        try
        {
            if (o.DisableFullscreenOptimizations) return RunDisableFullscreenOptimizations(o);
            if (o.LockGameSettings) return RunLockGameSettings(o);
            if (o.Report) return RunReport(o);
            if (o.RestoreSpecified) return RunRestore(o);
            return RunClean(o);
        }
        catch (Exception ex)
        {
            _s.Log.Error("cli", "未处理异常：" + ex.Message);
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = ex.Message, exitCode = 1 }));
            else _s.Error.WriteLine("错误：" + ex.Message);
            return 1;
        }
    }

    private static string FormatSize(long bytes) => SizeFormatter.Format(bytes);

    /// <summary>解析游戏根：--path 直接校验；否则自动检测（并列时不静默决定）。</summary>
    private DetectedRoot? ResolveRoot(CommandLineOptions o, IRootDetector detector, bool wegame, out RootEvidence evidence, out string? error)
    {
        error = null;
        string platformName = wegame ? "WeGame" : "英雄联盟";
        string sourceLabel = wegame ? "命令行 --wegame/--wpath" : "命令行 --path";
        if (o.GamePath != null)
        {
            var d = detector.TryResolve(o.GamePath, sourceLabel, out evidence);
            if (d == null)
            {
                error = $"路径未通过 {platformName} 四重硬特征校验：" + string.Join("；", evidence.Failures);
                return null;
            }
            return d;
        }
        var det = detector.Detect();
        if (det.Candidates.Count == 0)
        {
            evidence = new RootEvidence(false, false, false, false, new[] { "各来源均未找到通过四重硬特征校验的安装目录" });
            error = wegame ? "未找到 WeGame 安装目录；请用 --wegame --path=<WeGame 根> 或 --wpath=<WeGame 根> 指定。" : "未找到英雄联盟安装目录；请用 --path=<游戏根> 指定。";
            return null;
        }
        if (det.IsTie)
        {
            evidence = det.Best!.Evidence;
            error = $"找到多个 {platformName} 候选目录，均通过硬特征校验，无法自动选择；请用 {(wegame ? "--wegame --path=<WeGame 根>" : "--path=<游戏根>")} 指定。候选：" + string.Join("；", det.Candidates.Select(c => c.Path));
            return null;
        }
        evidence = det.Best!.Evidence;
        return det.Best;
    }

    private void EmitRootFailure(CommandLineOptions o, RootEvidence evidence, string error)
    {
        _s.Log.Error("cli", error);
        if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error, exitCode = 3, rootEvidence = RootEvidenceJson.From(evidence) }));
        else _s.Error.WriteLine(error);
    }

    // ---------------------------------------------------------------- 清理 / 预演

    private int RunClean(CommandLineOptions o)
    {
        bool execute = o.Apply && !o.DryRun;
        bool wegame = o.WeGame;
        var catalog = wegame ? _s.WeGameCatalog : _s.Catalog;
        var detector = wegame ? _s.WeGameRootDetector : _s.RootDetector;
        var scanner = wegame ? _s.WeGameScanner : _s.Scanner;
        var policy = wegame ? _s.WeGamePolicy : _s.Policy;
        var processGuard = wegame ? _s.WeGameProcessGuard : _s.ProcessGuard;
        if (catalog == null || detector == null || scanner == null || policy == null)
        {
            string missing = "当前环境没有可用的 WeGame 清理服务";
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = missing, exitCode = 1 })); else _s.Error.WriteLine(missing);
            return 1;
        }
        var detected = ResolveRoot(o, detector, wegame, out var evidence, out string? rootError);
        if (detected == null) { EmitRootFailure(o, evidence, rootError ?? "根校验失败"); return 3; }
        string root = detected.Path;
        var settings = _s.SettingsStore.Load();
        var scanned = scanner.ScanAsync(root, catalog.Items, null, CancellationToken.None).GetAwaiter().GetResult();
        string quarantineDisplay = _s.Locator.ResolveForDisplay(root, settings);

        var plannedEntries = new List<PlannedEntry>();
        foreach (var item in scanned)
        {
            var def = item.Definition;
            if (!item.Exists || !item.Supported) continue;
            if (def.Tier > RiskTier.CachesAndBackups) continue; // CLI 仅允许 Tier 0/1
            var targets = policy.GetTargetPaths(def, root);
            if (targets.Count == 0) continue;
            plannedEntries.Add(new PlannedEntry(def, targets, item.Bytes, item.FileCount));
        }
        var maxTier = plannedEntries.Count == 0 ? RiskTier.LogsAndTemp : plannedEntries.Max(e => e.Definition.Tier);
        var plan = new CleanPlan(root, plannedEntries, maxTier);

        if (!execute)
        {
            var model = BuildDryRunJson(detected, scanned, plan, quarantineDisplay, false, wegame ? "wegame" : "lol");
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(model));
            else WriteDryRunHuman(model, scanned);
            return 0;
        }

        // ---- 执行（仅 Tier 0/1）
        string quarantineRoot;
        try { quarantineRoot = _s.Locator.ResolveForExecution(root, settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _s.Log.Error("execute", "隔离区不可用：" + ex.Message, null, "QUARANTINE_UNAVAILABLE");
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = "隔离区不可用：" + ex.Message, exitCode = 4 }));
            else _s.Error.WriteLine("权限不足或隔离区不可用：" + ex.Message + "（未做任何更改）");
            return 4;
        }
        _s.Log.Info("execute", $"命令行执行开始：root={root} quarantine={quarantineRoot} planned={plan.Entries.Count}");
        var store = new QuarantineStore(quarantineRoot, _s.Policy, _s.Time, null, r => _s.RootDetector.ValidateRoot(r).Passed || _s.WeGameRootDetector?.ValidateRoot(r).Passed == true);
        var executor = new CleanExecutor(policy, _s.Time);
        var report = executor.ExecuteAsync(plan, new CleanExecutionOptions { Store = store, ProcessGuard = processGuard, Log = _s.Log }, null, CancellationToken.None).GetAwaiter().GetResult();
        var json = ExecutionReportJson.From(report);
        if (!string.IsNullOrEmpty(_s.LastReportPath))
        {
            try { WriteAtomic(_s.LastReportPath!, CliJson.Serialize(json)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _s.Log.Error("report", "写入最近报告失败：" + ex.Message); }
        }
        _s.Log.Info("execute", $"命令行执行结束：succeeded={report.Succeeded} failed={report.Failed} freed={report.FreedBytes}");
        if (o.Json) _s.Out.WriteLine(CliJson.Serialize(json));
        else WriteExecutionHuman(json);
        return ExitCodeFor(report);
    }

    private static int ExitCodeFor(CleanReport r)
    {
        if (r.Failed == 0) return 0;
        var failed = r.FailedItems;
        if (failed.Count > 0 && failed.All(f => f.FailureCategory == FailureCategories.PermissionDenied)) return 4;
        return 1;
    }

    private static void WriteAtomic(string path, string content) => AtomicFile.WriteAllText(path, content);

    private DryRunReportJson BuildDryRunJson(DetectedRoot detected, IReadOnlyList<ScannedItem> scanned, CleanPlan plan, string quarantineRoot, bool wouldExecute, string platform = "lol")
    {
        var plannedIds = new HashSet<string>(plan.Entries.Select(e => e.Definition.Id), StringComparer.OrdinalIgnoreCase);
        return new DryRunReportJson
        {
            Mode = wouldExecute ? "execute" : "dryrun",
            Platform = platform,
            Root = detected.Path,
            RootSource = detected.Source,
            RootEvidence = RootEvidenceJson.From(detected.Evidence),
            QuarantineRoot = quarantineRoot,
            WouldExecute = wouldExecute,
            GeneratedAt = _s.Time.GetLocalNow(),
            Totals = new DryRunTotals
            {
                ScannedItems = scanned.Count,
                ExistingItems = scanned.Count(s => s.Exists),
                PlannedItems = plan.Entries.Count,
                PlannedFiles = plan.TotalFiles,
                PlannedBytes = plan.TotalBytes,
                MaxTier = (int)plan.MaxTier,
            },
            Items = scanned.Select(s => new DryRunItemJson
            {
                Id = s.Definition.Id, DisplayName = s.Definition.DisplayName, Tier = (int)s.Definition.Tier,
                RelativePath = s.Definition.RelativePath, FullPath = s.FullPath, Bytes = s.Bytes, FileCount = s.FileCount,
                Exists = s.Exists, Planned = plannedIds.Contains(s.Definition.Id), Supported = s.Supported, Protected = s.Definition.IsProtected,
                VersionSensitive = s.Definition.VersionSensitive, PermissionLimited = s.PermissionLimited, Note = s.Note,
                Consequence = s.Definition.Consequence,
            }).ToList(),
            Plan = plan.Entries.Select(e => new DryRunPlanEntry { ItemId = e.Definition.Id, Tier = (int)e.Definition.Tier, Targets = e.TargetPaths.ToArray(), Bytes = e.Bytes, FileCount = e.FileCount }).ToList(),
        };
    }

    private void WriteDryRunHuman(DryRunReportJson m, IReadOnlyList<ScannedItem> scanned)
    {
        var o = _s.Out;
        o.WriteLine($"{ToolInfo.Name} {ToolInfo.Version} — 只读预演（不移动文件、不创建隔离区）");
        o.WriteLine($"{(m.Platform == "wegame" ? "WeGame 根" : "游戏根")}：{m.Root}（来源：{m.RootSource}；平台：{m.Platform}）");
        var e = m.RootEvidence;
        if (m.Platform == "wegame")
            o.WriteLine($"特征校验：wegame.exe {(e.HasLeagueClientExe ? "通过" : "缺失")} | apps 目录 {(e.HasGameExe ? "通过" : "缺失")} | data 目录 {(e.HasFinalDir ? "通过" : "缺失")} | wgcore {(e.HasLauncherEntry ? "通过（" + e.LauncherEntryKind + "）" : "缺失")}");
        else
            o.WriteLine($"特征校验：LeagueClient\\LeagueClient.exe {(e.HasLeagueClientExe ? "通过" : "缺失")} | Game\\League of Legends.exe {(e.HasGameExe ? "通过" : "缺失")} | Game\\DATA\\FINAL {(e.HasFinalDir ? "通过" : "缺失")} | 启动入口 {(e.HasLauncherEntry ? "通过（" + e.LauncherEntryKind + "）" : "缺失")}");
        o.WriteLine($"隔离区位置（预计）：{m.QuarantineRoot}");
        o.WriteLine($"预计处理（仅 Tier 0/1）：{m.Totals.PlannedItems} 项，{m.Totals.PlannedFiles} 个文件，{FormatSize(m.Totals.PlannedBytes)}（{m.Totals.PlannedBytes} 字节）");
        foreach (var pe in m.Plan)
        {
            o.WriteLine($"  [Tier {pe.Tier}] {pe.ItemId}：{pe.FileCount} 个文件，{FormatSize(pe.Bytes)}：{string.Join(" ; ", pe.Targets)}");
        }
        var others = scanned.Where(s => s.Exists && !s.Definition.IsProtected && s.Definition.Tier >= RiskTier.TencentAddons).ToList();
        if (others.Count > 0)
        {
            o.WriteLine("Tier 2/3 条目（命令行不执行，请在图形界面勾选并确认执行）：");
            foreach (var s in others)
            {
                o.WriteLine($"  [Tier {(int)s.Definition.Tier}] {s.Definition.Id} {s.Definition.DisplayName}：{s.FileCount} 个文件，{FormatSize(s.Bytes)}");
            }
        }
        var research = scanned.Where(s => s.Definition.IsProtected && s.Exists).ToList();
        if (research.Count > 0)
        {
            o.WriteLine("受保护研究项（仅展示，不执行）：");
            foreach (var s in research) o.WriteLine($"  [受保护] {s.Definition.Id} {s.Definition.DisplayName}：{FormatSize(s.Bytes)}，不进入清理计划");
        }
        var limited = scanned.Where(s => s.PermissionLimited).ToList();
        if (limited.Count > 0) o.WriteLine("权限不足，以下条目的大小可能偏小：" + string.Join("、", limited.Select(s => s.Definition.Id)));
        foreach (var s in scanned.Where(x => x.Exists && x.Note != null)) o.WriteLine($"  说明 {s.Definition.Id}：{s.Note}");
        o.WriteLine("预演完成，未修改文件或目录。");
    }

    private void WriteExecutionHuman(ExecutionReportJson j)
    {
        var o = _s.Out;
        o.WriteLine($"{ToolInfo.Name} {ToolInfo.Version} — 执行结果（仅 Tier 0/1）");
        o.WriteLine($"操作 Id：{j.OperationId}；耗时 {(j.FinishedAt - j.StartedAt).TotalSeconds:0.00} 秒；已取消：{(j.Cancelled ? "是" : "否")}");
        o.WriteLine($"处理 {j.Attempted} 项：成功 {j.Succeeded} 项，失败 {j.Failed} 项；释放 {FormatSize(j.FreedBytes)}（{j.FreedBytes} 字节）");
        o.WriteLine($"跳过：受保护 {j.Skipped.Protected}；越界 {j.Skipped.OutOfRoot}；被占用 {j.Skipped.Occupied}；重解析点 {j.Skipped.ReparsePoint}；缺失 {j.Skipped.Missing}；不允许 {j.Skipped.NotAllowed}");
        if (j.Failed > 0)
        {
            o.WriteLine($"失败明细：被占用 {j.Failures.Occupied.Total}；权限拒绝 {j.Failures.PermissionDenied.Total}；其他 {j.Failures.Other.Total}（每组最多列 60 条）");
            foreach (var g in new[] { ("被占用", j.Failures.Occupied), ("权限拒绝", j.Failures.PermissionDenied), ("其他", j.Failures.Other) })
                foreach (var f in g.Item2.Items) o.WriteLine($"  [{g.Item1}] {f.ItemId} {f.Path}：{f.Message}");
        }
        foreach (var r in j.Results.Where(r => r.ItemLevel && r.State == "Succeeded")) o.WriteLine($"  [成功] {r.ItemId}：{FormatSize(r.Bytes)}" + (r.Message != null ? "；" + r.Message : string.Empty));
        foreach (var r in j.Results.Where(r => r.ItemLevel && r.State == "Cancelled")) o.WriteLine($"  [已取消] {r.ItemId}：{r.Message}");
        if (j.QuarantineSessionId != null)
        {
            o.WriteLine($"隔离区：{j.QuarantineRoot}");
            o.WriteLine($"还原方式：--restore={j.QuarantineSessionId} --apply，或到图形界面「恢复中心」还原。");
        }
        else o.WriteLine("没有文件移入隔离区。");
    }

    // ---------------------------------------------------------------- 恢复

    private int RunRestore(CommandLineOptions o)
    {
        string opId = o.RestoreOperationId!;
        var settings = _s.SettingsStore.Load();
        var roots = _s.Locator.EnumerateKnownRoots(settings, settings.LastRootPath);
        QuarantineStore? store = null;
        QuarantineSessionSummary? session = null;
        foreach (var r in roots)
        {
            try
            {
                var s = new QuarantineStore(r, _s.Policy, _s.Time, null, x => _s.RootDetector.ValidateRoot(x).Passed || _s.WeGameRootDetector?.ValidateRoot(x).Passed == true);
                var found = s.ListSessions().FirstOrDefault(x => string.Equals(x.SessionId, opId, StringComparison.OrdinalIgnoreCase) || string.Equals(x.OperationId, opId, StringComparison.OrdinalIgnoreCase));
                if (found != null) { store = s; session = found; break; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or QuarantineFormatException or ArgumentException) { }
        }
        if (store == null || session == null)
        {
            string msg = $"未找到隔离会话：{opId}";
            _s.Log.Error("restore", msg);
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = msg, exitCode = 1 })); else _s.Error.WriteLine(msg);
            return 1;
        }
        if (session.Error != null)
        {
            string msg = "隔离清单不可用：" + session.Error;
            _s.Log.Error("restore", msg);
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = msg, exitCode = 1 })); else _s.Error.WriteLine(msg);
            return 1;
        }
        if (!o.Apply)
        {
            var preview = new RestorePreviewJson
            {
                SessionId = session.SessionId, GameRoot = session.GameRoot, CreatedAt = session.CreatedAt,
                Entries = session.Entries.Select(e => new RestorePreviewEntryJson { EntryId = e.EntryId, ItemId = e.ItemId, DisplayName = e.DisplayName, Tier = e.Tier, OriginalPath = e.OriginalPath, Kind = e.Kind, Bytes = e.Bytes, AlreadyRestored = e.RestoredAt != null }).ToList(),
            };
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(preview));
            else
            {
                _s.Out.WriteLine($"还原预演（未做任何更改）：会话 {session.SessionId}，游戏根 {session.GameRoot}，共 {session.Entries.Count} 条，待还原 {session.PendingCount} 条，{FormatSize(session.PendingBytes)}");
                foreach (var e in session.Entries) _s.Out.WriteLine($"  [{(e.RestoredAt != null ? "已还原" : "待还原")}] {(e.Kind == "directory" ? "[空目录]" : "")}{e.DisplayName}：{e.OriginalPath}（{FormatSize(e.Bytes)}）");
                _s.Out.WriteLine($"加 --apply 执行还原：--restore={session.SessionId} --apply");
            }
            return 0;
        }
        try
        {
            var rep = store.Restore(session.SessionId, new RestoreOptions { ConflictPolicy = RestoreConflictPolicy.Skip, RootValidator = r => _s.RootDetector.ValidateRoot(r).Passed || _s.WeGameRootDetector?.ValidateRoot(r).Passed == true }, CancellationToken.None);
            var json = RestoreReportJson.From(rep, true);
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(json));
            else
            {
                _s.Out.WriteLine($"还原会话 {rep.SessionId}：成功 {rep.RestoredCount} 条；有冲突：{(rep.HasConflicts ? "是" : "否")}；有失败：{(rep.HasFailures ? "是" : "否")}");
                foreach (var r in rep.Results) _s.Out.WriteLine($"  [{OutcomeText(r.Outcome)}] {r.ItemId} {r.OriginalPath}{(r.RestoredPath != null && r.RestoredPath != r.OriginalPath ? " → " + r.RestoredPath : "")}" + (r.Message != null ? "；" + r.Message : string.Empty));
            }
            if (rep.HasConflicts) return 6;
            var failedResults = rep.Results.Where(r => r.Outcome is RestoreOutcome.Failed or RestoreOutcome.RefusedTampered or RestoreOutcome.RefusedInvalid or RestoreOutcome.RefusedMissing).ToList();
            if (failedResults.Count > 0)
            {
                if (failedResults.All(r => r.FailureCategory == FailureCategories.PermissionDenied)) return 4;
                return 1;
            }
            return 0;
        }
        catch (QuarantineBusyException ex)
        {
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = ex.Message, exitCode = 1 })); else _s.Error.WriteLine(ex.Message);
            return 1;
        }
        catch (QuarantineFormatException ex)
        {
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = ex.Message, exitCode = 1 })); else _s.Error.WriteLine("清单错误：" + ex.Message);
            return 1;
        }
    }

    private static string OutcomeText(RestoreOutcome o) => o switch
    {
        RestoreOutcome.Restored => "已还原",
        RestoreOutcome.RestoredToAlternate => "已还原到备用路径",
        RestoreOutcome.SkippedConflict => "冲突未覆盖",
        RestoreOutcome.RefusedTampered => "校验不符，拒绝还原",
        RestoreOutcome.RefusedInvalid => "记录无效，拒绝还原",
        RestoreOutcome.RefusedMissing => "找不到隔离内容",
        RestoreOutcome.Failed => "失败",
        RestoreOutcome.Cancelled => "已取消",
        RestoreOutcome.AlreadyRestored => "此前已还原",
        _ => o.ToString(),
    };

    // ---------------------------------------------------------------- 独立调优模块

    /// <summary>模块一：禁用局外/局内客户端全屏优化。只对实际存在的 exe 写当前用户兼容性标记，逐项回读验证并汇总。</summary>
    private int RunDisableFullscreenOptimizations(CommandLineOptions o)
    {
        var report = new FullscreenOptimizationService(_s.CompatibilityFlags).Execute(o.LeagueClientDirectory, o.GameDirectory);
        string clientDir = report.TargetDirectory, gameDir = report.GameDirectory;
        _s.Log.Info("fullscreen-optimization", $"局外目录={clientDir}；局内目录={gameDir}；成功={report.Succeeded}；跳过={report.Skipped}；失败={report.Failed}");
        foreach (var r in report.Results.Where(x => x.Status == TweakStatuses.Failed))
            _s.Log.Error("fullscreen-optimization", $"[{r.Category}] {r.Name}：{r.Reason}", r.Name, "TWEAK_FAILED");
        if (o.Json) _s.Out.WriteLine(CliJson.Serialize(report));
        else
        {
            _s.Out.WriteLine($"{ToolInfo.Name} {ToolInfo.Version} — 禁用全屏优化（每用户兼容性标记）");
            _s.Out.WriteLine($"局外客户端目录：{report.TargetDirectory}");
            _s.Out.WriteLine($"局内客户端目录：{report.GameDirectory}");
            _s.Out.WriteLine("标记位置：" + report.RegistryPath);
            _s.Out.WriteLine($"写入方式：以每个 exe 的完整路径为值名，写入 {report.CompatibilityFlag}，保留已有其他标记");
            _s.Out.WriteLine("作用：" + report.Effect);
            foreach (var group in report.Results.GroupBy(r => r.Category))
            {
                _s.Out.WriteLine($"[{group.Key}]");
                foreach (var r in group)
                {
                    string verification = r.Verified == true ? "，已回读确认" : r.Status == TweakStatuses.Failed ? "，未通过" : string.Empty;
                    _s.Out.WriteLine($"  [{TweakStatusText(r.Status)}] {r.Path} — {r.Reason}{verification}");
                }
            }
            _s.Out.WriteLine($"汇总：成功 {report.Succeeded}；跳过 {report.Skipped}；失败 {report.Failed}；共 {report.Total} 个文件。");
        }
        return report.Failed == 0 ? 0 : 1;
    }

    /// <summary>模块二：锁定游戏设置文件。仅叠加只读属性并回读验证，不打开或写入目标文件内容。</summary>
    private int RunLockGameSettings(CommandLineOptions o)
    {
        var report = new GameSettingsLockService(_s.FileAttributeStore).Execute(o.GameConfigDirectory);
        _s.Log.Info("lock-game-settings", $"目录={report.TargetDirectory}；成功={report.Succeeded}；跳过={report.Skipped}；失败={report.Failed}");
        foreach (var r in report.Results.Where(x => x.Status == TweakStatuses.Failed))
            _s.Log.Error("lock-game-settings", $"{r.Name}：{r.Reason}", r.Name, "TWEAK_FAILED");
        if (o.Json) _s.Out.WriteLine(CliJson.Serialize(report));
        else
        {
            _s.Out.WriteLine($"{ToolInfo.Name} {ToolInfo.Version} — 锁定游戏设置文件（仅设为只读，不改内容）");
            _s.Out.WriteLine($"目标目录：{report.TargetDirectory}");
            _s.Out.WriteLine("目标文件（已去重）：" + string.Join("、", report.Results.Select(r => r.Name)));
            foreach (var r in report.Results)
            {
                string verification = r.Verified == true ? "，已回读确认" : r.Status == TweakStatuses.Failed ? "，未通过" : string.Empty;
                _s.Out.WriteLine($"  [{TweakStatusText(r.Status)}] {r.Path} — {r.Reason}{verification}");
            }
            _s.Out.WriteLine($"汇总：成功 {report.Succeeded}；跳过 {report.Skipped}；失败 {report.Failed}；共 {report.Total} 个文件。");
            _s.Out.WriteLine("设置说明：");
            foreach (var r in report.Results) _s.Out.WriteLine("  · " + r.Purpose);
        }
        return report.Failed == 0 ? 0 : 1;
    }

    private static string TweakStatusText(string status) => status switch
    {
        TweakStatuses.Success => "成功",
        TweakStatuses.Skipped => "跳过",
        TweakStatuses.Failed => "失败",
        _ => status,
    };

    // ---------------------------------------------------------------- 最近报告

    private int RunReport(CommandLineOptions o)
    {
        string? path = _s.LastReportPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            string msg = "尚无清理报告";
            if (o.Json) _s.Out.WriteLine(CliJson.Serialize(new { error = msg, exitCode = 1 })); else _s.Error.WriteLine(msg);
            return 1;
        }
        string raw = File.ReadAllText(path, Encoding.UTF8);
        if (o.Json) { _s.Out.WriteLine(raw); return 0; }
        var j = JsonSerializer.Deserialize<ExecutionReportJson>(raw, CliJson.Options);
        if (j == null) { _s.Error.WriteLine("最近报告解析失败"); return 1; }
        WriteExecutionHuman(j);
        return 0;
    }
}

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClientTune.Core;

namespace ClientTune.Infrastructure.Cli;

public static class ToolInfo
{
    public const string Name = "ClientTune";
    public const string Version = "1.1";
    public const string ReportSchema = "last-report-v1";
}

public static class CliJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}

public sealed class CommandLineOptions
{
    public bool DryRun { get; private set; }
    public bool Json { get; private set; }
    public bool Silent { get; private set; }
    public bool Apply { get; private set; }
    public bool Elevated { get; private set; }
    public bool WeGame { get; private set; }
    public bool Report { get; private set; }
    public bool Help { get; private set; }
    public bool Version { get; private set; }
    public bool RestoreSpecified { get; private set; }
    /// <summary>独立模块一：为局内客户端 exe 写入当前用户的「禁用全屏优化」兼容性标记。</summary>
    public bool DisableFullscreenOptimizations { get; private set; }
    /// <summary>独立模块二：仅将游戏设置文件设为只读。</summary>
    public bool LockGameSettings { get; private set; }
    public string? LeagueClientDirectory { get; private set; }
    /// <summary>全屏模块的局内客户端目录覆盖（Game）；仅用于自定义位置与隔离验收。</summary>
    public string? GameDirectory { get; private set; }
    public string? GameConfigDirectory { get; private set; }
    public string? GamePath { get; private set; }
    public string? RestoreOperationId { get; private set; }
    public List<string> Errors { get; } = new();

    public bool HasAnyFlag => DryRun || Json || Silent || Apply || Elevated || WeGame || Report || Help || Version || RestoreSpecified || DisableFullscreenOptimizations || LockGameSettings || LeagueClientDirectory != null || GameDirectory != null || GameConfigDirectory != null || GamePath != null;

    public static CommandLineOptions Parse(string[] args)
    {
        var o = new CommandLineOptions();
        foreach (var raw in args)
        {
            string a = raw ?? string.Empty;
            if (a == "--help" || a == "-h" || a == "/?") o.Help = true;
            else if (a == "--version") o.Version = true;
            else if (a == "--dryrun") o.DryRun = true;
            else if (a == "--json") o.Json = true;
            else if (a == "--silent") o.Silent = true;
            else if (a == "--apply") o.Apply = true;
            else if (a == "--elevated") o.Elevated = true;
            else if (a == "--wegame") o.WeGame = true;
            else if (a == "--report") o.Report = true;
            else if (a == "--disable-fullscreen-optimizations") o.DisableFullscreenOptimizations = true;
            else if (a == "--lock-game-settings") o.LockGameSettings = true;
            else if (a.StartsWith("--league-client-dir=", StringComparison.Ordinal))
            {
                string v = a["--league-client-dir=".Length..].Trim().Trim('"');
                if (v.Length == 0) o.Errors.Add("--league-client-dir= 需要目录路径");
                else if (o.LeagueClientDirectory != null) o.Errors.Add("--league-client-dir 只能指定一次");
                else o.LeagueClientDirectory = v;
            }
            else if (a.StartsWith("--game-dir=", StringComparison.Ordinal))
            {
                string v = a["--game-dir=".Length..].Trim().Trim('"');
                if (v.Length == 0) o.Errors.Add("--game-dir= 需要目录路径");
                else if (o.GameDirectory != null) o.Errors.Add("--game-dir 只能指定一次");
                else o.GameDirectory = v;
            }
            else if (a.StartsWith("--game-config-dir=", StringComparison.Ordinal))
            {
                string v = a["--game-config-dir=".Length..].Trim().Trim('"');
                if (v.Length == 0) o.Errors.Add("--game-config-dir= 需要目录路径");
                else if (o.GameConfigDirectory != null) o.Errors.Add("--game-config-dir 只能指定一次");
                else o.GameConfigDirectory = v;
            }
            else if (a.StartsWith("--path=", StringComparison.Ordinal))
            {
                string v = a["--path=".Length..].Trim().Trim('"');
                if (v.Length == 0) o.Errors.Add("--path= 需要目录路径");
                else if (o.GamePath != null) o.Errors.Add("--path 只能指定一次");
                else o.GamePath = v;
            }
            else if (a.StartsWith("--wpath=", StringComparison.Ordinal))
            {
                string v = a["--wpath=".Length..].Trim().Trim('"');
                if (v.Length == 0) o.Errors.Add("--wpath= 需要 WeGame 根目录路径");
                else if (o.GamePath != null) o.Errors.Add("--wpath 与 --path 只能指定一次且不能同时使用");
                else { o.GamePath = v; o.WeGame = true; }
            }
            else if (a.StartsWith("--restore=", StringComparison.Ordinal))
            {
                string v = a["--restore=".Length..].Trim();
                if (v.Length == 0) o.Errors.Add("--restore= 需要会话 operationId");
                else if (o.RestoreSpecified) o.Errors.Add("--restore 只能指定一次");
                else { o.RestoreSpecified = true; o.RestoreOperationId = v; }
            }
            else o.Errors.Add($"未知参数：{a}");
        }
        if (o.DryRun && o.Apply) o.Errors.Add("--dryrun 是只读预演，不能与 --apply 合用");
        if (o.Report && (o.DryRun || o.Silent || o.Apply || o.RestoreSpecified || o.GamePath != null || o.Elevated || o.WeGame)) o.Errors.Add("--report 只能单独使用或与 --json 合用");
        if (o.RestoreSpecified && o.GamePath != null) o.Errors.Add("--restore 不接受 --path=，以清单记录的根为准");
        if (o.RestoreSpecified && o.WeGame) o.Errors.Add("--restore 自动按清单识别平台，不接受 --wegame/--wpath=");
        bool tuningModule = o.DisableFullscreenOptimizations || o.LockGameSettings;
        if (tuningModule)
        {
            if (o.DisableFullscreenOptimizations && o.LockGameSettings) o.Errors.Add("--disable-fullscreen-optimizations 与 --lock-game-settings 只能指定一个");
            if (o.DryRun || o.Silent || o.Apply || o.Elevated || o.WeGame || o.Report || o.RestoreSpecified || o.GamePath != null)
                o.Errors.Add("--disable-fullscreen-optimizations / --lock-game-settings 只能搭配本模块的目录参数和 --json，不能与清理、预演、报告或还原参数合用");
            if (o.LeagueClientDirectory != null && !o.DisableFullscreenOptimizations) o.Errors.Add("--league-client-dir= 只能与 --disable-fullscreen-optimizations 合用");
            if (o.GameDirectory != null && !o.DisableFullscreenOptimizations) o.Errors.Add("--game-dir= 只能与 --disable-fullscreen-optimizations 合用");
            if (o.GameConfigDirectory != null && !o.LockGameSettings) o.Errors.Add("--game-config-dir= 只能与 --lock-game-settings 合用");
        }
        else
        {
            if (o.LeagueClientDirectory != null) o.Errors.Add("--league-client-dir= 只能与 --disable-fullscreen-optimizations 合用");
            if (o.GameDirectory != null) o.Errors.Add("--game-dir= 只能与 --disable-fullscreen-optimizations 合用");
            if (o.GameConfigDirectory != null) o.Errors.Add("--game-config-dir= 只能与 --lock-game-settings 合用");
        }
        if ((o.Help || o.Version) && o.Errors.Count > 0) o.Errors.Clear();
        return o;
    }

    public static readonly string HelpText = string.Join(Environment.NewLine, new[]
    {
        $"{ToolInfo.Name} {ToolInfo.Version} — 英雄联盟客户端调优工具（本地离线）",
        "",
        "用法：",
        "  ClientTune.exe                        启动图形界面",
        "  ClientTune.exe --help | --version     帮助 / 版本",
        "  ClientTune.exe --dryrun [--path=<游戏根>] [--json] [--silent]",
        "                                                  只读预演：显示计划和统计，不创建隔离区、不移动文件",
        "  ClientTune.exe --silent [--apply] [--path=<游戏根>] [--json]",
        "                                                  无窗口运行；不带 --apply 只预演；仅处理 Tier 0/1",
        "  ClientTune.exe --apply [--path=<游戏根>] [--json]",
        "                                                  无交互执行 Tier 0/1，不含 Tier 2/3",
        "  ClientTune.exe --restore=<operationId> [--apply] [--json]",
        "                                                  还原指定隔离会话；不带 --apply 只预览；冲突不覆盖，退出码 6",
        "  ClientTune.exe --report [--json]        读取本机最近一次执行报告",
        "  ClientTune.exe --dryrun --wegame [--path=<WeGame 根>] [--json]",
        "  ClientTune.exe --apply --wegame [--path=<WeGame 根>] [--json]",
        "  ClientTune.exe --dryrun --wpath=<WeGame 根>      等价于 --wegame --path=<WeGame 根>",
        "                                                  WeGame 按四重特征 wegame.exe/apps/data/wgcore 校验，只处理 19 项日志、缓存和备份（Tier 0/1）",
        "                                                  省略 --wegame 时默认英雄联盟；--restore、--report 自动识别平台",
        "",
        "独立模块（不可互相合用，也不与清理、还原、预演参数合用；均支持 --json）：",
        "  ClientTune.exe --disable-fullscreen-optimizations [--league-client-dir=<目录>] [--game-dir=<目录>] [--json]",
        "                                                  为存在的目标程序写入当前用户兼容性标记 DISABLEDXMAXIMIZEDWINDOWEDMODE，并回读验证：",
        "                                                  局外客户端（4）：LeagueClient.exe、LeagueClientUx.exe、LeagueClientUxRender.exe、LeagueCrashHandler64.exe，",
        "                                                    默认目录：D:\\Game\\WeGameApps\\英雄联盟\\LeagueClient；",
        "                                                  局内客户端（2）：League of Legends.exe、LeagueCrashHandler64.exe，",
        "                                                    默认目录：D:\\Game\\WeGameApps\\英雄联盟\\Game；",
        "                                                  --league-client-dir 只覆盖局外目录，--game-dir 只覆盖局内目录；缺失文件跳过",
        "  ClientTune.exe --lock-game-settings [--game-config-dir=<目录>] [--json]",
        "                                                  将去重后的 game.cfg、input.ini、PersistedSettings.json 设为只读，不改内容；",
        "                                                  默认目录：D:\\Game\\WeGameApps\\英雄联盟\\Game\\Config；已只读或缺失的跳过，逐项回读",
        "                                                  两项均逐文件输出成功、跳过或失败的原因；有失败退出码 1，否则 0",
        "",
        "退出码：0 成功或无需处理；1 部分失败；2 参数错误；3 未找到或校验根失败；",
        "        4 权限不足或提权被拒；5 用户取消；6 还原冲突。",
        "Tier 2/3 不能通过命令行执行，只可在图形界面勾选并确认执行。",
    });
}

public sealed class RootEvidenceJson
{
    public bool HasLeagueClientExe { get; set; }
    public bool HasGameExe { get; set; }
    public bool HasFinalDir { get; set; }
    public bool HasLauncherEntry { get; set; }
    public string LauncherEntryKind { get; set; } = string.Empty;
    public string Platform { get; set; } = "lol";
    public bool Passed { get; set; }
    public string[] Failures { get; set; } = Array.Empty<string>();

    public static RootEvidenceJson From(RootEvidence e) => new()
    {
        HasLeagueClientExe = e.HasLeagueClientExe, HasGameExe = e.HasGameExe, HasFinalDir = e.HasFinalDir,
        HasLauncherEntry = e.HasLauncherEntry, LauncherEntryKind = e.LauncherEntryKind, Passed = e.Passed, Failures = e.Failures,
        Platform = string.IsNullOrEmpty(e.Platform) ? "lol" : e.Platform,
    };
}

public sealed class DryRunTotals
{
    public int ScannedItems { get; set; }
    public int ExistingItems { get; set; }
    public int PlannedItems { get; set; }
    public int PlannedFiles { get; set; }
    public long PlannedBytes { get; set; }
    public int MaxTier { get; set; }
}

public sealed class DryRunItemJson
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int Tier { get; set; }
    public string RelativePath { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public int FileCount { get; set; }
    public bool Exists { get; set; }
    public bool Planned { get; set; }
    public bool Supported { get; set; }
    public bool Protected { get; set; }
    public bool VersionSensitive { get; set; }
    public bool PermissionLimited { get; set; }
    public string? Note { get; set; }
    public string Consequence { get; set; } = string.Empty;
}

public sealed class DryRunPlanEntry
{
    public string ItemId { get; set; } = string.Empty;
    public int Tier { get; set; }
    public string[] Targets { get; set; } = Array.Empty<string>();
    public long Bytes { get; set; }
    public int FileCount { get; set; }
}

public sealed class DryRunReportJson
{
    public string Tool { get; set; } = ToolInfo.Name;
    public string Version { get; set; } = ToolInfo.Version;
    public string Mode { get; set; } = "dryrun";
    public string Root { get; set; } = string.Empty;
    public string RootSource { get; set; } = string.Empty;
    public string Platform { get; set; } = "lol";
    public RootEvidenceJson RootEvidence { get; set; } = new();
    public string QuarantineRoot { get; set; } = string.Empty;
    public bool WouldExecute { get; set; }
    public DateTimeOffset GeneratedAt { get; set; }
    public DryRunTotals Totals { get; set; } = new();
    public List<DryRunItemJson> Items { get; set; } = new();
    public List<DryRunPlanEntry> Plan { get; set; } = new();
}

public sealed class SkipCountsJson
{
    public long Protected { get; set; }
    public long OutOfRoot { get; set; }
    public long Occupied { get; set; }
    public long ReparsePoint { get; set; }
    public long Missing { get; set; }
    public long NotAllowed { get; set; }
    public long Total { get; set; }
}

public sealed class FailureItemJson
{
    public string ItemId { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? Message { get; set; }
}

public sealed class FailureGroupJson
{
    public int Total { get; set; }
    public int Listed { get; set; }
    public List<FailureItemJson> Items { get; set; } = new();
}

public sealed class FailureGroupsJson
{
    public FailureGroupJson Occupied { get; set; } = new();
    public FailureGroupJson PermissionDenied { get; set; } = new();
    public FailureGroupJson Other { get; set; } = new();
}

public sealed class ExecutionResultJson
{
    public string ItemId { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public string? FailureCategory { get; set; }
    public string? Message { get; set; }
    public string? QuarantineEntryId { get; set; }
    public bool ItemLevel { get; set; }
}

public sealed class ExecutionReportJson
{
    public string Schema { get; set; } = ToolInfo.ReportSchema;
    public string Tool { get; set; } = ToolInfo.Name;
    public string Version { get; set; } = ToolInfo.Version;
    public string OperationId { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset FinishedAt { get; set; }
    public long Attempted { get; set; }
    public long Succeeded { get; set; }
    public long Failed { get; set; }
    public long FreedBytes { get; set; }
    public bool Cancelled { get; set; }
    public string? QuarantineRoot { get; set; }
    public string? QuarantineSessionId { get; set; }
    public SkipCountsJson Skipped { get; set; } = new();
    public FailureGroupsJson Failures { get; set; } = new();
    public string? RestoreHint { get; set; }
    public List<ExecutionResultJson> Results { get; set; } = new();

    public static ExecutionReportJson From(CleanReport r)
    {
        FailureGroupJson Group(string category)
        {
            var rows = r.Results.Where(x => x.IsItemLevel && x.State == ItemState.Failed && x.FailureCategory == category).ToList();
            return new FailureGroupJson
            {
                Total = rows.Count,
                Listed = Math.Min(rows.Count, 60),
                Items = rows.Take(60).Select(x => new FailureItemJson { ItemId = x.ItemId, Path = x.Path, Message = x.Message }).ToList(),
            };
        }
        return new ExecutionReportJson
        {
            OperationId = r.OperationId, StartedAt = r.StartedAt, FinishedAt = r.FinishedAt,
            Attempted = r.Attempted, Succeeded = r.Succeeded, Failed = r.Failed, FreedBytes = r.FreedBytes, Cancelled = r.Cancelled,
            QuarantineRoot = r.QuarantineRoot, QuarantineSessionId = r.QuarantineSessionId,
            Skipped = new SkipCountsJson { Protected = r.SkippedProtected, OutOfRoot = r.SkippedOutOfRoot, Occupied = r.SkippedOccupied, ReparsePoint = r.SkippedReparsePoint, Missing = r.SkippedMissing, NotAllowed = r.SkippedNotAllowed, Total = r.TotalSkipped },
            Failures = new FailureGroupsJson { Occupied = Group(FailureCategories.Occupied), PermissionDenied = Group(FailureCategories.PermissionDenied), Other = Group(FailureCategories.Other) },
            RestoreHint = r.QuarantineSessionId != null ? $"--restore={r.QuarantineSessionId}" : null,
            Results = r.Results.Select(x => new ExecutionResultJson { ItemId = x.ItemId, Path = x.Path, State = x.State.ToString(), Bytes = x.Bytes, FailureCategory = x.FailureCategory, Message = x.Message, QuarantineEntryId = x.QuarantineEntryId, ItemLevel = x.IsItemLevel }).ToList(),
        };
    }
}

public sealed class RestoreResultJson
{
    public string EntryId { get; set; } = string.Empty;
    public string ItemId { get; set; } = string.Empty;
    public string OriginalPath { get; set; } = string.Empty;
    public string? RestoredPath { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string? Message { get; set; }
    public string? FailureCategory { get; set; }
}

public sealed class RestoreReportJson
{
    public string Schema { get; set; } = "restore-v1";
    public string Tool { get; set; } = ToolInfo.Name;
    public string Version { get; set; } = ToolInfo.Version;
    public string Mode { get; set; } = "restore";
    public string SessionId { get; set; } = string.Empty;
    public bool Applied { get; set; }
    public int RestoredCount { get; set; }
    public bool HasConflicts { get; set; }
    public bool HasFailures { get; set; }
    public List<RestoreResultJson> Results { get; set; } = new();

    public static RestoreReportJson From(QuarantineRestoreReport rep, bool applied) => new()
    {
        SessionId = rep.SessionId, Applied = applied, RestoredCount = rep.RestoredCount, HasConflicts = rep.HasConflicts, HasFailures = rep.HasFailures,
        Results = rep.Results.Select(x => new RestoreResultJson { EntryId = x.EntryId, ItemId = x.ItemId, OriginalPath = x.OriginalPath, RestoredPath = x.RestoredPath, Outcome = x.Outcome.ToString(), Message = x.Message, FailureCategory = x.FailureCategory }).ToList(),
    };
}

public sealed class RestorePreviewEntryJson
{
    public string EntryId { get; set; } = string.Empty;
    public string ItemId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int Tier { get; set; }
    public string OriginalPath { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public bool AlreadyRestored { get; set; }
}

public sealed class RestorePreviewJson
{
    public string Mode { get; set; } = "restore-preview";
    public string SessionId { get; set; } = string.Empty;
    public string GameRoot { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public List<RestorePreviewEntryJson> Entries { get; set; } = new();
}

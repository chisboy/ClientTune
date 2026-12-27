using ClientTune.Core;
using ClientTune.Infrastructure;
using ClientTune.Infrastructure.Cli;
using ClientTune.Infrastructure.Tuning;
using Xunit;

namespace ClientTune.Tests;

/// <summary>更名、整体概览只读探测与记录排查功能的基础设施测试。</summary>
public class ClientTuneFeatureTests
{
    private sealed class StatusFlagStore : ICompatibilityFlagStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? GetValue(string path) => Values.TryGetValue(path, out string? value) ? value : null;
        public void SetValue(string path, string value) => throw new Xunit.Sdk.XunitException("只读状态检查不应写入注册表");
        public void DeleteValue(string path) => throw new Xunit.Sdk.XunitException("只读状态检查不应删除注册表值");
    }

    private static string FileEcho(string dir, string name, string content)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void BrandAndLocalDataPaths_UseClientTune_AndLegacyDiscoveryRemainsAvailable()
    {
        Assert.Equal("ClientTune", ToolInfo.Name);
        Assert.Equal("ClientTune", AppPaths.ProgramName);
        Assert.Equal(Path.Combine(AppPaths.ProgramDirectory, "ClientTune-Quarantine"), AppPaths.ProgramQuarantineDefault);
        Assert.EndsWith(Path.DirectorySeparatorChar + "ClientTune", AppPaths.LocalRoot, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(AppPaths.LocalRoot + Path.DirectorySeparatorChar, AppPaths.DiagnosticsDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("ClientTune-Quarantine", AppPaths.ProgramQuarantineDefault, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ClientTune.exe", CommandLineOptions.HelpText);
        Assert.DoesNotContain("LoLComponentTrimmer.exe", CommandLineOptions.HelpText);
        // --silent 是独立的显式命令行模式，不依赖已删除的自动整理界面或计划任务。
        Assert.True(CommandLineOptions.Parse(new[] { "--silent", "--apply" }).Silent);
        Assert.Null(typeof(AppSettings).GetProperty("ScheduledTaskEnabled"));
    }

    [Fact]
    public void InspectStatus_ReportsActualFullscreenAndLockState_WithoutWritingAnything()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string clientDir = Path.Combine(f.BaseDir, "概览 全屏", "LeagueClient");
        string gameDir = Path.Combine(f.BaseDir, "概览 全屏", "Game");
        string p0 = FileEcho(clientDir, "LeagueClient.exe", "A");
        string p1 = FileEcho(clientDir, "LeagueClientUx.exe", "B");
        string g0 = FileEcho(gameDir, "League of Legends.exe", "C");
        var store = new StatusFlagStore();
        store.Values[p0] = "~ RUNASADMIN " + FullscreenOptimizationService.DisabledFlag;
        store.Values[g0] = "~ RUNASADMIN HIGHDPIAWARE";
        var fso = new FullscreenOptimizationService(store);
        var fs = fso.InspectStatus(clientDir, gameDir);
        Assert.Equal(3, fs.Installed); Assert.Equal(1, fs.Enabled); Assert.Equal(2, fs.NotEnabled); Assert.Equal(3, fs.Missing); Assert.Equal(0, fs.Unreadable);
        Assert.Equal("~ RUNASADMIN " + FullscreenOptimizationService.DisabledFlag, store.Values[p0]);
        Assert.Equal("~ RUNASADMIN HIGHDPIAWARE", store.Values[g0]);

        string configDir = Path.Combine(f.BaseDir, "概览 锁定", "Config");
        string cfg = FileEcho(configDir, "game.cfg", "original cfg");
        string ini = FileEcho(configDir, "input.ini", "original ini");
        File.SetAttributes(cfg, File.GetAttributes(cfg) | FileAttributes.ReadOnly);
        var lockService = new GameSettingsLockService();
        var ls = lockService.InspectStatus(configDir);
        Assert.Equal(2, ls.Installed); Assert.Equal(1, ls.Locked); Assert.Equal(1, ls.Writable); Assert.Equal(1, ls.Missing); Assert.Equal(0, ls.Unreadable);
        Assert.NotEqual(0, (int)(File.GetAttributes(cfg) & FileAttributes.ReadOnly));
        Assert.Equal(0, (int)(File.GetAttributes(ini) & FileAttributes.ReadOnly));
        Assert.Equal("original cfg", File.ReadAllText(cfg));
        Assert.Equal("original ini", File.ReadAllText(ini));

        // 状态变化后再次只读探测，可直接看到新的真实状态。
        store.Values[p1] = FullscreenOptimizationService.DisabledFlag;
        store.Values[g0] = "~ " + FullscreenOptimizationService.DisabledFlag;
        var fsAll = fso.InspectStatus(clientDir, gameDir);
        Assert.Equal(3, fsAll.Enabled); Assert.Equal(0, fsAll.NotEnabled);
        lockService.Unlock(configDir);
        File.SetAttributes(cfg, File.GetAttributes(cfg) | FileAttributes.ReadOnly);
        File.SetAttributes(ini, File.GetAttributes(ini) | FileAttributes.ReadOnly);
        var lsAll = lockService.InspectStatus(configDir);
        Assert.Equal(2, lsAll.Locked); Assert.Equal(0, lsAll.Writable);
    }

    [Fact]
    public void Diagnostics_ReadsCurrentAndRotatedLogs_SanitizesNewlines_AndFiltersErrors()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string logPath = Path.Combine(f.BaseDir, "本地 记录", "logs", "app.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllText(logPath + ".1", "2026-12-24 09:00:00.000 +08:00 [INFO] stage=scan item=- code=- 上一份轮转记录\n不是日志的损坏行\n");
        Assert.False(File.Exists(logPath));
        var log = new FileOperationLog(logPath, true);
        log.Info("fullscreen-optimization", "界面操作=disable；成功=5；跳过=1", "League of Legends.exe");
        log.Error("lock-game-settings", "界面操作=unlock；失败=1：权限不足\r\n第二行详情", "input.ini", "TWEAK_FAILED");
        log.Enabled = false; log.Info("settings", "关闭后不应写入"); log.Enabled = true;
        log.Info("app", "恢复记录后写入");

        var all = OperationLogDiagnostics.Read(logPath, 20);
        Assert.Null(all.ReadError);
        Assert.Equal(4, all.TotalEntries); Assert.Equal(3, all.InfoCount); Assert.Equal(1, all.ErrorCount);
        Assert.True(all.TotalBytes > 0); Assert.NotNull(all.LastAt);
        Assert.Equal(new[] { "scan", "fullscreen-optimization", "lock-game-settings", "app" }, all.Recent.Select(e => e.Stage));
        var error = all.Recent[2];
        Assert.Equal("ERROR", error.Level); Assert.Equal("TWEAK_FAILED", error.Code); Assert.Equal("input.ini", error.Item);
        Assert.Contains("权限不足 第二行详情", error.Message); Assert.DoesNotContain("\n", error.Message); Assert.DoesNotContain("\r", error.Message);
        Assert.Equal("League of Legends.exe", all.Recent[1].Item);
        string raw = File.ReadAllText(logPath);
        Assert.DoesNotContain("关闭后不应写入", raw);
        Assert.Contains("第二行详情", raw);
        Assert.Equal(3, raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        var tail = OperationLogDiagnostics.Read(logPath, 2);
        Assert.Equal(4, tail.TotalEntries); Assert.Equal(2, tail.Recent.Count);
        Assert.Equal(new[] { "lock-game-settings", "app" }, tail.Recent.Select(e => e.Stage));

        var missing = OperationLogDiagnostics.Read(Path.Combine(f.BaseDir, "并不存在", "app.log"));
        Assert.Equal(0, missing.TotalEntries); Assert.Empty(missing.Recent); Assert.Null(missing.ReadError);
    }

    [Fact]
    public void Diagnostics_ExportsLocalPlainTextReport_WithContextOverviewErrors_AndPreservesLog()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string logPath = Path.Combine(f.BaseDir, "导出 源", "logs", "app.log");
        var log = new FileOperationLog(logPath, true);
        log.Info("fullscreen-optimization", "界面操作=disable；成功=3；跳过=1；失败=2");
        log.Error("lock-game-settings", "game.cfg：解除只读属性失败：权限不足", "game.cfg", "TWEAK_FAILED");
        log.Info("settings", "设置已保存：本地日志=开启");
        var snapshot = OperationLogDiagnostics.Read(logPath, 50);
        string logBefore = File.ReadAllText(logPath);
        var at = new DateTimeOffset(2026, 12, 24, 21, 30, 0, TimeSpan.FromHours(8));
        var context = new DiagnosticReportContext("ClientTune", "1.1", true, "附加组件：可清理 2 项，已选 1 项；全屏优化：禁用 0/6；设置锁定：锁定 0/3");
        string reportDir = Path.Combine(f.BaseDir, "诊断 报告");
        string path = OperationLogDiagnostics.ExportReport(context, snapshot, reportDir, at);

        Assert.True(File.Exists(path));
        Assert.EndsWith("ClientTune-diagnostics-20261224-213000-000.txt", path);
        Assert.Equal(new[] { path }, Directory.GetFiles(reportDir));
        string report = File.ReadAllText(path);
        Assert.Contains("ClientTune 本地诊断报告", report);
        Assert.Contains("程序版本：ClientTune 1.1", report);
        Assert.Contains("当前权限：已提升（管理员）", report);
        Assert.Contains("概览：" + context.OverviewText, report);
        Assert.Contains("日志统计：3 条，其中信息 2 条、错误 1 条", report);
        Assert.Contains("==== 最近错误", report);
        Assert.Contains("[ERROR] lock-game-settings · game.cfg：解除只读属性失败：权限不足（条目：game.cfg） [TWEAK_FAILED]", report);
        Assert.Contains("界面操作=disable；成功=3", report);
        Assert.Contains("仅在本机生成", report);
        Assert.Contains("不含文件内容", report);
        Assert.Equal(logBefore, File.ReadAllText(logPath)); // 仅读取与导出，不改动原始日志。
    }

    [Fact]
    public void RemovedHistoryHintSettings_AreNotSerialized_AndLegacyFieldsAreIgnored()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        Assert.Null(typeof(AppSettings).GetProperty("RetentionEnabled"));
        Assert.Null(typeof(AppSettings).GetProperty("RetentionDays"));
        Assert.Null(typeof(ScannedItem).GetProperty("ResurrectionNote"));
        Assert.Null(typeof(AppPaths).GetProperty("HistoryFile"));
        Assert.Null(Type.GetType("ClientTune.Core.IHistoryStore, ClientTune.Core"));

        string path = Path.Combine(f.BaseDir, "设置 兼容", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"LoggingEnabled\":false,\"QuarantineDirectory\":\"C:\\\\不存在的旧测试路径\",\"RetentionEnabled\":true,\"RetentionDays\":7}");
        var store = new JsonSettingsStore(path);
        AppSettings loaded = store.Load();
        Assert.False(loaded.LoggingEnabled);
        Assert.Equal("C:\\不存在的旧测试路径", loaded.QuarantineDirectory);
        store.Save(loaded);
        string saved = File.ReadAllText(path);
        Assert.Contains("LoggingEnabled", saved);
        Assert.DoesNotContain("Retention", saved, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("History", saved, StringComparison.OrdinalIgnoreCase);
    }
}

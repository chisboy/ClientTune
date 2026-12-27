namespace ClientTune.Core;

/// <summary>英雄联盟内置清理条目表；WeGame 条目集中在 WeGameCatalog。所有条目与 docs/清理范围与判定规则.md 同步维护。</summary>
public sealed class ItemCatalog : IItemCatalog
{
    public static readonly IReadOnlyList<CleanItemDefinition> BuiltIn = new CleanItemDefinition[]
    {
        // ---------------- Tier 0：纯日志与临时文件 ----------------
        new("logs.leagueclient", "客户端日志", "清理 LeagueClient 顶层 *.log。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "LeagueClient", "*.log", true, false,
            "参考项目 A（LOL-WeGame-Cleanup-Tool）", "日志会在下次启动时重新生成。"),
        new("logs.game", "游戏日志", "清空 Game\\Logs 目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Game\\Logs", null, true, false,
            "参考项目 A", "日志会在下次运行时重新生成。"),
        new("logs.launcher", "启动器日志", "清空 Launcher\\log 目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Launcher\\log", null, true, false,
            "参考项目 A", "日志会在下次启动时重新生成。"),
        new("logs.riotclient", "Riot Client 日志", "清空 Riot Client\\log 目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\log", null, false, false,
            "参考项目 A", "日志会在下次启动时重新生成。"),
        new("logs.riotlogin", "Riot 登录日志", "清空 Riot Client Data\\User Data\\Logs 目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client Data\\User Data\\Logs", null, false, false,
            "参考项目 A", "登录日志会在下次启动时重新生成。"),
        new("logs.cross", "Cross 日志", "清空 Cross\\Log 目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Cross\\Log", null, true, false,
            "参考项目 A", "日志会在下次运行时重新生成。"),
        // 路径：R_L\LeagueClient\Logs（递归日志文件）；清理后：日志重新生成，首次启动稍慢；目录树保留；Tier 0 运行中可清理，被占用文件跳过。
        new("logs.leagueclient_logs", "LeagueClient 子目录日志", "清理 LeagueClient\\Logs 下的日志文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "LeagueClient\\Logs", null, true, true,
            "ClientTune 清理策略分析", "日志会在下次启动时重新生成。"),
        // 路径：R_L\TCLS\TLog（递归诊断日志）；清理后：登录/启动诊断日志重新生成；不触碰 TCLS\TenProtect；Tier 0 运行中可清理，被占用文件跳过。
        new("logs.tcls_tlog", "TCLS 诊断日志", "清理 TCLS\\TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "TCLS\\TLog", null, true, true,
            "ClientTune 清理策略分析", "诊断日志会在下次启动时重新生成。"),
        // 路径：R_L\Riot Client\Logs（递归日志文件）；清理后：Riot Client 日志重新生成；不触碰 Riot Client Data\User Data；Tier 0 运行中可清理，被占用文件跳过。
        new("logs.riotclient_logs", "Riot Client 子目录日志", "清理 Riot Client\\Logs 下的日志文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "Riot Client\\Logs", null, true, true,
            "ClientTune 清理策略分析", "日志会在下次启动时重新生成。"),
        // 路径：R_L\Cross\TLog（递归诊断日志）；清理后：Cross 组件诊断日志重新生成，Cross 程序体保留；Tier 0 运行中可清理，被占用文件跳过。
        new("logs.cross_tlog", "Cross 诊断日志", "清理 Cross\\TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "Cross\\TLog", null, true, true,
            "ClientTune 清理策略分析", "诊断日志会在下次运行时重新生成。"),
        // 路径：R_L\Game\Saved\Logs（递归日志文件）；清理后：游戏保存区日志重新生成；不触碰 Game\Config 与 Game\DATA\FINAL；Tier 0 运行中可清理，被占用文件跳过。
        new("logs.game_saved", "游戏 Saved 日志", "清理 Game\\Saved\\Logs 下的日志文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "Game\\Saved\\Logs", null, true, true,
            "ClientTune 清理策略分析", "日志会在下次运行时重新生成。"),
        new("tmp.tcls", "启动器临时文件", "清理 TCLS 顶层 *.tmp 临时文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "TCLS", "*.tmp", true, false,
            "参考项目 A", "已安装的客户端文件不受影响。"),
        new("tmp.tcls_config", "启动器配置临时文件", "清理 TCLS\\config 顶层 *.tmp 临时文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "TCLS\\config", "*.tmp", true, false,
            "参考项目 A", "正式配置不受影响。"),

        // ---------------- Tier 1：缓存、历史备份与可重建残留 ----------------
        new("cache.update", "更新缓存", "移除 tiny_cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "tiny_cache", null, true, false,
            "参考项目 A", "下次更新时需重新下载。"),
        new("cache.webview", "内嵌页面缓存", "移除 Game\\Saved\\webcache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "Game\\Saved\\webcache", null, true, false,
            "参考项目 A", "缓存会重新生成，首次打开页面稍慢。"),
        // 路径：R_L\LeagueClient\Cache（整树缓存）；清理后：CEF 缓存重新生成，首次打开客户端页面稍慢；Cookies/Local Storage 保护段自动保留；Tier 1 运行中可清理，被占用文件跳过。
        new("cache.leagueclient", "LeagueClient 内嵌浏览器缓存", "移除 LeagueClient\\Cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "LeagueClient\\Cache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次页面加载稍慢。"),
        // 路径：R_L\Riot Client\Cache（整树缓存）；清理后：客户端缓存重新生成，首次页面加载稍慢；不影响账号配置；Tier 1 运行中可清理，被占用文件跳过。
        new("cache.riotclient", "Riot Client 缓存", "移除 Riot Client\\Cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "Riot Client\\Cache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次页面加载稍慢。"),
        // 路径：R_L\TCLS\QBBlink\Cache（整树缓存）；清理后：内嵌浏览器缓存重新生成，首次活动/登录页稍慢；不触碰 QBBlink 程序文件；Tier 1 运行中可清理，被占用文件跳过。
        new("cache.qbblink", "QBBlink 内嵌浏览器缓存", "移除 TCLS\\QBBlink\\Cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "TCLS\\QBBlink\\Cache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次打开活动页稍慢。"),
        // 路径：R_L\LeagueClient\Crashpad\reports 与 completed（递归报告文件）；清理后：崩溃转储与元数据移入隔离区，仅丢失排障资料；不触碰 Crashpad 程序文件；Tier 1 运行中可清理，被占用文件跳过。
        new("crash.leagueclient", "LeagueClient 崩溃报告", "清理 LeagueClient\\Crashpad 的 reports 和 completed 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\Crashpad\\reports;LeagueClient\\Crashpad\\completed", null, true, true,
            "ClientTune 清理策略分析", "旧的崩溃记录会被移除，不影响客户端运行。"),
        // 路径：R_L\Riot Client\Crashpad\reports 与 completed（递归报告文件）；清理后：崩溃转储与元数据移入隔离区，仅丢失排障资料；不触碰 Crashpad 程序文件；Tier 1 运行中可清理，被占用文件跳过。
        new("crash.riotclient", "Riot Client 崩溃报告", "清理 Riot Client\\Crashpad 的 reports 和 completed 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\Crashpad\\reports;Riot Client\\Crashpad\\completed", null, true, true,
            "ClientTune 清理策略分析", "旧的崩溃记录会被移除，不影响客户端运行。"),
        new("bak.tinydl", "旧版下载器备份", "移除 Launcher\\TinyDL.exe.bak。", RiskTier.CachesAndBackups, CleanActionKind.MoveSingleFile, "Launcher\\TinyDL.exe.bak", null, true, false,
            "参考项目 A", "当前下载器不受影响，备份已移入恢复中心。"),
        new("bak.crashreporter", "旧版崩溃上报组件备份", "移除 Launcher\\crash_report_helper.dll.bak。", RiskTier.CachesAndBackups, CleanActionKind.MoveSingleFile, "Launcher\\crash_report_helper.dll.bak", null, true, false,
            "参考项目 A", "当前组件不受影响，备份已移入恢复中心。"),
        new("bak.tcls", "启动器配置备份", "清理 TCLS 和 TCLS\\config 顶层 *.bak 文件。", RiskTier.CachesAndBackups, CleanActionKind.DeleteMatchingFiles, "TCLS;TCLS\\config", "*.bak", true, false,
            "参考项目 A", "当前配置不受影响。"),

        // ---------------- Tier 2：腾讯附加组件（默认关） ----------------
        new("addon.cross", "Cross 组件", "清空 Cross 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Cross", null, true, false,
            "LOLClear / lol-optimize-tool", "登录、活动或辅助功能可能异常，更新或修复后可能恢复。"),
        new("addon.networkassist", "NetworkAssist 网络辅助组件", "清空 LeagueClient\\NetworkAssist 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\NetworkAssist", null, true, false,
            "LOLClear / lol-optimize-tool", "网络辅助功能可能不可用，更新时可能恢复。"),
        new("addon.feedback", "FeedBack 反馈组件", "移除 LeagueClient\\FeedBack 目录。", RiskTier.TencentAddons, CleanActionKind.MoveSingleDirectory, "LeagueClient\\FeedBack", null, true, false,
            "LOLClear / lol-optimize-tool", "客户端反馈入口可能消失，对局不受影响。目录可还原。"),
        new("addon.gvoicelog", "GVoice 日志", "清空 LeagueClient\\GVoiceLog 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\GVoiceLog", null, true, true,
            "LOLClear", "日志会被移除，通常不影响语音功能。"),
        new("addon.gvoiceqos", "GVoice 质量统计", "清空 LeagueClient\\GVoiceTQos 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\GVoiceTQos", null, true, true,
            "LOLClear", "可能影响语音功能，更新时可能恢复。"),
        new("addon.riot_cross", "Riot Client Cross 组件", "清空 Riot Client\\Cross 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\Cross", null, false, false,
            "LOLClear", "相关页面或登录辅助功能可能异常，更新时可能恢复。"),
        new("addon.riot_gvoicelog", "Riot Client 语音日志", "清空 Riot Client\\GVoiceLog 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\GVoiceLog", null, false, false,
            "LOLClear", "只影响语音诊断日志，运行时会重新生成。"),
        new("addon.launcher_txsso", "启动器 TXSSO 登录模块", "清空 Launcher\\txsso 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Launcher\\txsso", null, true, true,
            "LOLClear", "启动器登录可能失败，需更新或修复恢复。"),
        new("addon.launcher_teniodl", "启动器 TenioDL 下载模块", "清空 Launcher\\Tenio\\TenioDL 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Launcher\\Tenio\\TenioDL", null, true, true,
            "LOLClear", "下载或更新可能异常，更新时可能恢复。"),
        new("addon.tcls_teniodl", "TCLS TenioDL 下载器", "清空 TCLS\\Tenio\\TenioDL 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "TCLS\\Tenio\\TenioDL", null, true, true,
            "LOLClear", "下载或更新可能异常，更新时可能恢复。"),

        // ---------------- Tier 3：可执行文件 / 外部组件（默认关，强警告） ----------------
        new("risky.wegame_launcher", "WeGameLauncher 启动器目录", "移除游戏根目录下的 WeGameLauncher 目录。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleDirectory, "WeGameLauncher", null, true, false,
            "lol-optimize-tool", "通过 WeGame 启动游戏可能受影响，目录已移入恢复中心，可还原。"),
        new("risky.qbblink_browser", "QBBlink 内嵌浏览器", "移除 TCLS\\QBBlink\\tgp_minibrowser.exe。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleFile, "TCLS\\QBBlink\\tgp_minibrowser.exe", null, true, false,
            "LOLClear", "登录页、活动页或第三方登录可能受影响，文件已移入恢复中心，可还原。"),
        new("risky.tpdownload", "TPDownload 更新组件", "移除 Game\\TPDownload.dll。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleFile, "Game\\TPDownload.dll", null, true, false,
            "LOLClear", "更新或文件校验可能受影响，文件已移入恢复中心，可还原。"),
        new("risky.yxq_nethelper", "yxq_nethelper 外部组件", "移除 Program Files (x86)\\yxq_nethelper 目录，位于游戏根目录外。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleDirectory, "{ProgramFilesX86}\\yxq_nethelper", null, true, false,
            "lol-optimize-tool", "可能影响其他程序，目录已移入恢复中心，可还原。", null, false, true),

    };

    private readonly Dictionary<string, CleanItemDefinition> _index = BuiltIn.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CleanItemDefinition> Items => BuiltIn;

    public CleanItemDefinition? Find(string id) => _index.TryGetValue(id, out var def) ? def : null;

    /// <summary>允许使用的通配模式（INV-04）。</summary>
    public static readonly IReadOnlySet<string> AllowedPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "*.log", "*.tmp", "*.bak" };
}
namespace ClientTune.Core;

/// <summary>内置清理条目表，所有条目在此集中声明；与 docs/清理范围与判定规则.md 同步维护。</summary>
public sealed class ItemCatalog : IItemCatalog
{
    public static readonly IReadOnlyList<CleanItemDefinition> BuiltIn = new CleanItemDefinition[]
    {
        // ---------------- Tier 0：纯日志与临时文件 ----------------
        new("logs.leagueclient", "客户端日志", "删除 LeagueClient 下的顶层 *.log，保留目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "LeagueClient", "*.log", true, false,
            "参考项目 A（LOL-WeGame-Cleanup-Tool）", "只移除日志文件，下次运行时重新生成。"),
        new("logs.game", "游戏与客户端日志", "清空 Game\\Logs 的内容，保留 Logs 目录本身。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Game\\Logs", null, true, false,
            "参考项目 A", "只移除对局与客户端日志，下次运行重新生成。"),
        new("logs.launcher", "启动器日志", "清空 Launcher\\log 的内容，保留目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Launcher\\log", null, true, false,
            "参考项目 A", "只移除启动器日志，下次启动重新生成。"),
        new("logs.riotclient", "Riot 客户端日志", "清空 Riot Client\\log 的内容（仅 Riot 结构存在时显示）。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\log", null, false, false,
            "参考项目 A", "只移除 Riot Client 日志，下次运行重新生成。"),
        new("logs.riotlogin", "Riot 登录日志", "清空 Riot Client Data\\User Data\\Logs 的内容（仅存在时显示）。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client Data\\User Data\\Logs", null, false, false,
            "参考项目 A", "只移除登录日志，不读取或修改账号配置。"),
        new("logs.cross", "腾讯组件日志", "清空 Cross\\Log 的内容，保留目录。", RiskTier.LogsAndTemp, CleanActionKind.DeleteContentsKeepDirectory, "Cross\\Log", null, true, false,
            "参考项目 A", "只移除 Cross 组件日志，下次运行重新生成。"),
        new("tmp.tcls", "启动器临时文件", "TCLS 目录下顶层 *.tmp 临时文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "TCLS", "*.tmp", true, false,
            "参考项目 A", "移除启动器残留临时文件，不影响已安装的客户端。"),
        new("tmp.tcls_config", "启动器配置临时文件", "TCLS\\config 目录下顶层 *.tmp 临时文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "TCLS\\config", "*.tmp", true, false,
            "参考项目 A", "移除配置写入的临时残留，不影响正式配置。"),

        // ---------------- Tier 1：缓存、历史备份与可重建残留 ----------------
        new("cache.update", "更新下载缓存", "整个 tiny_cache 目录（下载缓存，可重建）。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "tiny_cache", null, true, false,
            "参考项目 A", "移除更新缓存，下次更新需重新下载。"),
        new("cache.webview", "内嵌浏览器缓存", "整个 Game\\Saved\\webcache 目录（内嵌页面缓存，可重建）。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "Game\\Saved\\webcache", null, true, false,
            "参考项目 A", "移除内嵌页面缓存；再次打开相关页面会重新生成，首次稍慢。"),
        new("bak.tinydl", "旧版下载器备份", "只处理旧版下载器备份 Launcher\\TinyDL.exe.bak，不涉及当前下载器。", RiskTier.CachesAndBackups, CleanActionKind.MoveSingleFile, "Launcher\\TinyDL.exe.bak", null, true, false,
            "参考项目 A", "移除旧版下载器备份，不影响当前下载器。"),
        new("bak.crashreporter", "旧版崩溃上报 DLL 备份", "只处理旧版崩溃上报组件的备份 Launcher\\crash_report_helper.dll.bak，不涉及当前组件。", RiskTier.CachesAndBackups, CleanActionKind.MoveSingleFile, "Launcher\\crash_report_helper.dll.bak", null, true, false,
            "参考项目 A", "移除旧版崩溃上报组件的备份，不影响当前组件。"),
        new("bak.tcls", "启动器配置备份", "TCLS 与 TCLS\\config 下顶层的 *.bak 备份文件。", RiskTier.CachesAndBackups, CleanActionKind.DeleteMatchingFiles, "TCLS;TCLS\\config", "*.bak", true, false,
            "参考项目 A", "移除旧配置备份，当前配置不变。"),

        // ---------------- Tier 2：腾讯附加组件（默认关） ----------------
        new("addon.cross", "Cross 组件目录内容", "清空 Cross 目录内容，保留空目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Cross", null, true, false,
            "LOLClear / lol-optimize-tool", "Cross 组件可能用于登录、活动和辅助功能；清空后相关功能可能异常，更新或修复时可能重建。"),
        new("addon.networkassist", "NetworkAssist 网络辅助组件", "清空 LeagueClient\\NetworkAssist 的内容（保留目录本身）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\NetworkAssist", null, true, false,
            "LOLClear / lol-optimize-tool", "移除非核心的网络辅助组件后，相关网络辅助功能可能不可用，更新时可能重建。"),
        new("addon.feedback", "FeedBack 反馈组件", "将 LeagueClient\\FeedBack 整个目录移入隔离区。", RiskTier.TencentAddons, CleanActionKind.MoveSingleDirectory, "LeagueClient\\FeedBack", null, true, false,
            "LOLClear / lol-optimize-tool", "客户端内反馈和上报入口可能消失；核心对局不受影响，更新时可能重建。"),
        new("addon.gvoicelog", "GVoice 语音日志", "清空 LeagueClient\\GVoiceLog 的内容（保留目录本身）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\GVoiceLog", null, true, true,
            "LOLClear", "语音组件的日志和统计数据，通常不影响语音功能；目录结构可能随版本变化。"),
        new("addon.gvoiceqos", "GVoice 质量统计", "清空 LeagueClient\\GVoiceTQos 的内容（保留目录本身）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "LeagueClient\\GVoiceTQos", null, true, true,
            "LOLClear", "语音质量统计数据；能否安全移除随版本变化，移除后可能影响语音功能，更新时可能重建。"),
        new("addon.riot_cross", "Riot Client Cross", "清空 Riot Client\\Cross 的内容（仅 Riot 结构存在时显示）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\Cross", null, false, false,
            "LOLClear", "移除 Riot Client 的 Cross 组件后，相关页面或登录辅助功能可能异常，更新时可能重建。"),
        new("addon.riot_gvoicelog", "Riot Client 语音日志", "清空 Riot Client\\GVoiceLog 的内容（仅存在时显示）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Riot Client\\GVoiceLog", null, false, false,
            "LOLClear", "Riot Client 语音组件日志，只影响诊断；更新或运行时会重新生成。"),
        new("addon.launcher_txsso", "启动器 TXSSO 登录模块", "清空 Launcher\\txsso 的内容（保留目录本身）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Launcher\\txsso", null, true, true,
            "LOLClear", "移除后可能无法通过启动器登录，需要更新或修复恢复；目录结构随版本变化。"),
        new("addon.launcher_teniodl", "启动器 TenioDL 下载模块", "清空 Launcher\\Tenio\\TenioDL 的内容（保留目录本身）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "Launcher\\Tenio\\TenioDL", null, true, true,
            "LOLClear", "启动器下载模块及缓存；移除后下载或更新可能异常，更新时可能重建。"),
        new("addon.tcls_teniodl", "TCLS TenioDL 下载器", "清空 TCLS\\Tenio\\TenioDL 的内容（保留目录本身）。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "TCLS\\Tenio\\TenioDL", null, true, true,
            "LOLClear", "TCLS 下载器缓存及模块；移除后更新或下载可能异常，更新时可能重建。"),

        // ---------------- Tier 3：可执行文件 / 外部组件（默认关，强警告） ----------------
        new("risky.wegame_launcher", "WeGameLauncher 启动器目录", "将游戏根下的 WeGameLauncher 目录移入隔离区。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleDirectory, "WeGameLauncher", null, true, false,
            "lol-optimize-tool", "可能影响 WeGame 启动流程；通过 WeGame 启动游戏时相关功能可能不可用。目录整份保存在恢复中心，可还原。"),
        new("risky.qbblink_browser", "QBBlink 内嵌浏览器", "将 TCLS\\QBBlink\\tgp_minibrowser.exe 移入隔离区。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleFile, "TCLS\\QBBlink\\tgp_minibrowser.exe", null, true, false,
            "LOLClear", "内嵌浏览器；移除后登录页或活动页可能白屏。第三方登录若依赖它，将无法完成。可还原。"),
        new("risky.tpdownload", "TPDownload 更新组件 DLL", "将 Game\\TPDownload.dll 移入隔离区。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleFile, "Game\\TPDownload.dll", null, true, false,
            "LOLClear", "游戏目录内的下载与更新组件；移除后可能影响更新或文件校验。可还原。"),
        new("risky.yxq_nethelper", "外部 yxq_nethelper 组件", "将 Program Files 下的 yxq_nethelper 目录移入隔离区（位于游戏根外）。仅勾选且目录存在时处理。", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleDirectory, "{ProgramFilesX86}\\yxq_nethelper", null, true, false,
            "lol-optimize-tool", "该目录可能不属于英雄联盟，或被其他程序使用；移除后相关功能可能受影响。可还原。", null, false, true),

        // ---------------- 永不执行的只读研究项：仅展示，不可勾选 ----------------
        new("protected.tenprotect_tenio", "TenProtect\\Tenio（研究项）", "紧邻反作弊组件 TenProtect 的 Tenio 目录。受保护，仅展示，不清理。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "TCLS\\TenProtect\\Tenio", null, true, false,
            "LOLClear 脚本中的风险目标", "与反作弊和安全组件相邻，误删可能导致无法进入游戏或触发环境异常；本工具不会执行。", null, true),
        new("protected.tenprotect_tphelper_tenio", "TenProtect TPHelper\\Tenio（研究项）", "反作弊组件 TPHelper 下的 Tenio 目录。受保护，仅展示，不清理。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, "TCLS\\TenProtect\\TP\\TPHelper\\Tenio", null, true, false,
            "LOLClear 脚本中的风险目标", "与反作弊和安全组件相邻，误删可能导致无法进入游戏或触发环境异常；本工具不会执行。", null, true),
    };

    private readonly Dictionary<string, CleanItemDefinition> _index = BuiltIn.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CleanItemDefinition> Items => BuiltIn;

    public CleanItemDefinition? Find(string id) => _index.TryGetValue(id, out var def) ? def : null;

    /// <summary>允许使用的通配模式（INV-04）。</summary>
    public static readonly IReadOnlySet<string> AllowedPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "*.log", "*.tmp", "*.bak" };
}


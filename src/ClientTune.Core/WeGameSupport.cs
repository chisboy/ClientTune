using System.IO.Enumeration;

namespace ClientTune.Core;

/// <summary>WeGame 平台策略：沿用参考项目 LOL-WeGame-Cleanup-Tool v3.3 的双平台清理规则。四重硬特征为 wegame.exe + apps 目录 + data 目录 +（wgcore.dll 或 wgcore 目录）；仅处理日志、缓存、历史备份，活动日志 pallas.tlg / pallas_app.tlg 永不移动。</summary>
public sealed class WeGameRootDetector : IRootDetector
{
    public const string PlatformId = "wegame";
    public const string FeatureWebGameExe = "wegame.exe";
    public const string FeatureAppsDir = "apps";
    public const string FeatureDataDir = "data";
    public const string FeatureWgCoreDll = "wgcore.dll";
    public const string FeatureWgCoreDir = "wgcore";

    private readonly IPathPolicy _policy;
    private readonly IReadOnlyList<IRootCandidateSource> _sources;

    public WeGameRootDetector(IPathPolicy policy, IEnumerable<IRootCandidateSource> sources)
    {
        _policy = policy;
        _sources = sources.ToList();
    }

    public RootEvidence ValidateRoot(string candidate) => ValidateCore(candidate, out _);

    private RootEvidence ValidateCore(string candidate, out string? normalized)
    {
        normalized = null;
        var failures = new List<string>();
        string? norm = _policy.NormalizeRoot(candidate);
        if (norm == null)
        {
            failures.Add("路径形态无效：为空、UNC、盘符根、包含 .. 或设备路径");
            return new RootEvidence(false, false, false, false, failures.ToArray()) { Platform = PlatformId };
        }
        if (_policy.IsReparsePoint(norm))
        {
            failures.Add("根目录是重解析点（链接/junction），拒绝使用");
            return new RootEvidence(false, false, false, false, failures.ToArray()) { Platform = PlatformId };
        }
        if (!Directory.Exists(norm))
        {
            failures.Add("目录不存在");
            return new RootEvidence(false, false, false, false, failures.ToArray()) { Platform = PlatformId };
        }
        bool hasExe = File.Exists(Path.Combine(norm, "wegame.exe"));
        bool hasApps = Directory.Exists(Path.Combine(norm, "apps"));
        bool hasData = Directory.Exists(Path.Combine(norm, "data"));
        bool hasDll = File.Exists(Path.Combine(norm, "wgcore.dll"));
        bool hasDir = Directory.Exists(Path.Combine(norm, "wgcore"));
        bool hasCore = hasDll || hasDir;
        if (!hasExe) failures.Add($"缺少特征：{FeatureWebGameExe}");
        if (!hasApps) failures.Add($"缺少特征目录：{FeatureAppsDir}");
        if (!hasData) failures.Add($"缺少特征目录：{FeatureDataDir}");
        if (!hasCore) failures.Add($"缺少核心：{FeatureWgCoreDll} 或 {FeatureWgCoreDir}");
        // 复用 RootEvidence 的四个布尔位：依次对应 wegame.exe / apps / data / wgcore；Platform=wegame 标记平台语义。
        var evidence = new RootEvidence(hasExe, hasApps, hasData, hasCore, failures.ToArray())
        {
            LauncherEntryKind = hasDll ? FeatureWgCoreDll : hasDir ? FeatureWgCoreDir : string.Empty,
            Platform = PlatformId,
        };
        if (evidence.Passed) normalized = norm;
        return evidence;
    }

    public DetectedRoot? TryResolve(string candidate, string source, out RootEvidence evidence)
    {
        string trimmed = (candidate ?? string.Empty).Trim().Trim('"').Trim();
        if (Path.HasExtension(trimmed) && File.Exists(trimmed)) trimmed = Path.GetDirectoryName(trimmed) ?? trimmed;
        evidence = ValidateCore(trimmed, out string? norm);
        if (evidence.Passed && norm != null) return new DetectedRoot(norm, evidence, source);
        string? cur = null;
        var orig = _policy.NormalizeRoot(trimmed);
        if (orig != null)
        {
            try { cur = Path.GetDirectoryName(orig); } catch { cur = null; }
        }
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cur); depth++)
        {
            var parentEvidence = ValidateCore(cur, out string? parentNorm);
            if (parentEvidence.Passed && parentNorm != null)
            {
                evidence = parentEvidence;
                return new DetectedRoot(parentNorm, parentEvidence, source + "（子目录上溯）");
            }
            try { cur = Path.GetDirectoryName(cur); } catch { cur = null; }
        }
        return null;
    }

    public RootDetectionResult Detect()
    {
        var raw = new List<RootCandidate>();
        foreach (var src in _sources)
        {
            try { raw.AddRange(src.GetCandidates()); } catch (Exception) { }
        }
        var found = new List<DetectedRoot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cand in raw)
        {
            if (string.IsNullOrWhiteSpace(cand.Path)) continue;
            var resolved = TryResolve(cand.Path, cand.Source, out _);
            if (resolved == null) continue;
            if (!seen.Add(resolved.Path)) continue;
            found.Add(resolved);
        }
        // 所有通过四重硬特征校验的目录同等有效：按路径稳定排列；存在多个不同目录时全部保留，由调用方交用户确认。
        var ordered = found.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        bool ambiguous = ordered.Count > 1;
        return new RootDetectionResult(ordered, ordered.Count > 0 ? ordered[0] : null, ambiguous);
    }
}

/// <summary>WeGame 清理条目表（27 项；原 19 项编号与参考项目规则对应，8 项为 ClientTune 只读分析补充，统一与 docs/清理范围与判定规则.md 同步维护）。</summary>
public sealed class WeGameCatalog : IItemCatalog
{
    private const string WebViewRoot = @"apps\Pallas\tp_deps\webview_user_data\EBWebView";
    public static readonly IReadOnlyList<CleanItemDefinition> BuiltIn = new CleanItemDefinition[]
    {
        // 日志型条目只移走文件、保留目录结构（pallas 活动日志在策略中按名称排除）
        new("wegame.log", "WeGame 客户端日志", "清理根目录 log 下的日志文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "log", null, true, false,
            "参考项目 A（LOL-WeGame-Cleanup-Tool）", "日志会在下次运行时重新生成。"),
        new("wegame.tlog", "WeGame 诊断日志", "清理根目录 TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, "TLog", null, true, false,
            "参考项目 A", "诊断日志会在下次运行时重新生成。"),
        new("wegame.pallas_log", "Pallas 历史日志", "清理 apps\\Pallas\\log 下的历史日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"apps\Pallas\log", null, true, true,
            "参考项目 A", "活动日志 pallas.tlg 和 pallas_app.tlg 不受影响。"),
        new("wegame.rail_log", "Rail 日志", "清理 apps\\Rail\\log 下的日志文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"apps\Rail\log", null, true, true,
            "参考项目 A", "日志会在下次运行时重新生成。"),
        new("wegame.cross_log", "Cross 日志", "清理 apps\\Cross\\Log 下的日志文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"apps\Cross\Log", null, true, false,
            "参考项目 A", "日志会在下次运行时重新生成。"),
        new("wegame.tcls_tlog", "TCLS 诊断日志", "清理 tcls\\TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"tcls\TLog", null, true, false,
            "参考项目 A", "诊断日志会在下次启动时重新生成。"),
        // 路径：R_W\tcls\Tenio\TenioDL（递归下载器缓存/模块）；清理后：下载与更新可能异常，更新时可能重建；不触碰 TenProtect；Tier 2 在 WeGame/WeGameLauncher 运行中由进程守卫整条跳过，关闭后被占用文件仍跳过。
        new("wegame.tcls_teniodl", "TCLS TenioDL 下载器", "清空 tcls\\Tenio\\TenioDL 目录。", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, @"tcls\Tenio\TenioDL", null, true, true,
            "ClientTune 清理策略分析", "下载或更新可能异常，更新时可能恢复。"),
        // 路径：R_W\apps\Pallas\TLog（递归诊断日志）；清理后：Pallas 商城组件日志重新生成；保留目录结构，不触碰 Pallas 主体与 Data；Tier 0 运行中仍可清理，被占用文件跳过。
        new("wegame.pallas_tlog", "Pallas 诊断日志", "清理 apps\\Pallas\\TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"apps\Pallas\TLog", null, true, true,
            "ClientTune 清理策略分析", "诊断日志会在下次运行时重新生成。"),
        // 路径：R_W\apps\Rail\TLog（递归诊断日志）；清理后：Rail 组件日志重新生成；保留目录结构，不触碰 Rail 程序体；Tier 0 运行中仍可清理，被占用文件跳过。
        new("wegame.rail_tlog", "Rail 诊断日志", "清理 apps\\Rail\\TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"apps\Rail\TLog", null, true, true,
            "ClientTune 清理策略分析", "诊断日志会在下次运行时重新生成。"),
        // 路径：R_W\apps\Cross\TLog（递归诊断日志）；清理后：Cross 组件诊断日志重新生成；保留目录结构，不触碰 Cross 程序体；Tier 0 运行中仍可清理，被占用文件跳过。
        new("wegame.cross_tlog", "Cross 诊断日志", "清理 apps\\Cross\\TLog 下的诊断日志。", RiskTier.LogsAndTemp, CleanActionKind.DeleteFilesRecursiveKeepTree, @"apps\Cross\TLog", null, true, true,
            "ClientTune 清理策略分析", "诊断日志会在下次运行时重新生成。"),
        // 10-11：更新/商城缓存整目录
        new("wegame.tiny_cache", "WeGame 更新缓存", "移除 tiny_cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, "tiny_cache", null, true, false,
            "参考项目 A", "下次更新时需重新下载。"),
        new("wegame.pallas_tiny_cache", "Pallas 缓存", "移除 apps\\Pallas\\tiny_cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, @"apps\Pallas\tiny_cache", null, true, true,
            "参考项目 A", "缓存会重新生成。"),
        // 12：根目录 *.log，非递归
        new("wegame.root_logs", "WeGame 根目录日志", "清理根目录顶层 *.log 文件。", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "", "*.log", true, false,
            "参考项目 A", "只影响顶层日志，子目录和程序文件不受影响。"),
        // 13-14：单文件
        new("wegame.update_tmp", "WeGame 更新临时文件", "移除根目录下的 update.tmp。", RiskTier.LogsAndTemp, CleanActionKind.MoveSingleFile, "update.tmp", null, true, false,
            "参考项目 A", "已安装组件不受影响。"),
        new("wegame.mmog_backup", "WeGame 旧配置备份", "移除根目录下的 mmog_data.xml.bak。", RiskTier.CachesAndBackups, CleanActionKind.MoveSingleFile, "mmog_data.xml.bak", null, true, false,
            "参考项目 A", "当前 mmog_data.xml 不受影响，备份已移入恢复中心。"),
        // 15：游戏库重复备份（保留第一层 back_up）
        new("wegame.json_db_backup", "游戏库重复备份", "移除 data\\json_db\\back_up\\back_up 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, @"data\json_db\back_up\back_up", null, true, true,
            "参考项目 A", "只清理重复备份，目录已移入恢复中心。"),
        // 16：登录页广告缓存
        new("wegame.login_ad", "登录页广告缓存", "清理 tpf_ui\\res\\dl\\local_login_ad 下的缓存文件。", RiskTier.CachesAndBackups, CleanActionKind.DeleteFilesRecursiveKeepTree, @"tpf_ui\res\dl\local_login_ad", null, true, true,
            "参考项目 A", "缓存会重新生成，资源包不受影响。"),
        // 17-26：内嵌 WebView 缓存整目录
        new("wegame.webview_cache", "内嵌浏览器缓存（Cache）", "移除 EBWebView\\Default\\Cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\Cache", null, true, true,
            "参考项目 A", "缓存会重新生成，首次打开页面稍慢。"),
        new("wegame.webview_code_cache", "内嵌浏览器代码缓存（Code Cache）", "移除 EBWebView\\Default\\Code Cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\Code Cache", null, true, true,
            "参考项目 A", "缓存会重新生成，不影响登录状态。"),
        new("wegame.webview_gpu_shader_cache", "内嵌浏览器 GPU 着色器缓存（GrShaderCache）", "移除 EBWebView\\GrShaderCache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\GrShaderCache", null, true, true,
            "参考项目 A", "缓存会重新生成，不影响游戏资源文件。"),
        new("wegame.webview_component_cache", "内嵌浏览器组件缓存（component_crx_cache）", "移除 EBWebView\\component_crx_cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\component_crx_cache", null, true, true,
            "参考项目 A", "组件会按需重新下载，不影响账号配置。"),
        new("wegame.webview_shader_cache", "内嵌浏览器着色器缓存（ShaderCache）", "移除 EBWebView\\ShaderCache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\ShaderCache", null, true, true,
            "参考项目 A", "只影响 WebView 缓存，不涉及游戏 ShaderCache。"),
        new("wegame.webview_gpu_cache", "内嵌浏览器 GPU 缓存（GPUCache）", "移除 EBWebView\\Default\\GPUCache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\GPUCache", null, true, true,
            "参考项目 A", "缓存会重新生成，不影响登录状态。"),
        // 路径：W\Default\DawnCache（整树 GPU 派生缓存）；清理后：WebView 首次渲染稍慢并重新生成；不影响登录状态；Tier 1 运行中仍可清理，被占用文件跳过。
        new("wegame.webview_dawn_cache", "内嵌浏览器 Dawn 缓存（DawnCache）", "移除 EBWebView\\Default\\DawnCache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\DawnCache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次渲染稍慢。"),
        // 路径：W\Default\DawnGraphiteCache（整树 GPU 派生缓存）；清理后：WebView 首次渲染稍慢并重新生成；不影响登录状态；Tier 1 运行中仍可清理，被占用文件跳过。
        new("wegame.webview_dawn_graphite_cache", "内嵌浏览器 Dawn Graphite 缓存（DawnGraphiteCache）", "移除 EBWebView\\Default\\DawnGraphiteCache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\DawnGraphiteCache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次渲染稍慢。"),
        // 路径：W\Default\DawnWebGPUCache（整树 GPU 派生缓存）；清理后：WebView 首次渲染稍慢并重新生成；不影响登录状态；Tier 1 运行中仍可清理，被占用文件跳过。
        new("wegame.webview_dawn_webgpu_cache", "内嵌浏览器 Dawn WebGPU 缓存（DawnWebGPUCache）", "移除 EBWebView\\Default\\DawnWebGPUCache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\DawnWebGPUCache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次渲染稍慢。"),
        // 路径：W\Default\Media Cache（整树媒体缓存）；清理后：WebView 音视频首次播放重新缓冲并稍慢；不影响账号配置；Tier 1 运行中仍可清理，被占用文件跳过。
        new("wegame.webview_media_cache", "内嵌浏览器媒体缓存（Media Cache）", "移除 EBWebView\\Default\\Media Cache 目录。", RiskTier.CachesAndBackups, CleanActionKind.DeleteDirectoryTree, WebViewRoot + @"\Default\Media Cache", null, true, true,
            "ClientTune 清理策略分析", "缓存会重新生成，首次播放稍慢。"),
    };

    private readonly Dictionary<string, CleanItemDefinition> _index = BuiltIn.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<CleanItemDefinition> Items => BuiltIn;
    public CleanItemDefinition? Find(string id) => _index.TryGetValue(id, out var d) ? d : null;
}

/// <summary>WeGame 路径策略：声明目标白名单 + WeGame 专属受保护否决，不套用 LoL 的 Game\DATA 规则。</summary>
public sealed class WeGamePathPolicy : IPathPolicy
{
    public const string PallasLogId = "wegame.pallas_log";
    public static readonly string[] ActivePallasLogNames = { "pallas.tlg", "pallas_app.tlg" };

    private readonly PathPolicy _base;

    public WeGamePathPolicy(ISystemEnvironment env) { _base = new PathPolicy(env); }

    public string? NormalizeRoot(string? path) => _base.NormalizeRoot(path);
    public bool IsUnderRoot(string fullPath, string root) => _base.IsUnderRoot(fullPath, root);
    public bool IsReparsePoint(string path) => _base.IsReparsePoint(path);
    public FileAttributes? TryGetAttributes(string path) => _base.TryGetAttributes(path);

    public IReadOnlyList<string> GetTargetPaths(CleanItemDefinition definition, string root)
    {
        string? normRoot = _base.NormalizeRoot(root);
        return normRoot == null ? Array.Empty<string>() : GetTargetPathsNormalized(definition, normRoot);
    }

    /// <summary>等价于 GetTargetPaths(definition, normRoot)，但要求调用方保证 normRoot 已 NormalizeRoot。</summary>
    private List<string> GetTargetPathsNormalized(CleanItemDefinition definition, string normRoot)
    {
        var results = new List<string>();
        // 空 RelativePath 表示根目录本身（WeGame 根目录顶层 *.log 通配条目的枚举门）。
        if (string.IsNullOrWhiteSpace(definition.RelativePath))
        {
            results.Add(normRoot);
            return results;
        }
        // 非空路径复用英雄联盟的声明目标规范化逻辑：拒绝绝对路径与 .. 穿越。
        PathPolicy.AppendDeclaredTargets(definition.RelativePath, normRoot, results);
        return results;
    }

    public ProtectionVerdict Evaluate(CleanItemDefinition definition, string fullPath, string root)
    {
        if (definition.IsProtected) return ProtectionVerdict.Deny(ItemState.SkippedProtected, "RESEARCH_ITEM", "受保护的研究项，不执行");
        if (definition.Kind == CleanActionKind.ReplaceWithPlaceholder) return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "PLACEHOLDER_DISABLED", "占位文件方案默认不启用");
        if (definition.Kind == CleanActionKind.DeleteMatchingFiles && !PathPolicy.IsAllowedPattern(definition.SearchPattern))
            return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "PATTERN_NOT_ALLOWED", "通配模式不在允许清单内");
        string? normRoot = _base.NormalizeRoot(root);
        if (normRoot == null) return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "INVALID_ROOT", "WeGame 根无效");
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath) || fullPath.Split('\\', '/').Any(s => s == ".."))
            return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "TRAVERSAL", "路径为相对路径或包含穿越片段");
        string full;
        try { full = Path.GetFullPath(fullPath).TrimEnd('\\'); } catch { return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "INVALID_PATH", "路径无效"); }
        var targets = GetTargetPathsNormalized(definition, normRoot);
        if (targets.Count == 0) return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "NO_TARGET", "条目没有有效的声明目标");
        bool isTargetDir = targets.Any(t => string.Equals(full, t, StringComparison.OrdinalIgnoreCase));
        bool insideTarget = targets.Any(t => PathPolicy.IsSameOrInside(full, t));
        if (!insideTarget)
        {
            if (!PathPolicy.IsSameOrInside(full, normRoot)) return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "OUT_OF_ROOT", "路径不在已校验的 WeGame 根内");
            return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "NOT_DECLARED", "路径不在该条目声明的目标范围内");
        }
        if (definition.Kind == CleanActionKind.DeleteMatchingFiles)
        {
            if (!isTargetDir)
            {
                string? parentDir = Path.GetDirectoryName(full);
                bool directChild = parentDir != null && targets.Any(t => string.Equals(parentDir.TrimEnd('\\'), t, StringComparison.OrdinalIgnoreCase));
                if (!directChild) return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "NOT_DIRECT_CHILD", "通配条目只处理目标目录的顶层文件");
                string fileName = Path.GetFileName(full);
                if (string.IsNullOrEmpty(definition.SearchPattern) || !FileSystemName.MatchesSimpleExpression(definition.SearchPattern, fileName, ignoreCase: true))
                    return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "PATTERN_MISMATCH", "文件名不匹配条目的通配模式");
            }
        }
        // 合法目标目录本身（含根目录顶层通配的枚举门）放行；子内容继续经过受保护否决表。
        if (isTargetDir) return ProtectionVerdict.Allow();
        string name = Path.GetFileName(full);
        if (definition.Id == PallasLogId && ActivePallasLogNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            return ProtectionVerdict.Deny(ItemState.SkippedProtected, "ACTIVE_PALLAS_LOG", "活动日志正在写入，保留不移动：" + name);
        if (IsProtectedWeGamePath(full, normRoot, out string code, out string msg))
            return ProtectionVerdict.Deny(ItemState.SkippedProtected, code, msg);
        return ProtectionVerdict.Allow();
    }

    private static bool IsProtectedWeGamePath(string full, string normRoot, out string code, out string msg)
    {
        string name = Path.GetFileName(full);
        if (PathPolicy.IsShaderCacheName(name))
        { code = "PROTECTED_SHADERCACHE"; msg = "ShaderCache 系列文件受保护：" + name; return true; }
        foreach (var ext in PathPolicy.ProtectedExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { code = "PROTECTED_EXTENSION"; msg = "受保护的文件类型：" + name; return true; }
        }
        string rel = full.Length > normRoot.Length ? full[(normRoot.Length + 1)..].ToLowerInvariant() : string.Empty;
        string padded = "\\" + rel + "\\";
        // 参考项目保留边界：反外挂、登录态、语音 SDK、登录页浏览器、tpf_vfs、崩溃工具本体、账号/配置。
        foreach (var seg in new[] { "qbblinktrial", "tenprotect", "anticheat_expert", "voice", "tpf_vfs", "crash_x64", "cookies", "local storage" })
        {
            if (padded.Contains("\\" + seg + "\\", StringComparison.Ordinal)) { code = "WEGAME_PROTECTED_SEGMENT"; msg = $"位于 WeGame 保留边界（{seg}）内，拒绝处理：{rel}"; return true; }
        }
        if (padded.Contains("\\data\\config\\", StringComparison.Ordinal) || padded.Contains("\\apps\\pallas\\data\\", StringComparison.Ordinal) || padded.Contains("\\login\\", StringComparison.Ordinal))
        { code = "WEGAME_ACCOUNT_OR_CONFIG"; msg = $"账号或配置保留区域，拒绝处理：{rel}"; return true; }
        code = string.Empty; msg = string.Empty; return false;
    }
}
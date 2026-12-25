using System.Security;

namespace ClientTune.Infrastructure.Tuning;

/// <summary>全屏优化目标策略：分类标签 + 可执行文件名 + 所在目录（默认目录下解析为完整路径）。</summary>
public sealed record FullscreenOptimizationTarget(string Category, string Name, string Directory)
{
    public string FullPath => Path.GetFullPath(Path.Combine(Directory, Name));
}

/// <summary>模块一：为局外与局内客户端程序禁用 Windows 全屏优化（FSO）。仅在当前用户 HKCU\...\AppCompatFlags\Layers 中为存在的 exe 写入 DISABLEDXMAXIMIZEDWINDOWEDMODE（等效于「属性 → 兼容性 → 禁用全屏优化」），不修改 exe。</summary>
public sealed class FullscreenOptimizationService
{
    public const string ModuleName = "disable-fullscreen-optimizations";
    public const string DisabledFlag = "DISABLEDXMAXIMIZEDWINDOWEDMODE";
    public const string OperationDisable = "disable";
    public const string OperationRestore = "restore";
    public const string ExternalClientCategory = "局外客户端";
    public const string InGameClientCategory = "局内客户端";

    /// <summary>「禁用全屏优化」的作用：Windows 不再以 DWM 全屏自动增强、伪独占/翻转呈现优化等接管目标程序的全屏呈现，程序按自身传统全屏路径运行，可减少输入延迟、帧时间抖动、黑屏切换或叠加层引起的卡顿。仅对当前用户的指定 exe 生效，不改游戏资源，也不等于关闭全局游戏模式。</summary>
    public const string EffectDescription = "禁用全屏优化后，目标程序不走 Windows 的全屏合成优化，按自身全屏路径运行，用于改善输入延迟、帧时间波动和叠加层兼容性。只写当前用户的程序兼容性标记，不改 exe。";

    /// <summary>关闭「禁用全屏优化」的实际效果，供报告与界面说明使用。</summary>
    public const string RestoreEffectDescription = "只从六个程序的当前用户兼容性标记中移除 DISABLEDXMAXIMIZEDWINDOWEDMODE，恢复 Windows 默认全屏优化。其他标记（如 RUNASADMIN、HIGHDPIAWARE、WIN8RTM）保留，不改 exe，也不影响其他程序。";

    /// <summary>局外客户端四个可执行文件名（位于 LeagueClient 目录），顺序稳定以便逐项核对。</summary>
    public static IReadOnlyList<string> DefaultClientFileNames { get; } = Array.AsReadOnly(new[]
    {
        "LeagueClient.exe",
        "LeagueClientUx.exe",
        "LeagueClientUxRender.exe",
        "LeagueCrashHandler64.exe",
    });

    /// <summary>局内客户端两个可执行文件名（位于英雄联盟的 Game 目录），顺序稳定。</summary>
    public static IReadOnlyList<string> DefaultGameFileNames { get; } = Array.AsReadOnly(new[]
    {
        "League of Legends.exe",
        "LeagueCrashHandler64.exe",
    });

    /// <summary>完整默认策略：四个「局外客户端」与两个「局内客户端」。路径相对 WeGameApps 根：英雄联盟\LeagueClient\{LeagueClient.exe, LeagueClientUx.exe, LeagueClientUxRender.exe, LeagueCrashHandler64.exe}；英雄联盟\Game\League of Legends.exe；英雄联盟\Game\LeagueCrashHandler64.exe。同名 LeagueCrashHandler64.exe 位于不同目录，是分类不同的两条独立目标，不合并。</summary>
    public static IReadOnlyList<FullscreenOptimizationTarget> DefaultTargets { get; } = Array.AsReadOnly(new[]
    {
        new FullscreenOptimizationTarget(ExternalClientCategory, "LeagueClient.exe", TuningDefaults.LeagueClientDirectory),
        new FullscreenOptimizationTarget(ExternalClientCategory, "LeagueClientUx.exe", TuningDefaults.LeagueClientDirectory),
        new FullscreenOptimizationTarget(ExternalClientCategory, "LeagueClientUxRender.exe", TuningDefaults.LeagueClientDirectory),
        new FullscreenOptimizationTarget(ExternalClientCategory, "LeagueCrashHandler64.exe", TuningDefaults.LeagueClientDirectory),
        new FullscreenOptimizationTarget(InGameClientCategory, "League of Legends.exe", TuningDefaults.GameDirectory),
        new FullscreenOptimizationTarget(InGameClientCategory, "LeagueCrashHandler64.exe", TuningDefaults.GameDirectory),
    });

    private readonly ICompatibilityFlagStore _store;

    public FullscreenOptimizationService(ICompatibilityFlagStore? store = null) => _store = store ?? new RegistryCompatibilityFlagStore();

    /// <summary>只读检查六个目标的实际状态：存在的 exe 计数，其中含 DISABLEDXMAXIMIZEDWINDOWEDMODE 的为 Enabled。不执行写入或删除；单项读取失败计为 Unreadable 并继续。</summary>
    public FullscreenOptimizationStatus InspectStatus(string? leagueClientDirectory = null, string? gameDirectory = null)
    {
        string clientDir = Path.GetFullPath(string.IsNullOrWhiteSpace(leagueClientDirectory) ? TuningDefaults.LeagueClientDirectory : leagueClientDirectory.Trim());
        string inGameDir = Path.GetFullPath(string.IsNullOrWhiteSpace(gameDirectory) ? TuningDefaults.GameDirectory : gameDirectory.Trim());
        int installed = 0, enabled = 0, notEnabled = 0, missing = 0, unreadable = 0;
        foreach (var target in DefaultTargets)
        {
            string dir = target.Category == ExternalClientCategory ? clientDir : inGameDir;
            string path = Path.GetFullPath(Path.Combine(dir, target.Name));
            if (!File.Exists(path)) { missing++; continue; }
            installed++;
            try
            {
                if (CompatibilityFlagCodec.ContainsFlag(_store.GetValue(path), DisabledFlag)) enabled++; else notEnabled++;
            }
            catch (Exception) { unreadable++; }
        }
        return new FullscreenOptimizationStatus(installed, enabled, notEnabled, missing, unreadable, DateTimeOffset.Now);
    }

    /// <summary>逐项处理六个默认目标；单个文件缺失、权限不足或验证失败不中断其余文件。两个目录参数仅用于自定义安装位置/隔离验收，省略时使用默认的 LeagueClient 与 Game；文件名参数同样可省略，默认先处理四个局外客户端，再处理两个局内客户端。</summary>
    public FullscreenOptimizationReport Execute(
        string? leagueClientDirectory = null,
        string? gameDirectory = null,
        IEnumerable<string>? externalFileNames = null,
        IEnumerable<string>? inGameFileNames = null)
    {
        string clientDir = Path.GetFullPath(string.IsNullOrWhiteSpace(leagueClientDirectory) ? TuningDefaults.LeagueClientDirectory : leagueClientDirectory.Trim());
        string inGameDir = Path.GetFullPath(string.IsNullOrWhiteSpace(gameDirectory) ? TuningDefaults.GameDirectory : gameDirectory.Trim());
        var report = new FullscreenOptimizationReport { TargetDirectory = clientDir, GameDirectory = inGameDir };
        ProcessGroup(report, clientDir, NormalizeNames(externalFileNames ?? DefaultClientFileNames), ExternalClientCategory);
        ProcessGroup(report, inGameDir, NormalizeNames(inGameFileNames ?? DefaultGameFileNames), InGameClientCategory);
        return report;
    }

    /// <summary>关闭禁用全屏优化（还原）：使用与 Execute 相同的六个目标与分类，仅移除本工具写入的标记并回读验证。无该标记的程序跳过；值中还有其他标记时保留并按 "~ 标记..." 写回；移除后无任何标记则删除整条 Layers 值。单项缺失、权限不足或回读失败不中断其余文件，且绝不修改 exe。</summary>
    public FullscreenOptimizationReport Restore(
        string? leagueClientDirectory = null,
        string? gameDirectory = null,
        IEnumerable<string>? externalFileNames = null,
        IEnumerable<string>? inGameFileNames = null)
    {
        string clientDir = Path.GetFullPath(string.IsNullOrWhiteSpace(leagueClientDirectory) ? TuningDefaults.LeagueClientDirectory : leagueClientDirectory.Trim());
        string inGameDir = Path.GetFullPath(string.IsNullOrWhiteSpace(gameDirectory) ? TuningDefaults.GameDirectory : gameDirectory.Trim());
        var report = new FullscreenOptimizationReport { TargetDirectory = clientDir, GameDirectory = inGameDir, Operation = OperationRestore, Effect = RestoreEffectDescription };
        RestoreGroup(report, clientDir, NormalizeNames(externalFileNames ?? DefaultClientFileNames), ExternalClientCategory);
        RestoreGroup(report, inGameDir, NormalizeNames(inGameFileNames ?? DefaultGameFileNames), InGameClientCategory);
        return report;
    }

    private static List<string> NormalizeNames(IEnumerable<string> names) => names
        .Where(n => !string.IsNullOrWhiteSpace(n))
        .Select(n => n.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private void ProcessGroup(FullscreenOptimizationReport report, string directory, IEnumerable<string> names, string category)
    {
        bool directoryExists = Directory.Exists(directory);
        foreach (string name in names)
        {
            string path = Path.GetFullPath(Path.Combine(directory, name));
            if (!File.Exists(path))
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Category = category, Status = TweakStatuses.Skipped,
                    Reason = directoryExists ? "文件不存在，已跳过" : "目标目录不存在，文件不存在，已跳过",
                });
                continue;
            }

            string? existing;
            try { existing = _store.GetValue(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, category, "读取兼容性标记失败：" + Describe(ex)));
                continue;
            }

            if (CompatibilityFlagCodec.ContainsFlag(existing, DisabledFlag))
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Category = category, Status = TweakStatuses.Skipped, Verified = true,
                    Reason = "已设置禁用标记，回读确认，无需重复写入",
                });
                continue;
            }

            string desired = CompatibilityFlagCodec.EnsureFlag(existing, DisabledFlag);
            try { _store.SetValue(path, desired); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, category, "写入兼容性标记失败：" + Describe(ex)));
                continue;
            }

            string? actual;
            try { actual = _store.GetValue(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, category, "回读注册表失败：" + Describe(ex)));
                continue;
            }

            if (!CompatibilityFlagCodec.ContainsFlag(actual, DisabledFlag))
            {
                report.Results.Add(Failed(name, path, category, $"回读验证失败：注册表值中缺少 {DisabledFlag}（实际：{actual ?? "空"}）"));
                continue;
            }

            report.Results.Add(new TweakFileResult
            {
                Name = name, Path = path, Category = category, Status = TweakStatuses.Success, Verified = true,
                Reason = $"已写入 {DisabledFlag}，回读通过" + (string.IsNullOrWhiteSpace(existing) ? string.Empty : "；原有其他标记已保留"),
            });
        }
    }

    private void RestoreGroup(FullscreenOptimizationReport report, string directory, IEnumerable<string> names, string category)
    {
        bool directoryExists = Directory.Exists(directory);
        foreach (string name in names)
        {
            string path = Path.GetFullPath(Path.Combine(directory, name));
            if (!File.Exists(path))
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Category = category, Status = TweakStatuses.Skipped,
                    Reason = directoryExists ? "文件不存在，已跳过" : "目标目录不存在，文件不存在，已跳过",
                });
                continue;
            }

            string? existing;
            try { existing = _store.GetValue(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, category, "读取兼容性标记失败：" + Describe(ex)));
                continue;
            }

            if (!CompatibilityFlagCodec.ContainsFlag(existing, DisabledFlag))
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Category = category, Status = TweakStatuses.Skipped, Verified = true,
                    Reason = "未设置禁用标记，无需移除",
                });
                continue;
            }

            string remaining = CompatibilityFlagCodec.RemoveFlag(existing, DisabledFlag);
            try
            {
                if (remaining.Length == 0) _store.DeleteValue(path);
                else _store.SetValue(path, remaining);
            }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, category, "移除兼容性标记失败：" + Describe(ex)));
                continue;
            }

            string? actual;
            try { actual = _store.GetValue(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, category, "回读注册表失败：" + Describe(ex)));
                continue;
            }

            bool removed = remaining.Length == 0 ? string.IsNullOrWhiteSpace(actual) : string.Equals(actual?.Trim(), remaining, StringComparison.OrdinalIgnoreCase);
            if (!removed)
            {
                string expected = remaining.Length == 0 ? "删除整条 Layers 值" : remaining;
                string why = CompatibilityFlagCodec.ContainsFlag(actual, DisabledFlag)
                    ? $"兼容性标记 {DisabledFlag} 仍存在"
                    : "实际值与移除标记后的预期值不符";
                report.Results.Add(Failed(name, path, category, $"回读验证失败：{why}（预期：{expected}；实际：{actual ?? "空"}）"));
                continue;
            }

            report.Results.Add(new TweakFileResult
            {
                Name = name, Path = path, Category = category, Status = TweakStatuses.Success, Verified = true,
                Reason = remaining.Length == 0
                    ? $"已移除 {DisabledFlag}，回读确认整条 Layers 值已删除，不再禁用此程序的全屏优化"
                    : $"已移除 {DisabledFlag}，回读通过；原有其他标记已保留",
            });
        }
    }

    private static TweakFileResult Failed(string name, string path, string category, string reason) => new()
    {
        Name = name, Path = path, Category = category, Status = TweakStatuses.Failed, Reason = reason, Verified = false,
    };

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException or SecurityException => $"权限不足，无法读写当前用户的兼容性标记：{ex.GetType().Name}：{ex.Message.TrimEnd('.', '。')}。请改用可写入当前用户注册表的账户运行。",
        IOException => "注册表读写失败：" + ex.Message,
        _ => ex.Message,
    };
}

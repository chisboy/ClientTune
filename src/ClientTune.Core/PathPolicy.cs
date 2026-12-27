namespace ClientTune.Core;

/// <summary>路径规范化、根归属、重解析点与受保护否决表（INV-02/03/04/05/06）。</summary>
public class PathPolicy : IPathPolicy
{
    public const string YxqNetHelperId = "risky.yxq_nethelper";

    private static readonly HashSet<string> NamedExceptionIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "bak.tinydl", "bak.crashreporter", "risky.qbblink_browser", "risky.tpdownload", "risky.wegame_launcher", "addon.feedback", YxqNetHelperId,
    };

    internal static readonly string[] ProtectedExtensions = { ".dll", ".exe", ".wad", ".wad.client", ".vfs" };

    /// <summary>通配模式白名单检查（INV-04）：LoL 与 WeGame 共用同一允许清单。</summary>
    internal static bool IsAllowedPattern(string? pattern)
        => !string.IsNullOrEmpty(pattern) && ItemCatalog.AllowedPatterns.Contains(pattern);

    /// <summary>ShaderCache* 文件名保护检查：LoL 与 WeGame 共用。</summary>
    internal static bool IsShaderCacheName(string name)
        => name.StartsWith("ShaderCache", StringComparison.OrdinalIgnoreCase);

    /// <summary>任一层级出现即否决的目录/文件名（不区分大小写）。</summary>
    private static readonly string[] ProtectedSegments = { "AntiCheatExpert", "tenprotect", "TP", "Local Storage", "Cookies", "rail_files" };

    private static readonly string[] NeverTouchDirs =
    {
        "Game\\DATA\\FINAL", "TFT", "LeagueClient\\Plugins", "Game\\Config",
        "Riot Client Data\\Metadata", "Launcher\\qbblinktrial",
    };

    private readonly ISystemEnvironment _env;

    public PathPolicy(ISystemEnvironment env) => _env = env;

    /// <summary>读取属性；null 表示不存在或无法读取（按拒绝处理）。测试可覆写以注入读取失败。</summary>
    protected virtual FileAttributes? TryReadAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    public FileAttributes? TryGetAttributes(string path) => TryReadAttributes(path);

    public bool IsReparsePoint(string path)
    {
        var attrs = TryReadAttributes(path);
        return attrs.HasValue && (attrs.Value & FileAttributes.ReparsePoint) != 0;
    }

    private static bool HasDotDotSegment(string path)
    {
        foreach (var seg in path.Split('\\', '/'))
        {
            if (seg == "..") return true;
        }
        return false;
    }

    public string? NormalizeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim().Trim('"').Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.StartsWith(@"\\?", StringComparison.Ordinal)) return null;
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal)) return null;
        if (HasDotDotSegment(trimmed)) return null;
        if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0])) return null; // 驱动器相对路径（如 C:）
        string full;
        try { full = Path.GetFullPath(trimmed); } catch { return null; }
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        string? driveRoot = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(driveRoot) || driveRoot.Length < 2) return null;
        string trimmedFull = full.TrimEnd('\\');
        if (string.Equals(trimmedFull, driveRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
        return trimmedFull;
    }

    public bool IsUnderRoot(string fullPath, string root)
    {
        var normRoot = NormalizeRoot(root);
        if (normRoot == null || string.IsNullOrEmpty(fullPath)) return false;
        string full;
        try { full = Path.GetFullPath(fullPath); } catch { return false; }
        full = full.TrimEnd('\\');
        if (!full.StartsWith(normRoot + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>仅做目录包含判断：candidate 等于或位于 directory 之下；两者应为已规范化的绝对路径。</summary>
    public static bool IsSameOrInside(string candidate, string directory)
    {
        string c = candidate.TrimEnd('\\');
        string d = directory.TrimEnd('\\');
        return string.Equals(c, d, StringComparison.OrdinalIgnoreCase) || c.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> GetTargetPaths(CleanItemDefinition definition, string root)
    {
        var results = new List<string>();
        if (definition.External)
        {
            string raw = definition.RelativePath
                .Replace("{ProgramFilesX86}", _env.ProgramFilesX86, StringComparison.OrdinalIgnoreCase)
                .Replace("{ProgramFiles}", _env.ProgramFiles, StringComparison.OrdinalIgnoreCase)
                .Replace("{SystemDrive}", _env.SystemDrive, StringComparison.OrdinalIgnoreCase);
            if (!Path.IsPathFullyQualified(raw)) return results;
            string full;
            try { full = Path.GetFullPath(raw); } catch { return results; }
            string? rawRoot = NormalizeRoot(full);
            if (rawRoot == null) return results;
            results.Add(rawRoot);
            return results;
        }
        string? normRoot = NormalizeRoot(root);
        if (normRoot == null) return results;
        AppendDeclaredTargets(definition.RelativePath, normRoot, results);
        return results;
    }

    /// <summary>把相对声明路径解析到已规范化的根之下；只接受确实位于根内的目标。</summary>
    internal static void AppendDeclaredTargets(string relativePath, string normRoot, List<string> results)
    {
        foreach (var rawSeg in relativePath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Path.IsPathRooted(rawSeg) || HasDotDotSegment(rawSeg)) continue;
            string combined;
            try { combined = Path.GetFullPath(Path.Combine(normRoot, rawSeg)); } catch { continue; }
            combined = combined.TrimEnd('\\');
            // normRoot 与 combined 均已由 GetFullPath 规范化，等价于 IsUnderRoot(combined, normRoot)，无需重复规范化。
            if (!IsUnderNormalizedRoot(combined, normRoot)) continue;
            results.Add(combined);
        }
    }

    private static bool IsUnderNormalizedRoot(string full, string normRoot)
        => full.Length > normRoot.Length && full.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase) && full[normRoot.Length] == '\\';

    /// <summary>等价于 GetTargetPaths(definition, normRoot)，但要求调用方保证 normRoot 已 NormalizeRoot。</summary>
    private IReadOnlyList<string> GetTargetPathsNormalized(CleanItemDefinition definition, string normRoot)
    {
        var results = new List<string>();
        AppendDeclaredTargets(definition.RelativePath, normRoot, results);
        return results;
    }

    public ProtectionVerdict Evaluate(CleanItemDefinition definition, string fullPath, string root)
    {
        if (definition.IsProtected) return ProtectionVerdict.Deny(ItemState.SkippedProtected, "RESEARCH_ITEM", "受保护的研究项，不执行");
        if (definition.Kind == CleanActionKind.ReplaceWithPlaceholder) return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "PLACEHOLDER_DISABLED", "占位文件方案默认不启用");
        if (definition.Kind == CleanActionKind.DeleteMatchingFiles)
        {
            if (!IsAllowedPattern(definition.SearchPattern))
                return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "PATTERN_NOT_ALLOWED", "通配模式不在允许清单内");
        }
        string? normRoot = NormalizeRoot(root);
        if (normRoot == null) return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "INVALID_ROOT", "游戏根无效");
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath) || HasDotDotSegment(fullPath))
            return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "TRAVERSAL", "路径为相对路径或包含穿越片段");
        string full;
        try { full = Path.GetFullPath(fullPath).TrimEnd('\\'); } catch { return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "INVALID_PATH", "路径无效"); }

        // normRoot 已规范化，full 也是 GetFullPath 结果，无需逐文件重复 NormalizeRoot / GetFullPath。
        var targets = definition.External ? GetTargetPaths(definition, normRoot) : GetTargetPathsNormalized(definition, normRoot);
        if (definition.External)
        {
            if (!string.Equals(definition.Id, YxqNetHelperId, StringComparison.OrdinalIgnoreCase))
                return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "EXTERNAL_NOT_ALLOWED", "不是已具名的外部组件");
            if (targets.Count != 1 || !IsSameOrInside(full, targets[0]))
                return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "OUT_OF_EXTERNAL_ROOT", "路径不在已声明外部组件目录内");
        }
        else
        {
            if (full.Length <= normRoot.Length || !IsUnderNormalizedRoot(full, normRoot)) return ProtectionVerdict.Deny(ItemState.SkippedOutOfRoot, "OUT_OF_ROOT", "路径不在已校验的游戏根内");
            bool declared = targets.Any(t => IsSameOrInside(full, t));
            if (!declared) return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "NOT_DECLARED", "路径不在该条目声明的目标范围内");
            if (definition.Kind == CleanActionKind.DeleteMatchingFiles)
            {
                // 通配条目仅匹配目标目录顶层文件（非递归）：目录自身放行用于扫描门控；其余路径须父目录等于目标目录且文件名匹配模式。
                bool isTargetDir = targets.Any(t => string.Equals(full, t, StringComparison.OrdinalIgnoreCase));
                if (!isTargetDir)
                {
                    string? parentDir = Path.GetDirectoryName(full);
                    bool directChild = parentDir != null && targets.Any(t => string.Equals(parentDir.TrimEnd('\\'), t, StringComparison.OrdinalIgnoreCase));
                    if (!directChild) return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "NOT_DIRECT_CHILD", "通配条目只处理目标目录的顶层文件");
                    string fileName = Path.GetFileName(full);
                    if (string.IsNullOrEmpty(definition.SearchPattern) || !System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(definition.SearchPattern, fileName, ignoreCase: true))
                        return ProtectionVerdict.Deny(ItemState.SkippedNotAllowed, "PATTERN_MISMATCH", "文件名不匹配条目的通配模式");
                }
            }
        }

        if (IsNeverTouch(full, normRoot, out string nvCode, out string nvMsg))
            return ProtectionVerdict.Deny(ItemState.SkippedProtected, nvCode, nvMsg);

        // 具名例外：仅按条目 Id 放行；上方检查已确认路径位于该条目声明的目标范围内。
        if (NamedExceptionIds.Contains(definition.Id))
        {
            return ProtectionVerdict.Allow();
        }

        if (IsGenericProtected(full, out string code, out string msg))
            return ProtectionVerdict.Deny(ItemState.SkippedProtected, code, msg);
        return ProtectionVerdict.Allow();
    }

    private static bool IsGenericProtected(string full, out string code, out string msg)
    {
        string name = Path.GetFileName(full);
        if (IsShaderCacheName(name))
        {
            code = "PROTECTED_SHADERCACHE"; msg = "ShaderCache 系列文件参与完整性校验，受保护"; return true;
        }
        foreach (var ext in ProtectedExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                code = "PROTECTED_EXTENSION"; msg = $"受保护的文件类型：{name}"; return true;
            }
        }
        code = string.Empty; msg = string.Empty; return false;
    }

    private static bool IsNeverTouch(string full, string normRoot, out string code, out string msg)
    {
        string rel = full.Length > normRoot.Length ? full[(normRoot.Length + 1)..] : string.Empty;
        foreach (var dir in NeverTouchDirs)
        {
            if (rel.Equals(dir, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                code = "NEVER_TOUCH"; msg = $"位于受保护目录 {dir}：{rel}"; return true;
            }
        }
        // 账号配置：Riot Client Data\User Data 下除 Logs 外一律不碰。
        const string userData = "Riot Client Data\\User Data";
        if (rel.Equals(userData, StringComparison.OrdinalIgnoreCase) ||
            (rel.StartsWith(userData + "\\", StringComparison.OrdinalIgnoreCase) &&
             !rel.StartsWith(userData + "\\Logs\\", StringComparison.OrdinalIgnoreCase) &&
             !rel.Equals(userData + "\\Logs", StringComparison.OrdinalIgnoreCase)))
        {
            code = "NEVER_TOUCH_ACCOUNT"; msg = $"Riot Client Data\\User Data 账号配置区域受保护：{rel}"; return true;
        }
        foreach (var seg in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var protectedSeg in ProtectedSegments)
            {
                if (seg.Equals(protectedSeg, StringComparison.OrdinalIgnoreCase))
                {
                    code = "PROTECTED_SEGMENT"; msg = $"路径包含受保护组件目录/名称 {protectedSeg}：{rel}"; return true;
                }
            }
        }
        code = string.Empty; msg = string.Empty; return false;
    }
}

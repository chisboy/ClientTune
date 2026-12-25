using System.Security;
using Microsoft.Win32;

namespace ClientTune.Infrastructure.Tuning;

/// <summary>兼容性标记存储抽象；生产实现写当前用户注册表，测试可注入内存实现。</summary>
public interface ICompatibilityFlagStore
{
    string? GetValue(string executablePath);
    void SetValue(string executablePath, string value);
    /// <summary>删除该 exe 的整条兼容性层值；值不存在视为成功。</summary>
    void DeleteValue(string executablePath);
}

/// <summary>Windows「属性 → 兼容性 → 禁用全屏优化/更改高 DPI 设置」使用的每用户兼容性层存储：HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers。值名为 exe 的完整绝对路径，值数据为以 ~ 开头的空格分隔标记串。仅写 HKCU，无需管理员权限，也不修改 exe。</summary>
public sealed class RegistryCompatibilityFlagStore : ICompatibilityFlagStore
{
    public const string LayersKeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    public const string DisplayPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";

    public string? GetValue(string executablePath)
    {
        using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
        using var key = hkcu.OpenSubKey(LayersKeyPath, writable: false);
        if (key == null) return null;
        return key.GetValue(executablePath, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void SetValue(string executablePath, string value)
    {
        using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
        using var key = hkcu.CreateSubKey(LayersKeyPath, writable: true)
            ?? throw new IOException("无法打开或创建当前用户的 AppCompatFlags\\Layers 注册表项。");
        key.SetValue(executablePath, value, RegistryValueKind.String);
    }

    public void DeleteValue(string executablePath)
    {
        using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
        using var key = hkcu.OpenSubKey(LayersKeyPath, writable: true);
        if (key == null) return; // 整个 Layers 项不存在时无值可删，等价于已清除。
        key.DeleteValue(executablePath, throwOnMissingValue: false);
    }
}

/// <summary>解析并合并兼容性层标记串，保留用户已有的其他兼容性设置（如 RUNASADMIN、HIGHDPIAWARE）。</summary>
public static class CompatibilityFlagCodec
{
    public static bool ContainsFlag(string? value, string flag)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(flag)) return false;
        return value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(token => string.Equals(token, flag, StringComparison.OrdinalIgnoreCase));
    }

    public static string EnsureFlag(string? existing, string flag)
    {
        string trimmed = (existing ?? string.Empty).Trim();
        if (ContainsFlag(trimmed, flag)) return trimmed;
        if (trimmed.Length == 0) return "~ " + flag;
        // 常规格式为「~ RUNASADMIN ...」；保留原有前缀与所有标记，仅追加新标记。
        if (trimmed.StartsWith("~", StringComparison.Ordinal)) return trimmed + " " + flag;
        return "~ " + flag + " " + trimmed;
    }

    /// <summary>仅移除指定标记（忽略大小写并去重），保留 ~ 前缀及标记原有顺序；无剩余标记时返回空串，调用方应删除整条 Layers 值，避免留下无意义的 "~"。原值不含该标记时返回规范化后的原标记串，不改变用户其他设置。</summary>
    public static string RemoveFlag(string? existing, string flag)
    {
        string trimmed = (existing ?? string.Empty).Trim();
        if (trimmed.Length == 0) return string.Empty;
        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var remaining = tokens.Where(token => !string.Equals(token, flag, StringComparison.OrdinalIgnoreCase)).ToList();
        // 兼容异常或历史格式：无论原串是否带 ~，有其余标记时都规范为 "~ 标记..."；仅 ~ 或为空则无剩余标记。
        var flags = remaining.Where(token => token != "~").ToList();
        return flags.Count == 0 ? string.Empty : "~ " + string.Join(" ", flags);
    }
}

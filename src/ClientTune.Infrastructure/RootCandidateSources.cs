using System.Diagnostics;
using System.Security;
using System.Text.RegularExpressions;
using ClientTune.Core;
using Microsoft.Win32;

namespace ClientTune.Infrastructure;

/// <summary>来源 1：从正在运行的相关进程所在目录反推。</summary>
public sealed class ProcessRootSource : IRootCandidateSource
{
    public string Name => "运行中的进程";

    public IEnumerable<RootCandidate> GetCandidates()
    {
        var results = new List<RootCandidate>();
        foreach (var name in WindowsProcessGuard.RelatedNames)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); } catch (Exception) { continue; }
            foreach (var p in procs)
            {
                using (p)
                {
                    string? exe = null;
                    try { exe = p.MainModule?.FileName; } catch (Exception) { exe = null; }
                    if (string.IsNullOrEmpty(exe)) continue;
                    string? dir = Path.GetDirectoryName(exe);
                    if (!string.IsNullOrEmpty(dir)) results.Add(new RootCandidate(dir, $"运行中的进程 {name}.exe"));
                }
            }
        }
        return results;
    }
}

public static class PathExtractor
{
    private static readonly Regex DrivePath = new("[A-Za-z]:\\\\[^\"\\r\\n<>|*?]+", RegexOptions.Compiled);
    private static readonly Regex DrivePrefix = new(@"^[A-Za-z]:\\", RegexOptions.Compiled);
    private static readonly Regex UnquotedExe = new("^([A-Za-z]:\\\\.+?\\\\.(?:exe|lnk|com))(?=\\s|\"|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ExeFollowedByArgs = new("^([A-Za-z]:\\\\.+?\\\\.(?:exe|lnk|com))\\s", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>从注册表值（命令行、带引号路径或目录）提取候选路径；仅做字符串解析，不执行任何内容。</summary>
    public static IEnumerable<string> FromLooseValue(string? raw)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        string s = raw.Trim();
        if (s.StartsWith("\"", StringComparison.Ordinal))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) list.Add(s[1..end]);
        }
        else if (DrivePrefix.IsMatch(s))
        {
            // 未加引号的路径：若后面跟有参数，只取到 .exe/.lnk/.com 为止；否则取整个值。
            var m = UnquotedExe.Match(s);
            list.Add(m.Success ? m.Groups[1].Value : s);
        }
        foreach (Match m in DrivePath.Matches(s))
        {
            string v = m.Value.Trim().Trim('"');
            // 去掉 schtasks 等场景中结尾的反斜杠与参数残留
            if (v.Length > 3 && !list.Contains(v, StringComparer.OrdinalIgnoreCase)) list.Add(v);
        }
        // 优先尝试 .exe/.lnk 截断形式（如 C:\...\launcher.exe --x）。
        var trimmed = new List<string>();
        foreach (var v in list)
        {
            var m = ExeFollowedByArgs.Match(v);
            trimmed.Add(m.Success ? m.Groups[1].Value : v);
        }
        return trimmed.Distinct(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>来源 2/3：腾讯 LOL 注册表键（HKCU、HKLM WOW6432Node、HKLM 64 位视图）。</summary>
public sealed class RegistryRootSource : IRootCandidateSource
{
    public string Name => "注册表";

    public IEnumerable<RootCandidate> GetCandidates()
    {
        var targets = new (RegistryHive Hive, RegistryView View, string SubKey, string Label)[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Tencent\LOL", "HKCU\\Software\\Tencent\\LOL"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Tencent\LOL", "HKLM\\SOFTWARE\\WOW6432Node\\Tencent\\LOL"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Tencent\LOL", "HKLM\\SOFTWARE\\Tencent\\LOL"),
        };
        var results = new List<RootCandidate>();
        foreach (var t in targets)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(t.Hive, t.View);
                using var key = baseKey.OpenSubKey(t.SubKey);
                if (key == null) continue;
                foreach (var valueName in new[] { "InstallPath", "setup" })
                {
                    string? raw = key.GetValue(valueName) as string;
                    foreach (var p in PathExtractor.FromLooseValue(raw))
                        results.Add(new RootCandidate(p, $"注册表 {t.Label}\\{valueName}"));
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return results;
    }
}

/// <summary>来源 4：卸载项（HKLM/HKCU 及 WOW6432Node 的 Uninstall）。</summary>
public sealed class UninstallRootSource : IRootCandidateSource
{
    public string Name => "卸载项";

    public IEnumerable<RootCandidate> GetCandidates()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var views = new (RegistryHive Hive, RegistryView View, string Label)[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM(WOW6432Node)"),
            (RegistryHive.CurrentUser, RegistryView.Default, "HKCU"),
        };
        var results = new List<RootCandidate>();
        foreach (var v in views)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(v.Hive, v.View);
                using var key = baseKey.OpenSubKey(uninstall);
                if (key == null) continue;
                foreach (var subName in key.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = key.OpenSubKey(subName);
                        if (sub == null) continue;
                        string? displayName = sub.GetValue("DisplayName") as string;
                        if (string.IsNullOrEmpty(displayName)) continue;
                        if (displayName.IndexOf("英雄联盟", StringComparison.OrdinalIgnoreCase) < 0 && displayName.IndexOf("League of Legends", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        foreach (var valueName in new[] { "InstallLocation", "DisplayIcon", "UninstallString" })
                        {
                            string? raw = sub.GetValue(valueName) as string;
                            foreach (var p in PathExtractor.FromLooseValue(raw))
                                results.Add(new RootCandidate(p, $"卸载项 {v.Label}\\{subName}\\{valueName}"));
                        }
                    }
                    catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return results;
    }
}

/// <summary>来源 5：各固定磁盘的常见安装路径（仅返回实际存在的目录）。</summary>
public sealed class CommonPathRootSource : IRootCandidateSource
{
    public string Name => "常见路径";

    public static readonly string[] RelativeCandidates =
    {
        @"Program Files (x86)\Tencent\英雄联盟",
        @"Program Files (x86)\Tencent\League of Legends",
        @"Program Files\Tencent\英雄联盟",
        @"Program Files\Tencent\League of Legends",
        @"WeGameApps\英雄联盟",
        @"WeGameApps\League of Legends",
        @"Program Files (x86)\Tencent\WeGame\rail_apps\英雄联盟(26)",
        @"Program Files (x86)\Tencent\WeGame\rail_apps\英雄联盟",
        @"Program Files (x86)\Tencent\WeGame\rail_apps\League of Legends",
        @"Tencent\英雄联盟",
        @"Games\League of Legends",
        @"腾讯游戏\英雄联盟",
    };

    public IEnumerable<RootCandidate> GetCandidates()
    {
        var results = new List<RootCandidate>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch (Exception) { return results; }
        foreach (var d in drives)
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                foreach (var rel in RelativeCandidates)
                {
                    string full = Path.Combine(d.RootDirectory.FullName, rel);
                    if (Directory.Exists(full)) results.Add(new RootCandidate(full, $"常见路径 {d.Name}"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return results;
    }
}


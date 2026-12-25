using System.Diagnostics;
using System.Security;
using ClientTune.Core;
using Microsoft.Win32;

namespace ClientTune.Infrastructure;

/// <summary>WeGame 来源 1：运行中的 wegame.exe 所在目录。</summary>
public sealed class WeGameProcessRootSource : IRootCandidateSource
{
    public string Name => "运行中的 WeGame 进程";
    public IEnumerable<RootCandidate> GetCandidates()
    {
        var results = new List<RootCandidate>();
        foreach (var name in new[] { "wegame", "WeGame" })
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
                    if (!string.IsNullOrEmpty(dir)) results.Add(new RootCandidate(dir, "运行中的 WeGame 进程"));
                }
            }
        }
        return results;
    }
}

/// <summary>WeGame 来源 2：卸载项 DisplayName 含 WeGame 或腾讯游戏平台，解析 InstallLocation、DisplayIcon、UninstallString。</summary>
public sealed class WeGameUninstallRootSource : IRootCandidateSource
{
    public string Name => "WeGame 卸载项";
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
                        bool match = displayName.IndexOf("WeGame", StringComparison.OrdinalIgnoreCase) >= 0 || displayName.IndexOf("腾讯游戏平台", StringComparison.OrdinalIgnoreCase) >= 0;
                        // 排除 WeGame 内的单个游戏（如“英雄联盟(26)”）被当作平台根。
                        if (!match) continue;
                        foreach (var valueName in new[] { "InstallLocation", "DisplayIcon", "UninstallString" })
                        {
                            string? raw = sub.GetValue(valueName) as string;
                            foreach (var p in PathExtractor.FromLooseValue(raw))
                                results.Add(new RootCandidate(p, "WeGame 卸载项 " + v.Label + "\\" + subName + "\\" + valueName));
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

/// <summary>WeGame 来源 3：各固定磁盘的常见安装路径（参考项目 A 的 13 个已知位置，仅返回实际存在的目录）。</summary>
public sealed class WeGameCommonPathRootSource : IRootCandidateSource
{
    public string Name => "WeGame 常见路径";
    public static readonly string[] RelativeCandidates =
    {
        "WeGame",
        "腾讯游戏平台",
        @"Games\WeGame",
        @"Program Files\WeGame",
        @"Program Files (x86)\WeGame",
        @"Program Files\腾讯游戏平台",
        @"Program Files (x86)\腾讯游戏平台",
        @"Tencent\WeGame",
        @"腾讯游戏\WeGame",
        @"Program Files\Tencent\WeGame",
        @"Program Files (x86)\Tencent\WeGame",
        @"WeGameApps\WeGame",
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
                    string full;
                    try { full = Path.Combine(d.RootDirectory.FullName, rel); } catch (ArgumentException) { continue; }
                    if (Directory.Exists(full)) results.Add(new RootCandidate(full, "WeGame 常见路径 " + d.Name));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return results;
    }
}

using System.Diagnostics;
using ClientTune.Core;

namespace ClientTune.Infrastructure;

/// <summary>WeGame 进程守卫：只读枚举 wegame.exe，不结束进程。Tier 0/1 日志/缓存运行中允许清理，被占用文件会跳过；Tier 2 下载器条目运行中由执行器整条跳过；活动 pallas 日志由策略保留。</summary>
public sealed class WeGameProcessGuard : IProcessGuard
{
    public static readonly string[] RelatedNames = { "wegame", "WeGameLauncher" };

    public IReadOnlyList<RunningProcessInfo> ListRelatedProcesses()
    {
        var list = new List<RunningProcessInfo>();
        foreach (var name in RelatedNames)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch (Exception) { continue; }
            foreach (var p in procs)
            {
                using (p)
                {
                    string? path = null;
                    try { path = p.MainModule?.FileName; } catch (Exception) { path = null; }
                    list.Add(new RunningProcessInfo(name, p.Id, path));
                }
            }
        }
        return list;
    }
}

using System.Diagnostics;
using ClientTune.Core;

namespace ClientTune.Infrastructure;

/// <summary>只检测并列出相关进程；不提供任何 Kill/Terminate 能力（INV-07）。</summary>
public sealed class WindowsProcessGuard : IProcessGuard
{
    /// <summary>相关进程名（不带 .exe）。</summary>
    public static readonly string[] RelatedNames = { "LeagueClient", "LeagueClientUx", "LeagueClientUxRender", "RiotClientServices", "League of Legends" };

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


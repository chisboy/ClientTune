using System.Diagnostics;

namespace ClientTune.Infrastructure;

/// <summary>旧版本曾提供可选的「自动整理」计划任务；新版已移除该功能。启动时若发现遗留任务，只删除这一条固定名称的任务，不查询、创建或修改其他任务，也不影响 --silent 的显式命令行用法。</summary>
public static class LegacyScheduledTaskCleanup
{
    public const string LegacyTaskName = "LoLComponentTrimmer_AutoClean_Tier01";

    public static bool TryRemoveLegacyTask()
    {
        try
        {
            string? root = Environment.GetEnvironmentVariable("SystemRoot");
            if (string.IsNullOrWhiteSpace(root)) return false;
            string exe = Path.Combine(root, "System32", "schtasks.exe");
            if (!File.Exists(exe)) return false;
            // 快速路径：根文件夹下的计划任务对应 Tasks 目录中的同名文件；文件不存在时 /Query 也会失败，省去每次启动拉起 schtasks.exe。
            if (!File.Exists(Path.Combine(root, "System32", "Tasks", LegacyTaskName))) return false;
            if (Run(exe, "/Query", "/TN", LegacyTaskName) != 0) return false;
            return Run(exe, "/Delete", "/TN", LegacyTaskName, "/F") == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return false; }
    }

    private static int Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return -1;
        // 先异步排空两个管道，再带超时等待：即使 schtasks 挂起，也不会因管道写满而死锁或遗留子进程。
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(5000))
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
            return -1;
        }
        try { Task.WaitAll(new Task[] { stdout, stderr }, 1000); } catch (AggregateException) { }
        return p.ExitCode;
    }
}

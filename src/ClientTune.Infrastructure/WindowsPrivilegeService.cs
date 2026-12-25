using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using ClientTune.Core;

namespace ClientTune.Infrastructure;

/// <summary>权限最小化：主体 asInvoker；仅在需要时用 runas 重启自身，参数通过 ArgumentList 完整透传（INV-13/16）。</summary>
public sealed class WindowsPrivilegeService : IPrivilegeService
{
    private readonly Lazy<bool> _elevated = new(ComputeElevated, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>进程令牌在生命周期内不变，只查询一次，避免界面多处绑定重复创建 WindowsIdentity / WindowsPrincipal。</summary>
    public bool IsElevated => _elevated.Value;

    private static bool ComputeElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }

    public bool TryRelaunchElevated(IReadOnlyList<string> arguments, out string? error)
    {
        error = null;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) { error = "无法确定当前可执行文件路径"; return false; }
        try
        {
            var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = true, Verb = "runas" };
            foreach (var a in arguments) psi.ArgumentList.Add(a);
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex)
        {
            // 1223 = ERROR_CANCELLED（用户在 UAC 提示中选择拒绝）
            error = ex.NativeErrorCode == 1223 ? "用户取消了管理员授权（UAC）" : "提权失败：" + ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            error = "提权失败：" + ex.Message;
            return false;
        }
    }
}


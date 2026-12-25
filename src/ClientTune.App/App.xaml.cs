using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using ClientTune.App.Services;
using ClientTune.App.ViewModels;
using ClientTune.App.Views;
using ClientTune.Core;
using ClientTune.Infrastructure;

namespace ClientTune.App;

public partial class App : Application
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private AppServices? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var services = AppServices.CreateDefault();
        _services = services;

        // 双入口：带参数走命令行（不显示窗口），无参数启动 WPF 界面。
        if (e.Args.Length > 0)
        {
            AttachConsole(-1);
            int code = 1;
            try
            {
                code = AppServices.RunCli(e.Args, services);
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine("fatal: " + ex.Message); } catch (IOException) { }
                services.Log.Error("cli", "未处理异常：" + ex);
                code = 1;
            }
            Environment.ExitCode = code;
            Shutdown(code);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try { services.Log.Error("app", "未处理异常：" + args.ExceptionObject); } catch (Exception) { }
        };

        var dialogs = new WpfDialogService();
        var vm = new MainViewModel(services, dialogs);
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;
        window.Loaded += async (_, _) => await vm.Clean.InitializeAsync();
        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        string logPath = AppPaths.LogFile;
        try
        {
            // 复用当前会话的日志实例：遵循已保存的日志开关，并与后台写入共用同一把锁。
            IOperationLog log = (IOperationLog?)_services?.Log ?? new FileOperationLog(logPath, true);
            log.Error("app", "界面未处理异常：" + e.Exception);
        }
        catch (Exception) { }
        MessageBox.Show(MainWindow, "发生未预期的错误，当前操作可能未完成。\n请查看操作结果和恢复中心状态。诊断日志：\n" + logPath + "\n\n错误：" + e.Exception.Message, "ClientTune", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}


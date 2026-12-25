using System.IO;
using System.Text;
using ClientTune.Core;
using ClientTune.Infrastructure;
using ClientTune.Infrastructure.Cli;

namespace ClientTune.App.Services;

/// <summary>组合根：按 Core ← Infrastructure ← App 方向手工装配，不引入 DI 框架。</summary>
public sealed class AppServices
{
    public required IItemCatalog Catalog { get; init; }
    public required IPathPolicy Policy { get; init; }
    public required IRootDetector RootDetector { get; init; }
    public required IScanner Scanner { get; init; }
    public required IProcessGuard ProcessGuard { get; init; }
    public required ISettingsStore SettingsStore { get; init; }
    public required FileOperationLog Log { get; init; }
    public required QuarantineLocator Locator { get; init; }
    public required IPrivilegeService Privilege { get; init; }
    public required IItemCatalog WeGameCatalog { get; init; }
    public required IPathPolicy WeGamePolicy { get; init; }
    public required IRootDetector WeGameRootDetector { get; init; }
    public required IScanner WeGameScanner { get; init; }
    public required IProcessGuard WeGameProcessGuard { get; init; }
    // 默认使用 ClientTune 正式存储位置；仅隔离验收注入临时路径，不改变生产默认值。
    public string DataDirectory { get; init; } = AppPaths.LocalRoot;
    public string LogFilePath { get; init; } = AppPaths.LogFile;
    public string DiagnosticsDirectory { get; init; } = AppPaths.DiagnosticsDirectory;

    public static AppServices CreateDefault()
    {
        AppPaths.MigrateLegacyUserData();
        LegacyScheduledTaskCleanup.TryRemoveLegacyTask();
        var settings = new JsonSettingsStore();
        var loaded = settings.Load();
        var env = new WindowsEnvironment();
        var policy = new PathPolicy(env);
        var sources = new IRootCandidateSource[] { new ProcessRootSource(), new RegistryRootSource(), new UninstallRootSource(), new CommonPathRootSource() };
        var wegamePolicy = new WeGamePathPolicy(env);
        var wegameSources = new IRootCandidateSource[] { new WeGameProcessRootSource(), new WeGameUninstallRootSource(), new WeGameCommonPathRootSource() };
        return new AppServices
        {
            Catalog = new ItemCatalog(),
            Policy = policy,
            RootDetector = new RootDetector(policy, sources),
            Scanner = new Scanner(policy),
            ProcessGuard = new WindowsProcessGuard(),
            WeGameCatalog = new WeGameCatalog(),
            WeGamePolicy = wegamePolicy,
            WeGameRootDetector = new WeGameRootDetector(wegamePolicy, wegameSources),
            WeGameScanner = new Scanner(wegamePolicy),
            WeGameProcessGuard = new WeGameProcessGuard(),
            SettingsStore = settings,
            Log = new FileOperationLog(AppPaths.LogFile, loaded.LoggingEnabled),
            Locator = new QuarantineLocator(),
            Privilege = new WindowsPrivilegeService(),
        };
    }

    public QuarantineStore CreateStore(string quarantineRoot)
        => new(quarantineRoot, Policy, null, null, r => RootDetector.ValidateRoot(r).Passed || WeGameRootDetector.ValidateRoot(r).Passed);

    /// <summary>命令行入口：与 GUI 共用可执行文件及 Core/Infrastructure 服务。</summary>
    public static int RunCli(string[] args, AppServices services)
    {
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
        var processor = new CliProcessor(new CliServices
        {
            Catalog = services.Catalog,
            RootDetector = services.RootDetector,
            Policy = services.Policy,
            Scanner = services.Scanner,
            ProcessGuard = services.ProcessGuard,
            SettingsStore = services.SettingsStore,
            Log = services.Log,
            Locator = services.Locator,
            WeGameCatalog = services.WeGameCatalog,
            WeGamePolicy = services.WeGamePolicy,
            WeGameRootDetector = services.WeGameRootDetector,
            WeGameScanner = services.WeGameScanner,
            WeGameProcessGuard = services.WeGameProcessGuard,
            Out = stdout,
            Error = stderr,
            LastReportPath = AppPaths.LastReportFile,
        });
        int code = processor.Run(args);
        stdout.Flush();
        stderr.Flush();
        return code;
    }
}

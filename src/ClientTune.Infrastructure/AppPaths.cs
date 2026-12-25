using ClientTune.Core;

namespace ClientTune.Infrastructure;

public sealed class WindowsEnvironment : ISystemEnvironment
{
    public string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public string SystemDrive => Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
    public string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}

/// <summary>ClientTune 本地数据目录：%LOCALAPPDATA%\ClientTune\（设置、日志、诊断报告、默认隔离区）。</summary>
public static class AppPaths
{
    public const string ProgramName = "ClientTune";
    public const string LocalRootName = "ClientTune";
    public const string QuarantineFolderName = "ClientTune-Quarantine";
    public static string LocalRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LocalRootName);
    public static string SettingsFile => Path.Combine(LocalRoot, "settings.json");
    public static string LogFile => Path.Combine(LocalRoot, "logs", "app.log");
    public static string DiagnosticsDirectory => Path.Combine(LocalRoot, "diagnostics");
    public static string LastReportFile => Path.Combine(LocalRoot, "last-report.json");
    public static string LocalQuarantineDefault => Path.Combine(LocalRoot, "Quarantine");

    // 仅用于发现旧版数据并迁移；新版不再向这些旧名称位置写入。
    internal const string LegacyLocalRootName = "LoL-Component-Trimmer";
    internal const string LegacyQuarantineFolderName = "LoL-Component-Trimmer-Quarantine";
    internal static string LegacyLocalRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyLocalRootName);
    internal static string LegacyLocalQuarantineDefault => Path.Combine(LegacyLocalRoot, "Quarantine");

    /// <summary>程序所在目录：发布版为 exe 所在文件夹；通过 dotnet 或测试宿主运行时回退到应用基目录。</summary>
    public static string ProgramDirectory
    {
        get
        {
            string? process = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(process))
            {
                string name = Path.GetFileNameWithoutExtension(process);
                if (!string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    string? dir = Path.GetDirectoryName(process);
                    if (!string.IsNullOrWhiteSpace(dir)) return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
            }
            return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    /// <summary>默认清理文件保存位置：程序所在目录下的 ClientTune-Quarantine。</summary>
    public static string ProgramQuarantineDefault => Path.Combine(ProgramDirectory, QuarantineFolderName);
    internal static string LegacyProgramQuarantineDefault => Path.Combine(ProgramDirectory, LegacyQuarantineFolderName);

    /// <summary>首次以 ClientTune 启动时，将旧品牌数据目录中的设置、历史、最近报告和日志复制到新目录；仅复制缺失项，不改动旧目录。</summary>
    public static void MigrateLegacyUserData()
    {
        try
        {
            if (Directory.Exists(LocalRoot) || !Directory.Exists(LegacyLocalRoot)) return;
            foreach (string relative in new[] { "settings.json", "last-report.json", Path.Combine("logs", "app.log"), Path.Combine("logs", "app.log.1") })
            {
                string from = Path.Combine(LegacyLocalRoot, relative);
                if (!File.Exists(from)) continue;
                string to = Path.Combine(LocalRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from, to, overwrite: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 迁移失败不阻止启动，旧目录保持原样。 */ }
    }
}

using System.Security;

namespace ClientTune.Infrastructure.Tuning;

/// <summary>模块二：仅将英雄联盟\Game\Config 下三个设置文件设为只读以冻结本地偏好，不打开或改写文件内容。input.ini 存热键与快捷施法等偏好，game.cfg 存视频、音频等非快捷键设置，设为只读可防游戏改写；PersistedSettings.json 会在退出或登录时被游戏重写，设为只读可阻止自动修改，从而冻结本地设置。</summary>
public sealed class GameSettingsLockService
{
    public const string ModuleName = "lock-game-settings";
    public const string OperationLock = "lock";
    public const string OperationUnlock = "unlock";

    public static IReadOnlyList<string> DefaultTargetFileNames { get; } = Array.AsReadOnly(new[]
    {
        "game.cfg",
        "input.ini",
        "PersistedSettings.json",
    });

    private readonly IFileAttributeStore _files;

    public GameSettingsLockService(IFileAttributeStore? files = null) => _files = files ?? new WindowsFileAttributeStore();

    /// <summary>按文件名（不区分大小写）去重，确保同一文件只处理一次。</summary>
    public static IReadOnlyList<string> DeduplicateTargets(IEnumerable<string>? targetFileNames)
        => (targetFileNames ?? DefaultTargetFileNames)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>返回约定的设置冻结语义说明，随 JSON/文本结果一并输出。</summary>
    public static string PurposeFor(string fileName)
    {
        if (string.Equals(fileName, "input.ini", StringComparison.OrdinalIgnoreCase))
            return "input.ini 存储热键和快捷施法；设为只读可防止键位设置被游戏改写。";
        if (string.Equals(fileName, "game.cfg", StringComparison.OrdinalIgnoreCase))
            return "game.cfg 存储视频和音频等非快捷键设置；设为只读可防止游戏重置。";
        if (string.Equals(fileName, "PersistedSettings.json", StringComparison.OrdinalIgnoreCase))
            return "PersistedSettings.json 游戏在每次退出或登录时会自动重写此文件；设为只读可阻止修改，冻结本地设置。";
        return "自定义设置文件：只设置只读，不改内容。";
    }

    /// <summary>只读检查三个目标的实际属性：存在的文件计数，其中含 ReadOnly 的为 Locked。不写入属性；单项读取失败计为 Unreadable 并继续。</summary>
    public GameSettingsLockStatus InspectStatus(string? gameConfigDirectory = null)
    {
        string directory = Path.GetFullPath(string.IsNullOrWhiteSpace(gameConfigDirectory) ? TuningDefaults.GameConfigDirectory : gameConfigDirectory.Trim());
        int installed = 0, locked = 0, writable = 0, missing = 0, unreadable = 0;
        foreach (string name in DefaultTargetFileNames)
        {
            string path = Path.GetFullPath(Path.Combine(directory, name));
            try
            {
                if (!_files.Exists(path)) { missing++; continue; }
                installed++;
                if ((_files.GetAttributes(path) & FileAttributes.ReadOnly) != 0) locked++; else writable++;
            }
            catch (Exception) { installed++; unreadable++; }
        }
        return new GameSettingsLockStatus(installed, locked, writable, missing, unreadable, DateTimeOffset.Now);
    }

    /// <summary>逐项检查存在性与现有只读位 → 仅叠加 ReadOnly → 回读验证；任何单项失败都不影响其余文件。</summary>
    public GameSettingsLockReport Execute(string? gameConfigDirectory = null, IEnumerable<string>? targetFileNames = null)
    {
        string directory = Path.GetFullPath(string.IsNullOrWhiteSpace(gameConfigDirectory) ? TuningDefaults.GameConfigDirectory : gameConfigDirectory.Trim());
        var names = DeduplicateTargets(targetFileNames);
        var report = new GameSettingsLockReport { TargetDirectory = directory, ContentModified = false, Operation = OperationLock };
        bool directoryExists = Directory.Exists(directory);
        foreach (string name in names)
        {
            string path = Path.GetFullPath(Path.Combine(directory, name));
            string purpose = PurposeFor(name);
            bool exists;
            try { exists = _files.Exists(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "检查文件失败：" + Describe(ex)));
                continue;
            }
            if (!exists)
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Skipped,
                    Reason = directoryExists ? "文件不存在，已跳过" : "目标目录不存在，文件不存在，已跳过",
                });
                continue;
            }

            FileAttributes before;
            try { before = _files.GetAttributes(path); }
            catch (FileNotFoundException) { report.Results.Add(SkippedVanished(name, path, purpose)); continue; }
            catch (DirectoryNotFoundException) { report.Results.Add(SkippedVanished(name, path, purpose)); continue; }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "读取文件属性失败：" + Describe(ex)));
                continue;
            }

            if ((before & FileAttributes.ReadOnly) != 0)
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Skipped, Verified = true,
                    Reason = "文件已是只读，无需设置",
                });
                continue;
            }

            try { _files.SetAttributes(path, before | FileAttributes.ReadOnly); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "设置只读失败：" + Describe(ex)));
                continue;
            }

            FileAttributes after;
            try { after = _files.GetAttributes(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "回读文件属性失败：" + Describe(ex)));
                continue;
            }
            if ((after & FileAttributes.ReadOnly) == 0)
            {
                report.Results.Add(Failed(name, path, purpose, "回读验证失败：ReadOnly 属性未生效"));
                continue;
            }

            report.Results.Add(new TweakFileResult
            {
                Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Success, Verified = true,
                Reason = "已添加只读属性，回读通过；未修改文件内容",
            });
        }
        return report;
    }

    /// <summary>解锁（恢复可写）：使用相同三个目标与去重规则，仅去除 ReadOnly 并回读验证。不恢复备份、不重写文件、不改动其他属性位；本来未只读或缺失的文件跳过，单项失败继续其余文件。</summary>
    public GameSettingsLockReport Unlock(string? gameConfigDirectory = null, IEnumerable<string>? targetFileNames = null)
    {
        string directory = Path.GetFullPath(string.IsNullOrWhiteSpace(gameConfigDirectory) ? TuningDefaults.GameConfigDirectory : gameConfigDirectory.Trim());
        var names = DeduplicateTargets(targetFileNames);
        var report = new GameSettingsLockReport { TargetDirectory = directory, ContentModified = false, Operation = OperationUnlock };
        bool directoryExists = Directory.Exists(directory);
        foreach (string name in names)
        {
            string path = Path.GetFullPath(Path.Combine(directory, name));
            string purpose = PurposeFor(name);
            bool exists;
            try { exists = _files.Exists(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "检查文件失败：" + Describe(ex)));
                continue;
            }
            if (!exists)
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Skipped,
                    Reason = directoryExists ? "文件不存在，已跳过" : "目标目录不存在，文件不存在，已跳过",
                });
                continue;
            }

            FileAttributes before;
            try { before = _files.GetAttributes(path); }
            catch (FileNotFoundException) { report.Results.Add(SkippedVanished(name, path, purpose)); continue; }
            catch (DirectoryNotFoundException) { report.Results.Add(SkippedVanished(name, path, purpose)); continue; }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "读取文件属性失败：" + Describe(ex)));
                continue;
            }

            if ((before & FileAttributes.ReadOnly) == 0)
            {
                report.Results.Add(new TweakFileResult
                {
                    Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Skipped, Verified = true,
                    Reason = "文件不是只读，无需解锁",
                });
                continue;
            }

            FileAttributes desired = before & ~FileAttributes.ReadOnly;
            try { _files.SetAttributes(path, desired); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "解除只读属性失败：" + Describe(ex)));
                continue;
            }

            FileAttributes after;
            try { after = _files.GetAttributes(path); }
            catch (Exception ex)
            {
                report.Results.Add(Failed(name, path, purpose, "解锁后回读属性失败：" + Describe(ex)));
                continue;
            }
            if ((after & FileAttributes.ReadOnly) != 0)
            {
                report.Results.Add(Failed(name, path, purpose, "回读验证失败：ReadOnly 属性仍然存在"));
                continue;
            }
            FileAttributes actualOther = after & ~FileAttributes.ReadOnly;
            // 仅设置过 ReadOnly 的文件清除该位后，文件系统常把空属性规范化为 Normal（0x80）；两者等价，不算其他属性变化。
            bool otherPreserved = actualOther == desired || (desired == 0 && actualOther == FileAttributes.Normal);
            if (!otherPreserved)
            {
                report.Results.Add(Failed(name, path, purpose, $"回读验证失败：其他文件属性发生变化（预期保留：{desired}；实际：{after}）"));
                continue;
            }

            report.Results.Add(new TweakFileResult
            {
                Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Success, Verified = true,
                Reason = "已移除只读属性，回读通过，恢复可写；未修改文件内容及其他属性",
            });
        }
        return report;
    }

    private static TweakFileResult SkippedVanished(string name, string path, string purpose) => new()
    {
        Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Skipped,
        Reason = "检查期间文件已不存在，已跳过",
    };

    private static TweakFileResult Failed(string name, string path, string purpose, string reason) => new()
    {
        Name = name, Path = path, Purpose = purpose, Status = TweakStatuses.Failed, Reason = reason, Verified = false,
    };

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException or SecurityException => $"权限不足，无法修改文件属性（可能需要管理员权限或文件被其他程序占用）：{ex.GetType().Name}：{ex.Message.TrimEnd('.', '。')}",
        IOException => "文件被占用或磁盘读写错误：" + ex.Message,
        _ => ex.Message,
    };
}

using System.Text.Json.Serialization;
using ClientTune.Infrastructure.Cli;

namespace ClientTune.Infrastructure.Tuning;

/// <summary>调优模块的统一状态字符串：JSON 使用小写稳定值，控制台显示中文。</summary>
public static class TweakStatuses
{
    public const string Success = "success";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

/// <summary>单个目标文件的处理结果，成功/跳过/失败均带可读原因；Verified 表示已回读核验目标状态。</summary>
public sealed class TweakFileResult
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Status { get; set; } = TweakStatuses.Failed;
    public string Reason { get; set; } = string.Empty;
    public bool? Verified { get; set; }
    /// <summary>全屏模块的分类标签：「局外客户端」或「局内客户端」；锁定模块不设置，JSON 中省略。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Category { get; set; }
    public string? Purpose { get; set; }
}

/// <summary>只读概览：全屏模块六个目标的实际状态，不写入任何内容。Installed = Enabled + NotEnabled + Unreadable。</summary>
public sealed record FullscreenOptimizationStatus(int Installed, int Enabled, int NotEnabled, int Missing, int Unreadable, DateTimeOffset CheckedAt);

/// <summary>只读概览：设置锁定三个目标的实际只读状态，不写入任何内容。Installed = Locked + Writable + Unreadable。</summary>
public sealed record GameSettingsLockStatus(int Installed, int Locked, int Writable, int Missing, int Unreadable, DateTimeOffset CheckedAt);

/// <summary>模块一报告：对局外与局内客户端程序写入当前用户的「禁用全屏优化」兼容性标记。</summary>
public sealed class FullscreenOptimizationReport
{
    public string Tool { get; set; } = ToolInfo.Name;
    public string Version { get; set; } = ToolInfo.Version;
    public string Module { get; set; } = FullscreenOptimizationService.ModuleName;
    /// <summary>操作方向：disable = 写入禁用全屏优化标记；restore = 移除该标记，恢复 Windows 默认全屏优化。</summary>
    public string Operation { get; set; } = FullscreenOptimizationService.OperationDisable;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.Now;
    /// <summary>局外客户端 exe 所在目录（原策略目录，保留兼容）。</summary>
    public string TargetDirectory { get; set; } = string.Empty;
    /// <summary>局内客户端 exe 所在目录（新增策略目录）。</summary>
    public string GameDirectory { get; set; } = TuningDefaults.GameDirectory;
    public string RegistryPath { get; set; } = RegistryCompatibilityFlagStore.DisplayPath;
    public string CompatibilityFlag { get; set; } = FullscreenOptimizationService.DisabledFlag;
    public string Effect { get; set; } = FullscreenOptimizationService.EffectDescription;
    public List<TweakFileResult> Results { get; set; } = new();
    public int Total => Results.Count;
    public int Succeeded => Results.Count(r => r.Status == TweakStatuses.Success);
    public int Skipped => Results.Count(r => r.Status == TweakStatuses.Skipped);
    public int Failed => Results.Count(r => r.Status == TweakStatuses.Failed);
}

/// <summary>模块二报告：仅将游戏设置文件设为只读，不写入或改写文件内容。</summary>
public sealed class GameSettingsLockReport
{
    public string Tool { get; set; } = ToolInfo.Name;
    public string Version { get; set; } = ToolInfo.Version;
    public string Module { get; set; } = GameSettingsLockService.ModuleName;
    /// <summary>操作方向：lock = 添加只读；unlock = 解除只读以恢复可写。</summary>
    public string Operation { get; set; } = GameSettingsLockService.OperationLock;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.Now;
    public string TargetDirectory { get; set; } = string.Empty;
    public string Attribute { get; set; } = "ReadOnly";
    public bool ContentModified { get; set; }
    public List<TweakFileResult> Results { get; set; } = new();
    public int Total => Results.Count;
    public int Succeeded => Results.Count(r => r.Status == TweakStatuses.Success);
    public int Skipped => Results.Count(r => r.Status == TweakStatuses.Skipped);
    public int Failed => Results.Count(r => r.Status == TweakStatuses.Failed);
}

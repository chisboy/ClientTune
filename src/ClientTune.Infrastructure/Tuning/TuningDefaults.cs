namespace ClientTune.Infrastructure.Tuning;

/// <summary>两个独立调优模块的默认目标；CLI 允许显式传入目录，以支持自定义安装位置与隔离验收。</summary>
public static class TuningDefaults
{
    public const string WeGameAppsRoot = @"D:\Game\WeGameApps";
    public const string LeagueRoot = @"D:\Game\WeGameApps\英雄联盟";
    public const string LeagueClientDirectory = @"D:\Game\WeGameApps\英雄联盟\LeagueClient";
    /// <summary>局内客户端 exe 所在目录（英雄联盟\Game），与 LeagueClient 目录分开解析。</summary>
    public const string GameDirectory = @"D:\Game\WeGameApps\英雄联盟\Game";
    /// <summary>需求指定的相对路径「英雄联盟\Game\Config」，位于 WeGameAppsRoot 下。</summary>
    public const string GameConfigRelativePath = @"英雄联盟\Game\Config";
    public static string GameConfigDirectory => Path.GetFullPath(Path.Combine(WeGameAppsRoot, "英雄联盟", "Game", "Config"));
}

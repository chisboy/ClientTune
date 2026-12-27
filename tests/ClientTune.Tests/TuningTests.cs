using System.Text;
using System.Text.Json;
using ClientTune.Infrastructure.Cli;
using ClientTune.Infrastructure.Tuning;
using Xunit;

namespace ClientTune.Tests;

public sealed class TuningTests
{
    private sealed class FakeCompatibilityFlagStore : ICompatibilityFlagStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DenyWrite { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> CorruptWrite { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> KeepOriginalOnSet { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DenyDelete { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Writes { get; private set; }
        public int Deletes { get; private set; }
        public string? GetValue(string executablePath) => Values.TryGetValue(executablePath, out string? value) ? value : null;
        public void SetValue(string executablePath, string value)
        {
            Writes++;
            if (DenyWrite.Contains(executablePath)) throw new UnauthorizedAccessException("simulated HKCU write denied");
            if (KeepOriginalOnSet.Contains(executablePath) && Values.ContainsKey(executablePath)) return; // 模拟写入未生效，旧标记仍在。
            Values[executablePath] = CorruptWrite.Contains(executablePath) ? "~ RUNASADMIN" : value;
        }
        public void DeleteValue(string executablePath)
        {
            if (DenyDelete.Contains(executablePath)) throw new UnauthorizedAccessException("simulated HKCU delete denied");
            Deletes++;
            Values.Remove(executablePath);
        }
    }

    private sealed class FakeFileAttributeStore : IFileAttributeStore
    {
        public Dictionary<string, FileAttributes> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DenySet { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> IgnoreReadOnly { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> KeepReadOnlyOnSet { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Exists(string path) => Files.ContainsKey(path);
        public FileAttributes GetAttributes(string path) => Files[path];
        public void SetAttributes(string path, FileAttributes attributes)
        {
            if (DenySet.Contains(path)) throw new UnauthorizedAccessException("simulated attribute write denied");
            if (KeepReadOnlyOnSet.Contains(path)) attributes |= FileAttributes.ReadOnly;
            Files[path] = IgnoreReadOnly.Contains(path) ? attributes & ~FileAttributes.ReadOnly : attributes;
        }
    }

    private static string WriteFile(string dir, string name, string content)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        return path;
    }

    [Fact]
    public void FullscreenOptimization_DefaultPolicy_HasFourExternalAndTwoInGameTargets_InOrder()
    {
        Assert.Equal(6, FullscreenOptimizationService.DefaultTargets.Count);
        Assert.Equal(new[]
        {
            "LeagueClient.exe", "LeagueClientUx.exe", "LeagueClientUxRender.exe", "LeagueCrashHandler64.exe",
            "League of Legends.exe", "LeagueCrashHandler64.exe",
        }, FullscreenOptimizationService.DefaultTargets.Select(t => t.Name));
        Assert.Equal(new[]
        {
            "局外客户端", "局外客户端", "局外客户端", "局外客户端", "局内客户端", "局内客户端",
        }, FullscreenOptimizationService.DefaultTargets.Select(t => t.Category));
        string[] expectedPaths =
        {
            Path.Combine(@"D:\Game\WeGameApps", @"英雄联盟\LeagueClient\LeagueClient.exe"),
            Path.Combine(@"D:\Game\WeGameApps", @"英雄联盟\LeagueClient\LeagueClientUx.exe"),
            Path.Combine(@"D:\Game\WeGameApps", @"英雄联盟\LeagueClient\LeagueClientUxRender.exe"),
            Path.Combine(@"D:\Game\WeGameApps", @"英雄联盟\LeagueClient\LeagueCrashHandler64.exe"),
            Path.Combine(@"D:\Game\WeGameApps", @"英雄联盟\Game\League of Legends.exe"),
            Path.Combine(@"D:\Game\WeGameApps", @"英雄联盟\Game\LeagueCrashHandler64.exe"),
        };
        Assert.Equal(expectedPaths, FullscreenOptimizationService.DefaultTargets.Select(t => t.FullPath));
        Assert.Equal(@"D:\Game\WeGameApps\英雄联盟\Game\League of Legends.exe", TuningDefaults.GameDirectory + @"\League of Legends.exe");
        Assert.Equal(@"D:\Game\WeGameApps\英雄联盟\Game\LeagueCrashHandler64.exe", TuningDefaults.GameDirectory + @"\LeagueCrashHandler64.exe");
        // 两个目录各有一个同名 LeagueCrashHandler64.exe，是独立目标，不能合并或覆盖分类。
        Assert.Equal(2, FullscreenOptimizationService.DefaultTargets.Count(t => t.Name == "LeagueCrashHandler64.exe"));
        Assert.Single(FullscreenOptimizationService.DefaultTargets, t => t.Name == "LeagueCrashHandler64.exe" && t.Category == FullscreenOptimizationService.ExternalClientCategory);
        Assert.Single(FullscreenOptimizationService.DefaultTargets, t => t.Name == "LeagueCrashHandler64.exe" && t.Category == FullscreenOptimizationService.InGameClientCategory);
    }

    [Fact]
    public void FullscreenOptimization_SetsEachExistingExe_PreservesOtherFlags_SkipsAlreadyAndMissing()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "WeGame 应用 数据", "英雄联盟", "LeagueClient 客户端");
        string gameDir = Path.Combine(f.BaseDir, "WeGame 应用 数据", "英雄联盟", "Game");
        string p0 = WriteFile(dir, "LeagueClient.exe", "MZ-LEAGUECLIENT");
        string p1 = WriteFile(dir, "LeagueClientUx.exe", "MZ-LEAGUECLIENTUX");
        string p2 = WriteFile(dir, "LeagueClientUxRender.exe", "MZ-LEAGUECLIENTUXRENDER");
        string p3 = Path.Combine(dir, "LeagueCrashHandler64.exe");
        string g0 = WriteFile(gameDir, "League of Legends.exe", "MZ-ACTUAL-GAME");
        string g1 = WriteFile(gameDir, "LeagueCrashHandler64.exe", "MZ-INGAME-CRASH");
        string snapshot = TempFixture.Snapshot(dir);
        string gameSnapshot = TempFixture.Snapshot(gameDir);
        var store = new FakeCompatibilityFlagStore();
        store.Values[p1] = "~ RUNASADMIN HIGHDPIAWARE";
        store.Values[p2] = "~ DISABLEDXMAXIMIZEDWINDOWEDMODE WIN8RTM";
        store.Values[g0] = "~ RUNASADMIN";

        var report = new FullscreenOptimizationService(store).Execute(dir, gameDir);

        Assert.Equal(new[]
        {
            "LeagueClient.exe", "LeagueClientUx.exe", "LeagueClientUxRender.exe", "LeagueCrashHandler64.exe",
            "League of Legends.exe", "LeagueCrashHandler64.exe",
        }, report.Results.Select(r => r.Name));
        Assert.Equal(new[]
        {
            "局外客户端", "局外客户端", "局外客户端", "局外客户端", "局内客户端", "局内客户端",
        }, report.Results.Select(r => r.Category));
        Assert.Equal(Path.GetFullPath(dir), report.TargetDirectory);
        Assert.Equal(Path.GetFullPath(gameDir), report.GameDirectory);
        Assert.Equal(6, report.Total);
        Assert.Equal(4, report.Succeeded);
        Assert.Equal(2, report.Skipped);
        Assert.Equal(0, report.Failed);
        Assert.Equal(4, store.Writes);
        Assert.Equal("~ DISABLEDXMAXIMIZEDWINDOWEDMODE", store.Values[p0]);
        Assert.Equal("~ RUNASADMIN HIGHDPIAWARE DISABLEDXMAXIMIZEDWINDOWEDMODE", store.Values[p1]);
        Assert.Equal("~ DISABLEDXMAXIMIZEDWINDOWEDMODE WIN8RTM", store.Values[p2]);
        Assert.False(store.Values.ContainsKey(p3));
        Assert.Equal("~ RUNASADMIN DISABLEDXMAXIMIZEDWINDOWEDMODE", store.Values[g0]);
        Assert.Equal("~ DISABLEDXMAXIMIZEDWINDOWEDMODE", store.Values[g1]);
        var r0 = report.Results[0];
        Assert.Equal(TweakStatuses.Success, r0.Status); Assert.True(r0.Verified); Assert.Contains(FullscreenOptimizationService.DisabledFlag, r0.Reason);
        var r1 = report.Results[1];
        Assert.Equal(TweakStatuses.Success, r1.Status); Assert.True(r1.Verified); Assert.Contains("原有其他标记已保留", r1.Reason);
        var r2 = report.Results[2];
        Assert.Equal(TweakStatuses.Skipped, r2.Status); Assert.True(r2.Verified); Assert.Contains("无需重复写入", r2.Reason);
        var r3 = report.Results[3];
        Assert.Equal(TweakStatuses.Skipped, r3.Status); Assert.Null(r3.Verified); Assert.Contains("文件不存在", r3.Reason);
        var r4 = report.Results[4];
        Assert.Equal("局内客户端", r4.Category); Assert.Equal(TweakStatuses.Success, r4.Status); Assert.True(r4.Verified); Assert.Contains("原有其他标记已保留", r4.Reason); Assert.Equal(g0, r4.Path);
        var r5 = report.Results[5];
        Assert.Equal("局内客户端", r5.Category); Assert.Equal(TweakStatuses.Success, r5.Status); Assert.True(r5.Verified); Assert.Equal(g1, r5.Path);
        Assert.Contains("禁用全屏优化", report.Effect);
        Assert.Equal(snapshot, TempFixture.Snapshot(dir)); // 不写入或重命名任何 exe，仅写兼容性标记。
        Assert.Equal(gameSnapshot, TempFixture.Snapshot(gameDir));
    }

    [Fact]
    public void FullscreenOptimization_PermissionFailureAndVerificationFailure_AreReported_AndLaterFilesStillProcessed()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "联盟 客户端");
        string missingGameDir = Path.Combine(f.BaseDir, "联盟 局内");
        WriteFile(dir, "LeagueClient.exe", "A");
        string denied = WriteFile(dir, "LeagueClientUx.exe", "B");
        string corrupt = WriteFile(dir, "LeagueClientUxRender.exe", "C");
        string last = WriteFile(dir, "LeagueCrashHandler64.exe", "D");
        var store = new FakeCompatibilityFlagStore();
        store.DenyWrite.Add(denied); store.CorruptWrite.Add(corrupt);
        var report = new FullscreenOptimizationService(store).Execute(dir, missingGameDir);

        Assert.Equal(2, report.Succeeded); Assert.Equal(2, report.Skipped); Assert.Equal(2, report.Failed);
        var failPermission = report.Results.Single(r => r.Category == "局外客户端" && r.Name == "LeagueClientUx.exe");
        Assert.Equal(TweakStatuses.Failed, failPermission.Status); Assert.False(failPermission.Verified); Assert.Contains("权限不足", failPermission.Reason);
        Assert.False(store.Values.ContainsKey(denied));
        var failVerify = report.Results.Single(r => r.Category == "局外客户端" && r.Name == "LeagueClientUxRender.exe");
        Assert.Equal(TweakStatuses.Failed, failVerify.Status); Assert.False(failVerify.Verified); Assert.Contains("回读验证失败", failVerify.Reason);
        Assert.Contains(FullscreenOptimizationService.DisabledFlag, store.Values[last]);
        var lastExternal = report.Results.Single(r => r.Category == "局外客户端" && r.Name == "LeagueCrashHandler64.exe");
        Assert.Equal(TweakStatuses.Success, lastExternal.Status);
        Assert.All(report.Results.Where(r => r.Category == "局内客户端"), r => { Assert.Equal(TweakStatuses.Skipped, r.Status); Assert.Null(r.Verified); Assert.Contains("目标目录不存在", r.Reason); });
        Assert.All(report.Results.Where(r => r.Category == "局内客户端"), r => Assert.False(store.Values.ContainsKey(r.Path)));
    }

    [Fact]
    public void FullscreenOptimization_Restore_RemovesOnlyDisabledFlag_PreservesOtherFlags_AndIsIdempotent()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "关闭 优化", "英雄联盟", "LeagueClient");
        string gameDir = Path.Combine(f.BaseDir, "关闭 优化", "英雄联盟", "Game");
        string p0 = WriteFile(dir, "LeagueClient.exe", "A");
        string p1 = WriteFile(dir, "LeagueClientUx.exe", "B");
        string p2 = WriteFile(dir, "LeagueClientUxRender.exe", "C");
        string p3 = Path.Combine(dir, "LeagueCrashHandler64.exe");
        string g0 = WriteFile(gameDir, "League of Legends.exe", "D");
        string g1 = WriteFile(gameDir, "LeagueCrashHandler64.exe", "E");
        var store = new FakeCompatibilityFlagStore();
        store.Values[p0] = "~ DISABLEDXMAXIMIZEDWINDOWEDMODE";
        store.Values[p1] = "~ RUNASADMIN HIGHDPIAWARE DISABLEDXMAXIMIZEDWINDOWEDMODE WIN8RTM";
        store.Values[p2] = "~ RUNASADMIN";
        store.Values[g0] = "~ RUNASADMIN DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE";
        store.Values[g1] = "~ disabledxmaximizedwindowedmode";

        var report = new FullscreenOptimizationService(store).Restore(dir, gameDir);

        Assert.Equal(FullscreenOptimizationService.OperationRestore, report.Operation);
        Assert.Equal(FullscreenOptimizationService.RestoreEffectDescription, report.Effect);
        Assert.Equal(new[] { "局外客户端", "局外客户端", "局外客户端", "局外客户端", "局内客户端", "局内客户端" }, report.Results.Select(r => r.Category));
        Assert.Equal(new[] { "LeagueClient.exe", "LeagueClientUx.exe", "LeagueClientUxRender.exe", "LeagueCrashHandler64.exe", "League of Legends.exe", "LeagueCrashHandler64.exe" }, report.Results.Select(r => r.Name));
        Assert.Equal(6, report.Total); Assert.Equal(4, report.Succeeded); Assert.Equal(2, report.Skipped); Assert.Equal(0, report.Failed);
        Assert.Equal(2, store.Writes); Assert.Equal(2, store.Deletes);
        Assert.False(store.Values.ContainsKey(p0)); // 仅有禁用标记时删除整条值，不留空 "~"。
        Assert.Equal("~ RUNASADMIN HIGHDPIAWARE WIN8RTM", store.Values[p1]); // 保留其他标记及原有顺序。
        Assert.Equal("~ RUNASADMIN", store.Values[p2]);
        Assert.False(store.Values.ContainsKey(p3));
        Assert.Equal("~ RUNASADMIN HIGHDPIAWARE", store.Values[g0]);
        Assert.False(store.Values.ContainsKey(g1)); // 小写标记也忽略大小写识别并移除。
        var r0 = report.Results[0];
        Assert.Equal(TweakStatuses.Success, r0.Status); Assert.True(r0.Verified); Assert.Contains("整条 Layers 值已删除", r0.Reason);
        var r1 = report.Results[1];
        Assert.Equal(TweakStatuses.Success, r1.Status); Assert.True(r1.Verified); Assert.Contains("原有其他标记已保留", r1.Reason); Assert.DoesNotContain(FullscreenOptimizationService.DisabledFlag, CompatibilityFlagCodec.RemoveFlag("~ RUNASADMIN " + FullscreenOptimizationService.DisabledFlag, FullscreenOptimizationService.DisabledFlag));
        var r2 = report.Results[2];
        Assert.Equal(TweakStatuses.Skipped, r2.Status); Assert.True(r2.Verified); Assert.Contains("无需移除", r2.Reason);
        var r3 = report.Results[3];
        Assert.Equal(TweakStatuses.Skipped, r3.Status); Assert.Null(r3.Verified); Assert.Contains("文件不存在", r3.Reason);
        Assert.Equal(TweakStatuses.Success, report.Results[4].Status); Assert.Equal(TweakStatuses.Success, report.Results[5].Status);

        var again = new FullscreenOptimizationService(store).Restore(dir, gameDir);
        Assert.Equal(0, again.Succeeded); Assert.Equal(6, again.Skipped); Assert.Equal(0, again.Failed);
        Assert.Equal(2, store.Writes); Assert.Equal(2, store.Deletes);
        Assert.All(again.Results.Where(r => r.Verified == true), r => Assert.Contains("无需移除", r.Reason));
        Assert.Equal(1, again.Results.Count(r => r.Verified == null)); // 仅物理缺失项未验证；已删整条值的现有 exe 回读确认未设置后跳过。
        Assert.Equal("~ RUNASADMIN HIGHDPIAWARE WIN8RTM", store.Values[p1]);
    }

    [Fact]
    public void FullscreenOptimization_Restore_Failures_AreReported_AndLaterFilesStillProcessed()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "联盟 还原失败");
        string missingGameDir = Path.Combine(f.BaseDir, "联盟 还原局内缺失");
        string p0 = WriteFile(dir, "LeagueClient.exe", "A");
        string p1 = WriteFile(dir, "LeagueClientUx.exe", "B");
        string p2 = WriteFile(dir, "LeagueClientUxRender.exe", "C");
        string p3 = WriteFile(dir, "LeagueCrashHandler64.exe", "D");
        var store = new FakeCompatibilityFlagStore();
        store.Values[p0] = "~ DISABLEDXMAXIMIZEDWINDOWEDMODE"; store.DenyDelete.Add(p0);
        store.Values[p1] = "~ RUNASADMIN DISABLEDXMAXIMIZEDWINDOWEDMODE WIN8RTM"; store.KeepOriginalOnSet.Add(p1);
        store.Values[p2] = "~ HIGHDPIAWARE";
        store.Values[p3] = "~ DISABLEDXMAXIMIZEDWINDOWEDMODE";

        var report = new FullscreenOptimizationService(store).Restore(dir, missingGameDir);

        Assert.Equal(1, report.Succeeded); Assert.Equal(3, report.Skipped); Assert.Equal(2, report.Failed);
        Assert.Equal(1, store.Deletes); Assert.Equal(1, store.Writes);
        Assert.Equal("~ DISABLEDXMAXIMIZEDWINDOWEDMODE", store.Values[p0]); // 删除被拒绝，值未丢。
        Assert.Equal("~ RUNASADMIN DISABLEDXMAXIMIZEDWINDOWEDMODE WIN8RTM", store.Values[p1]); // 写入未生效，旧标记仍在。
        Assert.Equal("~ HIGHDPIAWARE", store.Values[p2]);
        Assert.False(store.Values.ContainsKey(p3)); // 前两项失败后仍继续处理并成功。
        var failDelete = report.Results[0];
        Assert.Equal(TweakStatuses.Failed, failDelete.Status); Assert.False(failDelete.Verified); Assert.Contains("移除兼容性标记失败", failDelete.Reason); Assert.Contains("权限不足", failDelete.Reason); Assert.Equal("局外客户端", failDelete.Category);
        var failReadBack = report.Results[1];
        Assert.Equal(TweakStatuses.Failed, failReadBack.Status); Assert.False(failReadBack.Verified); Assert.Contains("回读验证失败", failReadBack.Reason); Assert.Contains("仍存在", failReadBack.Reason);
        Assert.Equal(TweakStatuses.Skipped, report.Results[2].Status); Assert.True(report.Results[2].Verified);
        Assert.Equal(TweakStatuses.Success, report.Results[3].Status); Assert.True(report.Results[3].Verified);
        Assert.All(report.Results.Where(r => r.Category == "局内客户端"), r => { Assert.Equal(TweakStatuses.Skipped, r.Status); Assert.Null(r.Verified); Assert.Contains("目标目录不存在", r.Reason); });
    }

    [Fact]
    public void LockGameSettings_SetsOnlyReadOnly_PreservesBytes_DeduplicatesInputIni_AndIsIdempotent()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "WeGame 应用 数据", "英雄联盟", "Game", "Config 配置");
        var contents = new Dictionary<string, string>
        {
            ["game.cfg"] = "[Video]\r\nWidth=2560\r\nHeight=1440\r\n[Audio]\r\nVolume=80\r\n",
            ["input.ini"] = "[Hotkeys]\r\nSpell1=Q\r\nSpell2=W\r\nQuickCast=1\r\n",
            ["PersistedSettings.json"] = "{\"locale\":\"zh_CN\",\"note\":\"中文内容保持逐字节不变\"}",
        };
        foreach (var kv in contents) WriteFile(dir, kv.Key, kv.Value);
        string extra = WriteFile(dir, "keep-me.txt", "not a target");
        var hashesBefore = contents.Keys.ToDictionary(n => n, n => TempFixture.Sha256(Path.Combine(dir, n)));
        var lengthsBefore = contents.Keys.ToDictionary(n => n, n => new FileInfo(Path.Combine(dir, n)).Length);
        string[] configuredWithDuplicates = { "game.cfg", "input.ini", "input.ini", "INPUT.INI", "PersistedSettings.json", "Input.Ini" };

        var report = new GameSettingsLockService().Execute(dir, configuredWithDuplicates);

        Assert.Equal(new[] { "game.cfg", "input.ini", "PersistedSettings.json" }, report.Results.Select(r => r.Name));
        Assert.Equal(3, report.Total); Assert.Equal(3, report.Succeeded); Assert.Equal(0, report.Skipped); Assert.Equal(0, report.Failed);
        Assert.False(report.ContentModified);
        foreach (string name in contents.Keys)
        {
            string path = Path.Combine(dir, name);
            Assert.Equal(hashesBefore[name], TempFixture.Sha256(path));
            Assert.Equal(lengthsBefore[name], new FileInfo(path).Length);
            Assert.NotEqual(0, (int)(File.GetAttributes(path) & FileAttributes.ReadOnly));
        }
        Assert.Equal(0, (int)(File.GetAttributes(extra) & FileAttributes.ReadOnly));
        var r = report.Results.ToDictionary(x => x.Name);
        Assert.True(r["game.cfg"].Verified); Assert.Equal(TweakStatuses.Success, r["game.cfg"].Status);
        Assert.Contains("非快捷键", r["game.cfg"].Purpose); Assert.Contains("视频和音频", r["game.cfg"].Purpose); Assert.Contains("重置", r["game.cfg"].Purpose);
        Assert.Contains("热键", r["input.ini"].Purpose); Assert.Contains("快捷施法", r["input.ini"].Purpose); Assert.Contains("防止键位设置被游戏改写", r["input.ini"].Purpose);
        Assert.Contains("每次退出或登录", r["PersistedSettings.json"].Purpose); Assert.Contains("自动重写", r["PersistedSettings.json"].Purpose); Assert.Contains("冻结", r["PersistedSettings.json"].Purpose);
        Assert.Contains("未修改文件内容", r["game.cfg"].Reason);

        var again = new GameSettingsLockService().Execute(dir);
        Assert.Equal(0, again.Succeeded); Assert.Equal(3, again.Skipped); Assert.Equal(0, again.Failed);
        Assert.All(again.Results, item => { Assert.True(item.Verified); Assert.Contains("已是只读", item.Reason); });
        foreach (string name in contents.Keys)
        {
            string path = Path.Combine(dir, name);
            Assert.Equal(hashesBefore[name], TempFixture.Sha256(path));
            Assert.NotEqual(0, (int)(File.GetAttributes(path) & FileAttributes.ReadOnly));
        }
    }

    [Fact]
    public void LockGameSettings_MissingFilesAndAlreadyReadOnly_AreSkippedWithReasons()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "英雄联盟 配置", "Game", "Config");
        string input = Path.Combine(dir, "input.ini");
        WriteFile(dir, "input.ini", "[Hotkeys]\n");
        File.SetAttributes(input, File.GetAttributes(input) | FileAttributes.ReadOnly);

        var report = new GameSettingsLockService().Execute(dir);

        Assert.Equal(0, report.Succeeded); Assert.Equal(3, report.Skipped); Assert.Equal(0, report.Failed);
        var existing = report.Results.Single(r => r.Name == "input.ini");
        Assert.True(existing.Verified); Assert.Contains("已是只读", existing.Reason);
        foreach (string missing in new[] { "game.cfg", "PersistedSettings.json" })
        {
            var r = report.Results.Single(x => x.Name == missing);
            Assert.Equal(TweakStatuses.Skipped, r.Status); Assert.Null(r.Verified); Assert.Contains("文件不存在", r.Reason);
        }
        Assert.NotEqual(0, (int)(File.GetAttributes(input) & FileAttributes.ReadOnly));
    }

    [Fact]
    public void LockGameSettings_PermissionFailureAndVerificationFailure_AreReported_AndLaterFilesStillProcessed()
    {
        string dir = Path.Combine(@"C:\虚拟 配置测试", "英雄联盟", "Game", "Config");
        string p0 = Path.Combine(dir, "game.cfg");
        string p1 = Path.Combine(dir, "input.ini");
        string p2 = Path.Combine(dir, "PersistedSettings.json");
        var files = new FakeFileAttributeStore();
        files.Files[p0] = FileAttributes.Archive; files.Files[p1] = FileAttributes.Archive; files.Files[p2] = FileAttributes.Archive;
        files.DenySet.Add(p1); files.IgnoreReadOnly.Add(p2);

        var report = new GameSettingsLockService(files).Execute(dir);

        Assert.Equal(1, report.Succeeded); Assert.Equal(0, report.Skipped); Assert.Equal(2, report.Failed);
        Assert.NotEqual(0, (int)(files.Files[p0] & FileAttributes.ReadOnly));
        Assert.Equal(TweakStatuses.Success, report.Results[0].Status); Assert.True(report.Results[0].Verified);
        Assert.Equal(TweakStatuses.Failed, report.Results[1].Status); Assert.False(report.Results[1].Verified); Assert.Contains("权限不足", report.Results[1].Reason);
        Assert.Equal(FileAttributes.Archive, files.Files[p1]);
        Assert.Equal(TweakStatuses.Failed, report.Results[2].Status); Assert.False(report.Results[2].Verified); Assert.Contains("回读验证失败", report.Results[2].Reason);
        Assert.False(report.ContentModified);
    }

    [Fact]
    public void LockGameSettings_Unlock_RemovesOnlyReadOnly_PreservesContentAndOtherAttributes_IsIdempotent()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "解锁 数据", "英雄联盟", "Game", "Config");
        var contents = new Dictionary<string, string>
        {
            ["game.cfg"] = "[Video]\r\nWidth=1920\r\n[Audio]\r\nVolume=35\r\n",
            ["input.ini"] = "[Hotkeys]\r\nSpell1=Q\r\n",
            ["PersistedSettings.json"] = "{\"locale\":\"zh_CN\",\"note\":\"不要改写我\"}",
        };
        foreach (var kv in contents) WriteFile(dir, kv.Key, kv.Value);
        var hashes = contents.Keys.ToDictionary(n => n, n => TempFixture.Sha256(Path.Combine(dir, n)));
        foreach (string name in GameSettingsLockService.DefaultTargetFileNames)
        {
            string path = Path.Combine(dir, name);
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly | FileAttributes.NotContentIndexed);
        }
        string extra = WriteFile(dir, "not-a-target.txt", "keep read-only only on target files");
        File.SetAttributes(extra, File.GetAttributes(extra) | FileAttributes.ReadOnly);
        var beforeOtherBits = GameSettingsLockService.DefaultTargetFileNames.ToDictionary(n => n, n => File.GetAttributes(Path.Combine(dir, n)) & ~FileAttributes.ReadOnly);

        var report = new GameSettingsLockService().Unlock(dir);

        Assert.Equal(GameSettingsLockService.OperationUnlock, report.Operation);
        Assert.Equal(GameSettingsLockService.DefaultTargetFileNames, report.Results.Select(r => r.Name));
        Assert.False(report.ContentModified);
        Assert.Equal(3, report.Total); Assert.Equal(3, report.Succeeded); Assert.Equal(0, report.Skipped); Assert.Equal(0, report.Failed);
        foreach (string name in contents.Keys)
        {
            string path = Path.Combine(dir, name);
            FileAttributes attr = File.GetAttributes(path);
            Assert.Equal(0, (int)(attr & FileAttributes.ReadOnly));
            Assert.Equal(beforeOtherBits[name], attr & ~FileAttributes.ReadOnly);
            Assert.Equal(hashes[name], TempFixture.Sha256(path));
        }
        Assert.NotEqual(0, (int)(File.GetAttributes(extra) & FileAttributes.ReadOnly)); // 非目标文件即使只读也不动。
        Assert.All(report.Results, r => { Assert.True(r.Verified); Assert.Contains("未修改文件内容及其他属性", r.Reason); });

        var again = new GameSettingsLockService().Unlock(dir);
        Assert.Equal(0, again.Succeeded); Assert.Equal(3, again.Skipped); Assert.Equal(0, again.Failed);
        Assert.All(again.Results, r => { Assert.True(r.Verified); Assert.Contains("不是只读", r.Reason); });
        foreach (string name in contents.Keys) Assert.Equal(hashes[name], TempFixture.Sha256(Path.Combine(dir, name)));
        // using 清理夹具前恢复额外文件的普通属性。
        File.SetAttributes(extra, FileAttributes.Normal);
    }

    [Fact]
    public void LockGameSettings_Unlock_AcceptsNormalizedNormalAttributes_WhenReadOnlyWasTheOnlyAttribute()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string dir = Path.Combine(f.BaseDir, "仅只读属性", "英雄联盟", "Game", "Config");
        var hashes = new Dictionary<string, string>();
        foreach (string name in GameSettingsLockService.DefaultTargetFileNames)
        {
            string path = WriteFile(dir, name, "original bytes for " + name);
            hashes[name] = TempFixture.Sha256(path);
            // 用 ReadOnly 替换全部属性（非追加），模拟 attrib +R 或资源管理器手动设为只读。
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }

        var report = new GameSettingsLockService().Unlock(dir);

        Assert.Equal(GameSettingsLockService.OperationUnlock, report.Operation);
        Assert.False(report.ContentModified);
        Assert.Equal(3, report.Succeeded); Assert.Equal(0, report.Skipped); Assert.Equal(0, report.Failed);
        foreach (string name in hashes.Keys)
        {
            string path = Path.Combine(dir, name);
            FileAttributes attr = File.GetAttributes(path);
            Assert.Equal(0, (int)(attr & FileAttributes.ReadOnly));
            Assert.True((attr & ~FileAttributes.ReadOnly) == 0 || (attr & ~FileAttributes.ReadOnly) == FileAttributes.Normal);
            Assert.Equal(hashes[name], TempFixture.Sha256(path));
        }
        Assert.All(report.Results, r => { Assert.True(r.Verified); Assert.Contains("未修改文件内容及其他属性", r.Reason); });
        var again = new GameSettingsLockService().Unlock(dir);
        Assert.Equal(0, again.Succeeded); Assert.Equal(3, again.Skipped); Assert.Equal(0, again.Failed);
    }

    [Fact]
    public void LockGameSettings_Unlock_PermissionFailureAndReadBackFailure_AreReported_AndLaterFilesStillProcessed()
    {
        string dir = Path.Combine(@"C:\虚拟解锁测试", "英雄联盟", "Game", "Config");
        string p0 = Path.Combine(dir, "game.cfg");
        string p1 = Path.Combine(dir, "input.ini");
        string p2 = Path.Combine(dir, "PersistedSettings.json");
        var files = new FakeFileAttributeStore();
        files.Files[p0] = FileAttributes.Archive | FileAttributes.ReadOnly | FileAttributes.Hidden;
        files.Files[p1] = FileAttributes.Archive | FileAttributes.ReadOnly;
        files.Files[p2] = FileAttributes.Archive | FileAttributes.ReadOnly | FileAttributes.System;
        files.DenySet.Add(p1); files.KeepReadOnlyOnSet.Add(p2);

        var report = new GameSettingsLockService(files).Unlock(dir);

        Assert.Equal(GameSettingsLockService.OperationUnlock, report.Operation);
        Assert.False(report.ContentModified);
        Assert.Equal(1, report.Succeeded); Assert.Equal(0, report.Skipped); Assert.Equal(2, report.Failed);
        Assert.Equal(FileAttributes.Archive | FileAttributes.Hidden, files.Files[p0]);
        Assert.Equal(TweakStatuses.Success, report.Results[0].Status); Assert.True(report.Results[0].Verified); Assert.Contains("恢复可写", report.Results[0].Reason);
        Assert.Equal(FileAttributes.Archive | FileAttributes.ReadOnly, files.Files[p1]);
        Assert.Equal(TweakStatuses.Failed, report.Results[1].Status); Assert.False(report.Results[1].Verified); Assert.Contains("解除只读属性失败", report.Results[1].Reason); Assert.Contains("权限不足", report.Results[1].Reason);
        Assert.Equal(FileAttributes.Archive | FileAttributes.ReadOnly | FileAttributes.System, files.Files[p2]);
        Assert.Equal(TweakStatuses.Failed, report.Results[2].Status); Assert.False(report.Results[2].Verified); Assert.Contains("回读验证失败", report.Results[2].Reason); Assert.Contains("仍然存在", report.Results[2].Reason);

        var missing = new GameSettingsLockService(new FakeFileAttributeStore()).Unlock(@"C:\虚拟不存在的解锁目录");
        Assert.Equal(0, missing.Succeeded); Assert.Equal(3, missing.Skipped); Assert.Equal(0, missing.Failed);
        Assert.All(missing.Results, r => { Assert.Null(r.Verified); Assert.Contains("文件不存在", r.Reason); });
    }

    [Fact]
    public void Cli_NewModules_RunIndependently_ReturnStructuredJson_AndDoNotOverlap()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string clientDir = Path.Combine(f.BaseDir, "WeGame 数据 空间", "英雄联盟", "LeagueClient");
        string gameDir = Path.Combine(f.BaseDir, "WeGame 数据 空间", "英雄联盟", "Game");
        foreach (string name in FullscreenOptimizationService.DefaultClientFileNames) WriteFile(clientDir, name, "MZ-" + name);
        foreach (string name in FullscreenOptimizationService.DefaultGameFileNames) WriteFile(gameDir, name, "MZ-GAME-" + name);
        var flags = new FakeCompatibilityFlagStore();
        var cli = TestKit.NewCli(f, compatibilityFlags: flags);
        int code = cli.Processor.Run(new[] { "--disable-fullscreen-optimizations", "--league-client-dir=" + clientDir, "--game-dir=" + gameDir, "--json" });
        Assert.Equal(0, code); Assert.Equal(string.Empty, cli.Error.ToString());
        using (var doc = JsonDocument.Parse(cli.Out.ToString()))
        {
            var r = doc.RootElement;
            Assert.Equal("ClientTune", r.GetProperty("tool").GetString()); Assert.Equal("1.1", r.GetProperty("version").GetString());
            Assert.Equal("disable-fullscreen-optimizations", r.GetProperty("module").GetString());
            Assert.Equal(clientDir, r.GetProperty("targetDirectory").GetString());
            Assert.Equal(gameDir, r.GetProperty("gameDirectory").GetString());
            Assert.Equal("DISABLEDXMAXIMIZEDWINDOWEDMODE", r.GetProperty("compatibilityFlag").GetString());
            Assert.Equal(6, r.GetProperty("total").GetInt32()); Assert.Equal(6, r.GetProperty("succeeded").GetInt32()); Assert.Equal(0, r.GetProperty("skipped").GetInt32()); Assert.Equal(0, r.GetProperty("failed").GetInt32());
            var results = r.GetProperty("results");
            Assert.Equal(6, results.GetArrayLength());
            int index = 0;
            foreach (var item in results.EnumerateArray())
            {
                Assert.Equal("success", item.GetProperty("status").GetString()); Assert.True(item.GetProperty("verified").GetBoolean());
                Assert.Equal(index < 4 ? "局外客户端" : "局内客户端", item.GetProperty("category").GetString());
                Assert.Equal(index < 4 ? clientDir : gameDir, Path.GetDirectoryName(item.GetProperty("path").GetString()!));
                Assert.Contains(FullscreenOptimizationService.DisabledFlag, item.GetProperty("reason").GetString());
                Assert.True(flags.Values.ContainsKey(item.GetProperty("path").GetString()!));
                index++;
            }
            Assert.Equal(Path.Combine(gameDir, "League of Legends.exe"), results[4].GetProperty("path").GetString());
            Assert.Equal(Path.Combine(gameDir, "LeagueCrashHandler64.exe"), results[5].GetProperty("path").GetString());
        }

        string configDir = Path.Combine(f.BaseDir, "WeGame 数据 空间", "英雄联盟", "Game", "Config");
        foreach (string name in GameSettingsLockService.DefaultTargetFileNames) WriteFile(configDir, name, "原样内容 " + name);
        var hashes = Directory.GetFiles(configDir).ToDictionary(p => p, TempFixture.Sha256);
        var lockCli = TestKit.NewCli(f);
        int lockCode = lockCli.Processor.Run(new[] { "--lock-game-settings", "--game-config-dir=" + configDir, "--json" });
        Assert.Equal(0, lockCode); Assert.Equal(string.Empty, lockCli.Error.ToString());
        using (var doc = JsonDocument.Parse(lockCli.Out.ToString()))
        {
            var r = doc.RootElement;
            Assert.Equal("lock-game-settings", r.GetProperty("module").GetString()); Assert.Equal(configDir, r.GetProperty("targetDirectory").GetString());
            Assert.False(r.GetProperty("contentModified").GetBoolean());
            Assert.Equal(3, r.GetProperty("total").GetInt32()); Assert.Equal(3, r.GetProperty("succeeded").GetInt32()); Assert.Equal(0, r.GetProperty("failed").GetInt32()); Assert.Equal(0, r.GetProperty("skipped").GetInt32());
            Assert.Equal(3, r.GetProperty("results").GetArrayLength());
            foreach (var item in r.GetProperty("results").EnumerateArray()) { Assert.Equal("success", item.GetProperty("status").GetString()); Assert.True(item.GetProperty("verified").GetBoolean()); Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("purpose").GetString())); Assert.False(item.TryGetProperty("category", out _)); }
        }
        foreach (string path in hashes.Keys) { Assert.Equal(hashes[path], TempFixture.Sha256(path)); Assert.NotEqual(0, (int)(File.GetAttributes(path) & FileAttributes.ReadOnly)); }
        Assert.Equal(6, flags.Values.Count); // 运行锁定模块没有写入任何兼容性标记。

        var again = TestKit.NewCli(f);
        Assert.Equal(0, again.Processor.Run(new[] { "--lock-game-settings", "--game-config-dir=" + configDir, "--json" }));
        using (var doc = JsonDocument.Parse(again.Out.ToString()))
        {
            var r = doc.RootElement;
            Assert.Equal(0, r.GetProperty("succeeded").GetInt32()); Assert.Equal(3, r.GetProperty("skipped").GetInt32()); Assert.Equal(0, r.GetProperty("failed").GetInt32());
            Assert.All(r.GetProperty("results").EnumerateArray(), x => Assert.Contains("已是只读", x.GetProperty("reason").GetString()));
        }
    }

    [Fact]
    public void Cli_NewModules_ValidateCombinations_AndWriteReadableHumanReportsWithReasons()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        var flags = new FakeCompatibilityFlagStore();
        var bad = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, bad.Processor.Run(new[] { "--disable-fullscreen-optimizations", "--lock-game-settings" }));
        Assert.Contains("只能指定一个", bad.Error.ToString());
        var bad2 = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, bad2.Processor.Run(new[] { "--lock-game-settings", "--apply" }));
        Assert.Contains("不能与清理", bad2.Error.ToString());
        var bad3 = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, bad3.Processor.Run(new[] { "--league-client-dir=" + f.BaseDir }));
        Assert.Contains("只能与 --disable-fullscreen-optimizations", bad3.Error.ToString());
        var bad4 = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, bad4.Processor.Run(new[] { "--lock-game-settings", "--league-client-dir=" + f.BaseDir }));
        Assert.Contains("只能与 --disable-fullscreen-optimizations", bad4.Error.ToString());
        var bad5 = TestKit.NewCli(f);
        Assert.Equal(2, bad5.Processor.Run(new[] { "--game-config-dir=" }));
        Assert.Contains("需要目录路径", bad5.Error.ToString());
        var badGameAlone = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, badGameAlone.Processor.Run(new[] { "--game-dir=" + f.BaseDir }));
        Assert.Contains("--game-dir= 只能与 --disable-fullscreen-optimizations", badGameAlone.Error.ToString());
        var badGameLock = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, badGameLock.Processor.Run(new[] { "--lock-game-settings", "--game-dir=" + f.BaseDir }));
        Assert.Contains("--game-dir= 只能与 --disable-fullscreen-optimizations", badGameLock.Error.ToString());
        var badEmptyGame = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(2, badEmptyGame.Processor.Run(new[] { "--disable-fullscreen-optimizations", "--game-dir=" }));
        Assert.Contains("--game-dir= 需要目录路径", badEmptyGame.Error.ToString());

        string clientDir = Path.Combine(f.BaseDir, "英雄联盟 测试", "LeagueClient");
        string gameDir = Path.Combine(f.BaseDir, "英雄联盟 测试", "Game");
        WriteFile(clientDir, "LeagueClient.exe", "MZ");
        WriteFile(clientDir, "LeagueClientUx.exe", "MZ");
        WriteFile(gameDir, "League of Legends.exe", "MZ-GAME");
        WriteFile(gameDir, "LeagueCrashHandler64.exe", "MZ-GAME-CRASH");
        var humanFso = TestKit.NewCli(f, compatibilityFlags: flags);
        Assert.Equal(0, humanFso.Processor.Run(new[] { "--disable-fullscreen-optimizations", "--league-client-dir=" + clientDir, "--game-dir=" + gameDir }));
        string fsoText = humanFso.Out.ToString();
        Assert.Contains("禁用全屏优化（每用户兼容性标记）", fsoText); Assert.Contains("作用：", fsoText); Assert.Contains("DISABLEDXMAXIMIZEDWINDOWEDMODE", fsoText);
        Assert.Contains("局外客户端目录：" + clientDir, fsoText); Assert.Contains("局内客户端目录：" + gameDir, fsoText);
        int externalHeader = fsoText.IndexOf("[局外客户端]", StringComparison.Ordinal); int inGameHeader = fsoText.IndexOf("[局内客户端]", StringComparison.Ordinal);
        Assert.True(externalHeader >= 0 && inGameHeader > externalHeader);
        Assert.Contains(Path.Combine(gameDir, "League of Legends.exe"), fsoText); Assert.Contains(Path.Combine(gameDir, "LeagueCrashHandler64.exe"), fsoText);
        Assert.Equal(4, flags.Values.Count); // 仅两个旧 exe 与两个局内 exe 存在并写入，其余两项跳过。
        Assert.Contains("[成功]", fsoText); Assert.Contains("[跳过]", fsoText); Assert.Contains("文件不存在", fsoText);
        Assert.Contains("汇总：成功 4；跳过 2；失败 0；共 6 个文件。", fsoText);

        string configDir = Path.Combine(f.BaseDir, "英雄联盟 测试", "Game", "Config");
        WriteFile(configDir, "game.cfg", "[Video]\n");
        var humanLock = TestKit.NewCli(f);
        Assert.Equal(0, humanLock.Processor.Run(new[] { "--lock-game-settings", "--game-config-dir=" + configDir }));
        string lockText = humanLock.Out.ToString();
        Assert.Contains("仅设为只读，不改内容", lockText); Assert.Contains("[成功]", lockText); Assert.Contains("[跳过]", lockText);
        Assert.Contains("汇总：成功 1；跳过 2；失败 0；共 3 个文件。", lockText);
        Assert.Contains("input.ini 存储热键和快捷施法", lockText); Assert.Contains("game.cfg 存储视频和音频等非快捷键", lockText); Assert.Contains("PersistedSettings.json 游戏在每次退出或登录时会自动重写", lockText);
        Assert.Contains("冻结", lockText);
        var helpOut = TestKit.NewCli(f); Assert.Equal(0, helpOut.Processor.Run(new[] { "--help" }));
        Assert.Contains("--disable-fullscreen-optimizations", helpOut.Out.ToString()); Assert.Contains("--lock-game-settings", helpOut.Out.ToString());
    }
}

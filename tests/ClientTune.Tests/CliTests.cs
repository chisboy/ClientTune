using System.Text.Json;
using ClientTune.Core;
using ClientTune.Infrastructure.Cli;
using Xunit;

namespace ClientTune.Tests;

public class CliTests
{
    private static TempFixture RichFixture()
    {
        var f = new TempFixture();
        f.Add(@"LeagueClient\LeagueClient.log", "log-one");
        f.Add(@"LeagueClient\a.log", "log-two-data");
        f.Add(@"Game\Logs\g1.log", "game1");
        f.Add(@"Game\Logs\sub\g2.log", "game22");
        f.Add(@"TCLS\x.tmp", "tmp");
        f.Add(@"TCLS\a.bak", "bak");
        f.Add(@"tiny_cache\c.dat", "cache");
        f.Add(@"Cross\addon.txt", "addon-text");
        f.Add(@"Cross\addon.exe", "MZ-ADDON");
        f.Add(@"LeagueClient\FeedBack\feedback.exe", "MZ-FEEDBACK");
        return f;
    }

    [Fact]
    public void ParseErrors_ReturnExitCode2_AndHelpVersionWork()
    {
        using var f = new TempFixture();
        var cli = TestKit.NewCli(f);
        Assert.Equal(2, cli.Processor.Run(new[] { "--bogus" }));
        Assert.Contains("未知参数", cli.Error.ToString());
        Assert.Equal(2, cli.Processor.Run(new[] { "--dryrun", "--apply", "--path=" + f.Root }));
        Assert.Equal(2, cli.Processor.Run(new[] { "--path=" }));
        Assert.Equal(2, cli.Processor.Run(new[] { "--report", "--apply" }));
        Assert.Equal(0, cli.Processor.Run(new[] { "--version" }));
        Assert.Contains(ToolInfo.Version, cli.Out.ToString());
        var v = TestKit.NewCli(f);
        Assert.Equal(0, v.Processor.Run(new[] { "--help" }));
        Assert.Contains("--dryrun", v.Out.ToString());
        Assert.Contains("--restore=<operationId>", v.Out.ToString());
    }

    [Fact]
    public void DryRun_Json_IsStableParseable_AndZeroWrite()
    {
        using var f = RichFixture();
        var cli = TestKit.NewCli(f);
        string snapshot = TempFixture.Snapshot(f.BaseDir);
        int code = cli.Processor.Run(new[] { "--dryrun", "--path=" + f.Root, "--json" });
        Assert.Equal(0, code);
        Assert.Equal("", cli.Error.ToString());
        Assert.Equal(snapshot, TempFixture.Snapshot(f.BaseDir));
        Assert.False(Directory.Exists(cli.QuarantineDir));
        using var doc = JsonDocument.Parse(cli.Out.ToString());
        var r = doc.RootElement;
        Assert.Equal("dryrun", r.GetProperty("mode").GetString());
        Assert.Equal(f.Root, r.GetProperty("root").GetString());
        Assert.Equal("命令行 --path", r.GetProperty("rootSource").GetString());
        Assert.True(r.GetProperty("rootEvidence").GetProperty("passed").GetBoolean());
        var totals = r.GetProperty("totals");
        Assert.Equal(1, totals.GetProperty("maxTier").GetInt32());
        int planned = totals.GetProperty("plannedItems").GetInt32();
        Assert.Equal(5, planned); // logs.leagueclient, logs.game, tmp.tcls, bak.tcls, cache.update
        Assert.Equal(planned, r.GetProperty("plan").GetArrayLength());
        Assert.True(totals.GetProperty("plannedBytes").GetInt64() > 0);
        var items = r.GetProperty("items").EnumerateArray().ToList();
        var addon = items.Single(i => i.GetProperty("id").GetString() == "addon.cross");
        Assert.False(addon.GetProperty("planned").GetBoolean());
        Assert.True(addon.GetProperty("exists").GetBoolean());
        Assert.Equal(2, addon.GetProperty("tier").GetInt32());
        Assert.False(addon.GetProperty("protected").GetBoolean());
        foreach (var id in new[] { "addon.cross", "risky.wegame_launcher", "protected.tenprotect_tenio" })
        {
            var item = items.Single(i => i.GetProperty("id").GetString() == id);
            Assert.False(item.GetProperty("planned").GetBoolean());
            Assert.True(item.GetProperty("tier").GetInt32() >= 2);
        }
        var research = items.Single(i => i.GetProperty("id").GetString() == "protected.tenprotect_tenio");
        Assert.True(research.GetProperty("protected").GetBoolean());
        Assert.False(research.GetProperty("supported").GetBoolean());
        // 人类可读文本输出同样可用。
        var human = TestKit.NewCli(f);
        Assert.Equal(0, human.Processor.Run(new[] { "--dryrun", "--path=" + f.Root }));
        Assert.Contains("只读预演", human.Out.ToString());
        Assert.Contains("未修改文件或目录", human.Out.ToString());
        Assert.Equal(snapshot, TempFixture.Snapshot(f.BaseDir));
    }

    [Fact]
    public void RootFailure_Returns3_WithDiagnostics()
    {
        using var f = new TempFixture();
        var cli = TestKit.NewCli(f);
        string missing = Path.Combine(f.BaseDir, "no-such-dir");
        Assert.Equal(3, cli.Processor.Run(new[] { "--dryrun", "--path=" + missing, "--json" }));
        using var doc = JsonDocument.Parse(cli.Out.ToString());
        Assert.Equal(3, doc.RootElement.GetProperty("exitCode").GetInt32());
        Assert.True(doc.RootElement.GetProperty("rootEvidence").GetProperty("failures").GetArrayLength() > 0);

        var cli2 = TestKit.NewCli(f);
        string bad = Path.Combine(f.BaseDir, "unrelated");
        Directory.CreateDirectory(bad);
        Assert.Equal(3, cli2.Processor.Run(new[] { "--dryrun", "--path=" + bad }));
        Assert.Contains("四重硬特征", cli2.Error.ToString());

        // 没有 --path 且无任何来源命中 → 退出码 3。
        var cli3 = TestKit.NewCli(f);
        Assert.Equal(3, cli3.Processor.Run(new[] { "--dryrun" }));
    }

    [Fact]
    public void SilentWithoutApply_IsPreview_AndSilentApply_OnlyTouchesTier01()
    {
        using var f = RichFixture();
        var cli = TestKit.NewCli(f);
        string snapshot = TempFixture.Snapshot(f.Root);
        Assert.Equal(0, cli.Processor.Run(new[] { "--silent", "--path=" + f.Root, "--json" }));
        Assert.Equal(snapshot, TempFixture.Snapshot(f.Root));
        Assert.False(Directory.Exists(cli.QuarantineDir));
        using (var preview = JsonDocument.Parse(cli.Out.ToString())) Assert.False(preview.RootElement.GetProperty("wouldExecute").GetBoolean());

        var apply = TestKit.NewCli(f);
        int code = apply.Processor.Run(new[] { "--silent", "--apply", "--path=" + f.Root, "--json" });
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(apply.Out.ToString());
        var r = doc.RootElement;
        Assert.Equal(0, r.GetProperty("failed").GetInt32());
        Assert.True(r.GetProperty("succeeded").GetInt32() >= 5);
        Assert.True(r.GetProperty("freedBytes").GetInt64() > 0);
        Assert.Equal(0, r.GetProperty("skipped").GetProperty("protected").GetInt32()); // Tier 2 的 Cross\addon.exe 不进入 CLI 计划
        Assert.False(r.GetProperty("cancelled").GetBoolean());
        string sessionId = r.GetProperty("quarantineSessionId").GetString()!;
        Assert.False(string.IsNullOrEmpty(sessionId));
        Assert.False(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.False(File.Exists(f.P(@"Game\Logs\g1.log")));
        Assert.False(Directory.Exists(f.P(@"tiny_cache")));
        // Tier 2/3 与受保护文件保持原样。
        Assert.True(File.Exists(f.P(@"Cross\addon.txt")));
        Assert.True(File.Exists(f.P(@"Cross\addon.exe")));
        Assert.True(File.Exists(f.P(@"LeagueClient\FeedBack\feedback.exe")));
        Assert.True(File.Exists(f.P(@"Game\DATA\FINAL\")) == false);
        Assert.True(Directory.Exists(f.P(@"Game\DATA\FINAL")));
        // 最近报告已写入，可由 --report 读回。
        string reportPath = Path.Combine(f.BaseDir, "last-report.json");
        Assert.True(File.Exists(reportPath));
        string saved = File.ReadAllText(reportPath);
        Assert.Contains(sessionId, saved);
        var reportCli = TestKit.NewCli(f);
        Assert.Equal(0, reportCli.Processor.Run(new[] { "--report", "--json" }));
        using var savedDoc = JsonDocument.Parse(reportCli.Out.ToString());
        Assert.Equal(savedDoc.RootElement.GetProperty("operationId").GetString(), r.GetProperty("operationId").GetString());
        var humanReport = TestKit.NewCli(f);
        Assert.Equal(0, humanReport.Processor.Run(new[] { "--report" }));
        Assert.Contains("执行结果", humanReport.Out.ToString());
        Assert.Contains("释放", humanReport.Out.ToString());

        // 恢复预演不改动任何文件。
        var restorePreview = TestKit.NewCli(f);
        Assert.Equal(0, restorePreview.Processor.Run(new[] { "--restore=" + sessionId, "--json" }));
        using (var pdoc = JsonDocument.Parse(restorePreview.Out.ToString()))
        {
            Assert.Equal("restore-preview", pdoc.RootElement.GetProperty("mode").GetString());
            Assert.True(pdoc.RootElement.GetProperty("entries").GetArrayLength() >= 5);
        }
        Assert.False(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));

        // 冲突不覆盖 → 退出码 6；其余无冲突条目正常恢复。
        File.WriteAllText(f.P(@"LeagueClient\LeagueClient.log"), "NEW-LOG-IN-PLACE");
        var restoreConflict = TestKit.NewCli(f);
        Assert.Equal(6, restoreConflict.Processor.Run(new[] { "--restore=" + sessionId, "--apply", "--json" }));
        using (var cdoc = JsonDocument.Parse(restoreConflict.Out.ToString()))
        {
            var results = cdoc.RootElement.GetProperty("results").EnumerateArray().ToList();
            var conflict = results.Single(x => x.GetProperty("originalPath").GetString() == f.P(@"LeagueClient\LeagueClient.log"));
            Assert.Equal("SkippedConflict", conflict.GetProperty("outcome").GetString());
            Assert.True(cdoc.RootElement.GetProperty("hasConflicts").GetBoolean());
        }
        Assert.Equal("NEW-LOG-IN-PLACE", File.ReadAllText(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.True(File.Exists(f.P(@"Game\Logs\g1.log")));
        Assert.Equal("game22", File.ReadAllText(f.P(@"Game\Logs\sub\g2.log")));

        // 移除冲突文件后重试：剩余条目恢复成功，退出码 0。
        File.Delete(f.P(@"LeagueClient\LeagueClient.log"));
        var restoreOk = TestKit.NewCli(f);
        Assert.Equal(0, restoreOk.Processor.Run(new[] { "--restore=" + sessionId, "--apply", "--json" }));
        Assert.Equal("log-one", File.ReadAllText(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.Equal("bak", File.ReadAllText(f.P(@"TCLS\a.bak")));
        Assert.Equal("cache", File.ReadAllText(f.P(@"tiny_cache\c.dat")));

        // 会话已全部恢复：再次恢复无事可做（AlreadyRestored，不算失败或冲突）。
        var restoreAgain = TestKit.NewCli(f);
        Assert.Equal(0, restoreAgain.Processor.Run(new[] { "--restore=" + sessionId, "--apply", "--json" }));
        using (var adoc = JsonDocument.Parse(restoreAgain.Out.ToString()))
        {
            Assert.All(adoc.RootElement.GetProperty("results").EnumerateArray(), x => Assert.Equal("AlreadyRestored", x.GetProperty("outcome").GetString()));
        }
        // 操作 Id（不仅是目录名）也可用于恢复。
        string opId = r.GetProperty("operationId").GetString()!;
        var byOp = TestKit.NewCli(f);
        Assert.Equal(0, byOp.Processor.Run(new[] { "--restore=" + opId, "--json" }));
        Assert.Contains(sessionId, byOp.Out.ToString());
    }

    [Fact]
    public void ApplyWithoutSilent_Works_AndMissingReportOrSession_Return1()
    {
        using var f = RichFixture();
        var none = TestKit.NewCli(f);
        Assert.Equal(1, none.Processor.Run(new[] { "--report", "--json" }));
        var noSession = TestKit.NewCli(f);
        Assert.Equal(1, noSession.Processor.Run(new[] { "--restore=does-not-exist", "--apply", "--json" }));

        var apply = TestKit.NewCli(f);
        Assert.Equal(0, apply.Processor.Run(new[] { "--apply", "--path=" + f.Root }));
        Assert.Contains("执行结果", apply.Out.ToString());
        Assert.Contains("--restore=", apply.Out.ToString());
        Assert.False(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.True(File.Exists(f.P(@"Cross\addon.txt")));
    }

    [Fact]
    public void Apply_DoesNotPersistCleanupHistory_OrResurrectionHints()
    {
        using var f = RichFixture();
        var apply = TestKit.NewCli(f);
        Assert.Equal(0, apply.Processor.Run(new[] { "--silent", "--apply", "--path=" + f.Root, "--json" }));
        Assert.False(File.Exists(Path.Combine(f.BaseDir, "history.json")));
        // 客户端重建日志后再次预演只报告当前真实内容，不出现已移除的历史提示字段或旧记录。
        f.Add(@"Game\Logs\g1.log", "reborn");
        var preview = TestKit.NewCli(f, configureQuarantine: false);
        Assert.Equal(0, preview.Processor.Run(new[] { "--dryrun", "--path=" + f.Root, "--json" }));
        Assert.DoesNotContain("resurrectionNote", preview.Out.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("上次成功清理", preview.Out.ToString());
        Assert.False(File.Exists(Path.Combine(f.BaseDir, "history.json")));
    }
}

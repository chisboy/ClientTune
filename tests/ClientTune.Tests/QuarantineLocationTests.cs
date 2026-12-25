using ClientTune.Core;
using ClientTune.Infrastructure;
using Xunit;

namespace ClientTune.Tests;

/// <summary>默认清理文件保存位置为程序目录下的 ClientTune-Quarantine，不再使用游戏盘符根目录。</summary>
public class QuarantineLocationTests
{
    [Fact]
    public void DefaultDisplayLocation_IsProgramDirectory_NotGameDriveRoot()
    {
        var locator = new QuarantineLocator();
        const string gameRoot = @"D:\Game\WeGameApps\英雄联盟";
        string display = locator.ResolveForDisplay(gameRoot, new AppSettings());
        Assert.Equal(AppPaths.ProgramQuarantineDefault, display);
        Assert.Equal(Path.Combine(AppPaths.ProgramDirectory, "ClientTune-Quarantine"), display);
        Assert.NotEqual(Path.Combine(Path.GetPathRoot(gameRoot)!, "LoL-Component-Trimmer-Quarantine"), display);
        Assert.Equal(AppPaths.ProgramQuarantineDefault, locator.ProgramDirectoryCandidate());
    }

    [Fact]
    public void DefaultExecutionLocation_IsCreatedUnderProgramDirectory_NotDDrive()
    {
        string expected = AppPaths.ProgramQuarantineDefault;
        bool existed = Directory.Exists(expected);
        try
        {
            var locator = new QuarantineLocator();
            string actual = locator.ResolveForExecution(@"D:\Game\WeGameApps\英雄联盟", new AppSettings());
            Assert.Equal(expected, actual);
            Assert.True(Directory.Exists(expected));
            Assert.NotEqual(@"D:\LoL-Component-Trimmer-Quarantine", actual);
        }
        finally
        {
            if (!existed && Directory.Exists(expected)) Directory.Delete(expected, true);
        }
    }

    [Fact]
    public void ExplicitCustomLocation_StillTakesPriority()
    {
        var locator = new QuarantineLocator();
        string custom = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "clienttune-custom-quarantine"));
        var settings = new AppSettings { QuarantineDirectory = custom };
        Assert.Equal(custom, locator.ResolveForDisplay(@"D:\Game\LoL", settings));
    }
}
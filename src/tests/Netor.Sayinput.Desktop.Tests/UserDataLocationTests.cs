using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 数据目录覆盖开关。<c>SAYINPUT_USER_DATA</c> 是解压发行包做真机验证的唯一手段：
/// 不换数据目录，首启种子会被既有 config.json 挡住，验不出线上卷的默认值。
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class UserDataLocationTests
{
    private const string DefaultDirectory = @"C:\fallback\Sayinput";

    [TestMethod]
    public void Resolve_EmptyOrWhiteSpace_ShouldFallBackToDefault()
    {
        Assert.AreEqual(DefaultDirectory, UserDataLocation.Resolve(null, DefaultDirectory));
        Assert.AreEqual(DefaultDirectory, UserDataLocation.Resolve("", DefaultDirectory));
        Assert.AreEqual(DefaultDirectory, UserDataLocation.Resolve("   ", DefaultDirectory));
    }

    [TestMethod]
    public void Resolve_AbsolutePath_ShouldBeUsedAsIs()
    {
        var absolute = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sayinput-probe"));

        Assert.AreEqual(absolute, UserDataLocation.Resolve(absolute, DefaultDirectory));
    }

    [TestMethod]
    public void Resolve_RelativePath_ShouldBecomeAbsolute()
    {
        var resolved = UserDataLocation.Resolve("relative-data", DefaultDirectory);

        Assert.IsTrue(Path.IsPathRooted(resolved), "相对路径必须转成绝对路径，否则工作目录一变路径就飘");
        Assert.IsTrue(resolved.EndsWith("relative-data", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Resolve_ShouldTrimSurroundingSpaces()
    {
        var absolute = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sayinput-trim"));

        Assert.AreEqual(absolute, UserDataLocation.Resolve("  " + absolute + "  ", DefaultDirectory));
    }

    [TestMethod]
    public void Current_WithoutOverride_ShouldUseDataDirectoryUnderInstall()
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-portable");
        var previous = Environment.GetEnvironmentVariable(UserDataLocation.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(UserDataLocation.EnvironmentVariable, null);
            Assert.AreEqual(Path.Combine(install, "data"), UserDataLocation.Current(install));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UserDataLocation.EnvironmentVariable, previous);
        }
    }

    [TestMethod]
    public void Current_ShouldReadEnvironmentVariable()
    {
        var previous = Environment.GetEnvironmentVariable(UserDataLocation.EnvironmentVariable);
        var probe = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "sayinput-env-" + Guid.NewGuid().ToString("N")));
        try
        {
            Environment.SetEnvironmentVariable(UserDataLocation.EnvironmentVariable, probe);

            Assert.AreEqual(probe, UserDataLocation.Current(), "环境变量必须优先生效，否则真机无法用干净目录验首启");
        }
        finally
        {
            Environment.SetEnvironmentVariable(UserDataLocation.EnvironmentVariable, previous);
        }
    }
}


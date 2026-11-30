using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class PathResolverTests
{
    private static readonly PathResolver Resolver = new(
        installDirectory: "C:\\Apps\\Sayinput",
        userDataDirectory: "C:\\Users\\t\\AppData\\Local\\Sayinput");

    [TestMethod]
    public void ResolveInstall_Relative_ShouldCombineWithInstallDirectory()
    {
        var actual = Resolver.ResolveInstall("models\\model.gguf");

        Assert.AreEqual(@"C:\Apps\Sayinput\models\model.gguf", actual);
    }

    [TestMethod]
    public void ResolveUserData_Relative_ShouldCombineWithUserDataDirectory()
    {
        var actual = Resolver.ResolveUserData("history");

        Assert.AreEqual(@"C:\Users\t\AppData\Local\Sayinput\history", actual);
    }

    [TestMethod]
    public void ResolveInstall_Absolute_ShouldBeUsedAsIs()
    {
        var actual = Resolver.ResolveInstall(@"D:\models\model.gguf");

        Assert.AreEqual(@"D:\models\model.gguf", actual);
    }

    [TestMethod]
    public void ResolveUserData_EnvironmentVariable_ShouldExpand()
    {
        Environment.SetEnvironmentVariable("SAYINPUT_TEST_DIR", @"E:\data\logs");

        try
        {
            var actual = Resolver.ResolveUserData("%SAYINPUT_TEST_DIR%");

            Assert.AreEqual(@"E:\data\logs", actual);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SAYINPUT_TEST_DIR", null);
        }
    }
    [TestMethod]
    public void ResolveWakeModel_ShouldFallbackToModelsDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "sayinput-paths-" + Guid.NewGuid().ToString("N"));
        var modelDirectory = Path.Combine(root, "models", "kws-model");
        Directory.CreateDirectory(modelDirectory);

        try
        {
            var resolver = new PathResolver(root, Path.Combine(root, "data"));

            Assert.AreEqual(modelDirectory, resolver.ResolveWakeModel("kws-model"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

}

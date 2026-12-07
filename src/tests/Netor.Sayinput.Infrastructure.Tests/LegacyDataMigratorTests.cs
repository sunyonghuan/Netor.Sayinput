using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class LegacyDataMigratorTests
{
    [TestMethod]
    public void FirstRunCopiesSelectedDataAndPreservesBothSides()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("old");
            var data = root.CreateSubdirectory("data");
            var provider = source.CreateSubdirectory("providers/test");
            File.WriteAllText(Path.Combine(provider.FullName, "config.json"), "provider");
            File.WriteAllText(Path.Combine(source.FullName, "terms.txt"), "old");
            File.WriteAllText(Path.Combine(data.FullName, "terms.txt"), "new");
            source.CreateSubdirectory("logs");
            Assert.AreEqual(0, LegacyDataMigrator.CopyIfNeeded(source.FullName, data.FullName));
            Assert.IsFalse(Directory.Exists(Path.Combine(data.FullName, "providers")));
            var oldConfig = Path.Combine(source.FullName, "config.json");
            File.WriteAllText(oldConfig, "original");
            Assert.AreEqual(0, LegacyDataMigrator.CopyIfNeeded(source.FullName, data.FullName));
            Assert.AreEqual("original", File.ReadAllText(oldConfig));
            Assert.AreEqual("new", File.ReadAllText(Path.Combine(data.FullName, "terms.txt")));
            Assert.AreEqual("provider", File.ReadAllText(Path.Combine(data.FullName, "providers/test/config.json")));
            Assert.IsFalse(Directory.Exists(Path.Combine(data.FullName, "logs")));
            File.WriteAllText(oldConfig, "later");
            Assert.AreEqual(0, LegacyDataMigrator.CopyIfNeeded(source.FullName, data.FullName));
            Assert.AreEqual("original", File.ReadAllText(Path.Combine(data.FullName, "config.json")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

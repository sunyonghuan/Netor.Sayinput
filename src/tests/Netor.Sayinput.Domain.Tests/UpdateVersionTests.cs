using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class UpdateVersionTests
{
    [TestMethod]
    public void IsNewer_ShouldIgnoreSuffixAndRejectOlderOrEqual()
    {
        Assert.IsTrue(UpdateVersion.IsNewer("1.0.0", "1.2.0-beta"));
        Assert.IsFalse(UpdateVersion.IsNewer("1.2.0", "1.2.0"));
        Assert.IsFalse(UpdateVersion.IsNewer("1.3.0", "1.2.9"));
        Assert.IsFalse(UpdateVersion.IsNewer("1.0.0", "not-a-version"));
    }
}

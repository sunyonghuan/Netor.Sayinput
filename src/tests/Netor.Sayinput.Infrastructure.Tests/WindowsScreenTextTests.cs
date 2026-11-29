using Netor.Sayinput.Infrastructure.Platform.Automation;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class WindowsScreenTextTests
{
    [TestMethod]
    public void NativeVariant_CoversSixtyFourBitLayout()
    {
        Assert.IsTrue(WindowsScreenText.NativeVariantBytes >= 24);
    }
}

using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Injection;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class WindowsTextInjectorTests
{
    [TestMethod]
    [DataRow(0, InjectDeliveryState.NotDispatched)]
    [DataRow(1, InjectDeliveryState.Unknown)]
    [DataRow(2, InjectDeliveryState.Unknown)]
    [DataRow(3, InjectDeliveryState.Unknown)]
    [DataRow(4, InjectDeliveryState.PasteShortcutDispatched)]
    public void PasteResult_RequiresCompleteChord(int events, InjectDeliveryState expected)
    {
        var result = WindowsTextInjector.PasteResult((uint)events);
        Assert.AreEqual(expected, result.Delivery);
        Assert.AreEqual(events == 4, result.IsSuccess);
        Assert.IsTrue(new WindowsTextInjector().RequiresClipboardForDeferredPaste);
    }
}

using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Injection;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class WindowsTextInjectorTests
{
    [TestMethod]
    [DataRow("aba", 1, 1, "a", "aaba")]
    [DataRow("🙂旧文", 2, 3, "新", "🙂新文")]
    [DataRow("aba", 0, 1, "a", null)]
    [DataRow("aba", 1, 4, "x", null)]
    [DataRow("aba", 1, 1, "x\0y", null)]
    public void ExpectedText_RequiresObservableSelectionReplacement(string before, int start, int end, string paste, string? expected)
    {
        Assert.AreEqual(expected, WindowsEditTarget.ExpectedText(before, start, end, paste));
    }

    [TestMethod]
    public void ExpectedText_RejectsOversizeResult()
    {
        var before = new string('x', WindowsEditTarget.MaxChars);
        Assert.IsNull(WindowsEditTarget.ExpectedText(before, 0, 0, "x"));
    }

    [TestMethod]
    public async Task DelayedExactReadbackConfirms()
    {
        var reads = new Queue<string>(["before", "after"]);
        var result = await WindowsTextInjector.VerifyAsync("after", reads.Dequeue, CancellationToken.None);
        Assert.IsTrue(result.IsSuccess);
    }

    [TestMethod]
    public async Task SubstringAloneNeverConfirms()
    {
        int reads = 0;
        var result = await WindowsTextInjector.VerifyAsync("paste", () => { reads++; return "surrounding paste"; }, CancellationToken.None);
        Assert.AreEqual(5, reads);
        Assert.AreEqual(InjectDeliveryState.Unknown, result.Delivery);
        Assert.IsNull(result.Detail);
    }

    [TestMethod]
    public async Task LostTargetEndsVerificationImmediately()
    {
        var reads = new Queue<string?>([null, "after"]);
        var result = await WindowsTextInjector.VerifyAsync("after", reads.Dequeue, CancellationToken.None);
        Assert.AreEqual(InjectDeliveryState.Unknown, result.Delivery);
        Assert.AreEqual(1, reads.Count);
    }
}

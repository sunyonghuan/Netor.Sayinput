using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 骨架冒烟测试：验证全局状态枚举与 03 文档的 12 个状态一一对应。
/// </summary>
[TestClass]
public sealed class AppStateTests
{
    private static readonly string[] ExpectedNames =
    [
        "Bootstrapping",
        "Degraded",
        "Sleeping",
        "Warming",
        "Listening",
        "Transcribing",
        "Polishing",
        "Injecting",
        "Reminding",
        "NagListening",
        "Stopping",
        "Faulted",
    ];

    [TestMethod]
    public void AppState_ShouldHaveExactlyTwelveStates()
    {
        var names = Enum.GetNames<AppState>();
        Assert.AreEqual(12, names.Length, "状态数必须与 03-工作流程设计.md 的 12 个状态一致");
    }

    [TestMethod]
    public void AppState_Names_ShouldMatchContract()
    {
        var names = Enum.GetNames<AppState>();
        CollectionAssert.AreEquivalent(ExpectedNames, names, "状态名必须与 03 文档的 12 个状态一致");
    }
}

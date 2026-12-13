using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 判据是「是否需要进程内推理宿主」的唯一真源，任何一格判错都会让纯线上用户白付一份显存。
/// 真值表见 docs/版本开发/0.2.1/模式与引擎/策划/01-工作模式与推理引擎.md §4.1。
/// </summary>
[TestClass]
public sealed class InferenceTopologyTests
{
    [TestMethod]
    [DataRow(AsrEngineKind.InProcess, true, PolishEngineKind.Local, true)]
    [DataRow(AsrEngineKind.InProcess, false, PolishEngineKind.Online, true)]
    [DataRow(AsrEngineKind.Provider, true, PolishEngineKind.Online, true)]
    [DataRow(AsrEngineKind.Provider, false, PolishEngineKind.Local, true)]
    [DataRow(AsrEngineKind.Provider, false, PolishEngineKind.Online, false)]
    [DataRow(AsrEngineKind.Http, true, PolishEngineKind.Local, true)]
    [DataRow(AsrEngineKind.Http, false, PolishEngineKind.Online, false)]
    public void NeedsInProcessHost_ShouldFollowTruthTable(
        AsrEngineKind asrEngine,
        bool allowLocalFallback,
        PolishEngineKind polishEngine,
        bool expected)
    {
        var asr = new AsrOptions { Engine = asrEngine, AllowLocalFallback = allowLocalFallback };
        var polish = new PolishOptions { Engine = polishEngine };

        Assert.AreEqual(expected, InferenceTopology.NeedsInProcessHost(asr, polish));
    }
}

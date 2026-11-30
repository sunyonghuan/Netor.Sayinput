using System.Text.Json;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

[TestClass]
public sealed class InferenceSettingsDraftTests
{
    [TestMethod]
    public void SwitchingToCpu_RevealsBudgetAndClearsPreviousGpu()
    {
        var options = new AppOptions();
        var draft = SettingsDraft.From(options);
        draft.AsrBackend = ComputeBackend.Cuda;
        draft.AsrDeviceId = "CUDA1";
        var notified = new List<string?>();
        draft.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        draft.AsrBackend = ComputeBackend.Cpu;
        Assert.IsTrue(notified.Contains(nameof(SettingsDraft.IsCpuInference)));
        Assert.IsTrue(draft.IsCpuInference);
        Assert.IsFalse(draft.IsGpuInference);
        Assert.IsTrue(string.IsNullOrEmpty(draft.AsrDeviceId));
        draft.AsrCpuThreads = 1;
        Assert.AreEqual(1, draft.ToOptions(options).Asr.CpuThreads);

        draft.AsrEngine = AsrEngineKind.Http;
        Assert.IsFalse(draft.IsCpuInference);
    }

    [TestMethod]
    public void Cpu_DefaultIsAutomatic_AndExplicitBudgetIsBounded()
    {
        var options = new AppOptions();
        var draft = SettingsDraft.From(options);
        draft.AsrBackend = ComputeBackend.Cpu;
        Assert.IsTrue(draft.IsCpuInference);
        Assert.AreEqual(0, draft.ToOptions(options).Asr.CpuThreads);
        draft.AsrCpuThreads = Environment.ProcessorCount + 5;
        Assert.AreEqual(Environment.ProcessorCount, draft.ToOptions(options).Asr.CpuThreads);
    }

    [TestMethod]
    public void GpuSelection_RoundTripsThroughConfiguration()
    {
        var options = new AppOptions();
        var draft = SettingsDraft.From(options);
        draft.AsrBackend = ComputeBackend.Cuda;
        draft.AsrDeviceId = "CUDA1";
        var json = JsonSerializer.Serialize(draft.ToOptions(options), AppOptionsJsonContext.Default.AppOptions);
        var restored = SettingsDraft.From(JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions)!);
        Assert.AreEqual("CUDA1", restored.AsrDeviceId);
        Assert.IsTrue(restored.IsGpuInference);
        restored.AsrEngine = AsrEngineKind.Http;
        Assert.IsFalse(restored.IsGpuInference);
    }
}

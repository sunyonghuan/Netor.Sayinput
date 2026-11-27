namespace Netor.Sayinput.Domain.Models;

/// <summary>音频采集块。实时线程产生，必须轻量（04 §1.2、02 §6.2）。</summary>
public readonly record struct AudioBlock(
    ReadOnlyMemory<float> Samples,
    int SampleRate,
    DateTimeOffset CapturedAt);

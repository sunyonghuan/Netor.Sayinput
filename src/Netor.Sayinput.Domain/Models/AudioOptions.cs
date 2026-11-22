namespace Netor.Sayinput.Domain.Models;

/// <summary>音频采集与 VAD 配置，对应 07 §2.2 的 audio 对象。</summary>
public sealed record AudioOptions
{
    public string InputDevice { get; init; } = "";
    public int SampleRate { get; init; } = 16000;
    public double VadThreshold { get; init; } = 0.25;
    public double SilenceRms { get; init; } = 0.004;
    public double SilenceSeconds { get; init; } = 0.5;
    public double MinSegmentSeconds { get; init; } = 0.15;
    public double MaxSegmentSeconds { get; init; } = 15.0;
    public double MinSpeechPeak { get; init; } = 0.02;
    public int QueueCapacity { get; init; } = 256;
    public double EchoTailSeconds { get; init; } = 0.4;
}

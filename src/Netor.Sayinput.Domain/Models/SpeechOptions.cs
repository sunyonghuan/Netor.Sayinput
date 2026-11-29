namespace Netor.Sayinput.Domain.Models;

/// <summary>语音播报配置，对应 07 §2.2 的 speech 对象。</summary>
public sealed record SpeechOptions
{
    public bool Enabled { get; init; } = true;
    public string Backend { get; init; } = "Auto";
    public double Rate { get; init; } = 1.0;
    public string? VoiceName { get; init; }
    public string Endpoint { get; init; } = "https://tts.netor.me";
    public string? ApiKey { get; init; }
    public bool PreferOnline { get; init; }
    public int RetryCount { get; init; } = 1;
    public int TimeoutMs { get; init; } = 15000;
    public int CacheSize { get; init; } = 32;
}

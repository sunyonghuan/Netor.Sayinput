namespace Netor.Sayinput.Domain.Models;

/// <summary>热词偏置配置，对应 07 §2.2 的 hotwords 对象。</summary>
public sealed record HotwordOptions
{
    public string StaticFile { get; init; } = "terms.txt";
    public bool ScreenEnabled { get; init; } = true;
    public bool HistoryEnabled { get; init; } = true;
    public int BiasMaxTerms { get; init; } = 150;
    public int ScreenMaxTerms { get; init; } = 20;
    public int StaticMaxTerms { get; init; } = 15;
    public int ScreenScanIntervalSeconds { get; init; } = 10;
    public int ScreenGrabNodeCap { get; init; } = 3000;
    public int ScreenMaxInputChars { get; init; } = 500;
    public double CommandBiasMaxSeconds { get; init; } = 1.2;
}

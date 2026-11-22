namespace Netor.Sayinput.Domain.Models;

/// <summary>按住说话（PTT）配置，对应 07 §2.2 的 ptt 对象。</summary>
public sealed record PttOptions
{
    public IReadOnlyList<string> Keys { get; init; } = ["left windows", "left alt"];
    public bool SuppressWindowsKey { get; init; }
    public int PrerollMs { get; init; } = 300;
    public int ReleaseGraceMs { get; init; } = 150;
    public double MinSeconds { get; init; } = 0.35;
    public double MinVoicedSeconds { get; init; } = 0.18;
    public double MinRms { get; init; } = 0.01;
    public double MaxTalkSeconds { get; init; } = 120;

    /// <summary>true = 模型常驻，空闲不卸载。</summary>
    public bool KeepModel { get; init; } = true;

    /// <summary>KeepModel=false 时生效；0 或非法值回退 SleepAfterSeconds。</summary>
    public double IdleUnloadSeconds { get; init; }

    /// <summary>true = 采集流常驻，按下零延迟。</summary>
    public bool KeepStream { get; init; } = true;

    public bool AutoEnter { get; init; } = true;
}

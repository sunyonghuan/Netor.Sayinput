namespace Netor.Sayinput.Domain.Models;

/// <summary>回填输出配置，对应 07 §2.2 的 output 对象。</summary>
public sealed record OutputOptions
{
    public bool Paste { get; init; } = true;
    public bool RestoreClipboardAfterSuccessfulInjection { get; init; } = true;
    public bool AutoEnter { get; init; }
    public string TargetWindowTitle { get; init; } = "";
    public string TargetInputName { get; init; } = "";
    public bool Simplified { get; init; } = true;
}

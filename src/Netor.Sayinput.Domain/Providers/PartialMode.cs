namespace Netor.Sayinput.Domain.Providers;

/// <summary><c>capabilities.partial</c> 的三种取值（03 §5.5、05 §4）。未知取值降级为 <see cref="None"/>。</summary>
public enum PartialMode
{
    /// <summary>不发 Partial 帧，只等 Final。</summary>
    None = 0,

    /// <summary>每帧 <c>text</c> 是该段到目前为止的完整快照，禁止拼接。</summary>
    Snapshot = 1,

    /// <summary>每帧 <c>text</c> 是增量片段，须按 <c>seq</c> 顺序累加。</summary>
    Delta = 2,
}

/// <summary><c>partial</c> 字面量与枚举互转。</summary>
public static class PartialModes
{
    public static PartialMode Parse(string? value) => value switch
    {
        "snapshot" => PartialMode.Snapshot,
        "delta" => PartialMode.Delta,
        "none" => PartialMode.None,
        _ => PartialMode.None,
    };

    public static string ToName(PartialMode mode) => mode switch
    {
        PartialMode.Snapshot => "snapshot",
        PartialMode.Delta => "delta",
        _ => "none",
    };
}

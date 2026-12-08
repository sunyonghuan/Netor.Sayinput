namespace Netor.Sayinput.Domain.Providers;

/// <summary>供应商能力槽位（05 §3.1）。首版启用 <see cref="Asr"/> 与 <see cref="Realtime"/> 两槽位。</summary>
public enum ProviderSlot
{
    /// <summary>未知或未声明，注册时忽略。</summary>
    Unknown = 0,

    /// <summary>语音识别。</summary>
    Asr = 1,

    /// <summary>实时双工对话（realtime 双工协议 v1）。</summary>
    Realtime = 2,
}

/// <summary>槽位字符串与枚举的互转，取值只认契约里写明的字面量。</summary>
public static class ProviderSlotNames
{
    public const string Asr = "asr";

    public const string Realtime = "realtime";

    /// <summary>把 manifest 的 <c>slot</c> 字面量转成枚举；未知值返回 <see cref="ProviderSlot.Unknown"/>。</summary>
    public static ProviderSlot Parse(string? value) => value switch
    {
        Asr => ProviderSlot.Asr,
        Realtime => ProviderSlot.Realtime,
        _ => ProviderSlot.Unknown,
    };

    /// <summary>把枚举转回 manifest 字面量，未知槽位返回空串。</summary>
    public static string ToName(ProviderSlot slot) => slot switch
    {
        ProviderSlot.Asr => Asr,
        ProviderSlot.Realtime => Realtime,
        _ => string.Empty,
    };
}

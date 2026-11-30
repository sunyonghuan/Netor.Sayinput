namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>speech.backend 的取值。无法识别时按 Auto。</summary>
internal enum SpeechBackendKind
{
    /// <summary>自建服务端优先，失败后依次尝试在线直连与本地平台语音。</summary>
    Auto,

    /// <summary>自建服务端优先，失败后依次尝试在线直连与跨平台本地命令。</summary>
    CrossPlatform,

    /// <summary>只用系统语音，不调用任何网络服务。</summary>
    WindowsSapi,

    /// <summary>只用在线直连，失败后交给本地平台语音。</summary>
    Edge,
}

internal static class SpeechBackend
{
    /// <summary>把配置值转成后端类型。空值与无法识别的值都按 Auto。</summary>
    public static SpeechBackendKind Parse(string? value)
    {
        if (string.Equals(value, "CrossPlatform", StringComparison.OrdinalIgnoreCase))
            return SpeechBackendKind.CrossPlatform;
        if (string.Equals(value, "WindowsSapi", StringComparison.OrdinalIgnoreCase))
            return SpeechBackendKind.WindowsSapi;
        if (string.Equals(value, "Edge", StringComparison.OrdinalIgnoreCase))
            return SpeechBackendKind.Edge;
        return SpeechBackendKind.Auto;
    }

    /// <summary>设置页下拉用的显示名，与 <see cref="Parse"/> 接受的取值一一对应。</summary>
    public static IReadOnlyList<string> Choices { get; } = ["Auto", "CrossPlatform", "Edge", "WindowsSapi"];
}

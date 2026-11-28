namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>speech.backend 的取值。无法识别时按 Auto。</summary>
internal enum SpeechBackendKind
{
    Auto,
    CrossPlatform,
    WindowsSapi,
}

internal static class SpeechBackend
{
    public static SpeechBackendKind Parse(string? value)
    {
        if (string.Equals(value, "CrossPlatform", StringComparison.OrdinalIgnoreCase))
            return SpeechBackendKind.CrossPlatform;
        if (string.Equals(value, "WindowsSapi", StringComparison.OrdinalIgnoreCase))
            return SpeechBackendKind.WindowsSapi;
        return SpeechBackendKind.Auto;
    }
}

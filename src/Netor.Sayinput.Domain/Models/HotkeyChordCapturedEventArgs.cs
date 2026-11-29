namespace Netor.Sayinput.Domain.Models;

/// <summary>设置页录到的一组按键。名字已经收成和配置相同的写法。</summary>
public sealed class HotkeyChordCapturedEventArgs(IReadOnlyList<string> keys) : EventArgs
{
    public IReadOnlyList<string> Keys { get; } = keys;
}

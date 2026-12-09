using Netor.Sayinput.Desktop.Mvvm;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置草稿的助理模式部分（9b 第 1 批）。单独成文件是因为 <c>SettingsDraft.cs</c> 已接近 400 行上限。
/// </summary>
public sealed partial class SettingsDraft
{
    private bool _assistantEnabled;
    private int _assistantHangUpTimeoutMs = 6000;
    private bool _assistantAllowDictationFallback = true;

    /// <summary>
    /// 是否启用助理模式。默认关闭。
    /// <para>对应 JSON 键：<c>assistant.enabled</c>。</para>
    /// </summary>
    public bool AssistantEnabled
    {
        get => _assistantEnabled;
        set => SetField(ref _assistantEnabled, value);
    }

    /// <summary>
    /// 助理挂断收尾等待超时（毫秒）。默认 6000。
    /// <para>
    /// 对应 JSON 键：<c>assistant.hangUpTimeoutMs</c>。
    /// 写回配置时经 <see cref="ClampHangUpTimeoutMs"/> 限制在 1000–60000（契约 U5 建议区间）。
    /// </para>
    /// </summary>
    public int AssistantHangUpTimeoutMs
    {
        get => _assistantHangUpTimeoutMs;
        set => SetField(ref _assistantHangUpTimeoutMs, value);
    }

    /// <summary>
    /// 助理模式不可用时是否回落到普通听写。默认开启。
    /// <para>对应 JSON 键：<c>assistant.allowDictationFallback</c>。</para>
    /// </summary>
    public bool AssistantAllowDictationFallback
    {
        get => _assistantAllowDictationFallback;
        set => SetField(ref _assistantAllowDictationFallback, value);
    }

    /// <summary>
    /// 把挂断收尾超时限制在 1000–60000 毫秒：小于 1000 取 1000，大于 60000 取 60000，其余原样返回。
    /// </summary>
    /// <param name="value">待限制的挂断收尾超时值（毫秒）。</param>
    /// <returns>限制后的挂断收尾超时值（毫秒）。</returns>
    internal static int ClampHangUpTimeoutMs(int value) => value < 1000 ? 1000 : (value > 60000 ? 60000 : value);
}

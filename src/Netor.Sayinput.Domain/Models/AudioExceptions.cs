namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 系统里没有可用的输入设备，或指定的设备已失效（FR-AUDIO-07）。
/// 与「设备存在但打开失败」区分开，好让上层提示准确：前者要用户插麦克风或改设备，后者多是独占冲突。
/// </summary>
public sealed class AudioDeviceUnavailableException : Exception
{
    public AudioDeviceUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>inner 可为 null：某些路径只拿到 HRESULT 而没有可用异常对象。</summary>
    public AudioDeviceUnavailableException(string message, Exception? inner)
        : base(message, inner)
    {
    }
}

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 用户语音活动信号源：检测到用户正在说话时触发 <see cref="SpeechDetected"/>。语义抽象，不绑定具体 VAD 实现。
/// <para>回调可能来自音频采集线程或后台检测线程：订阅方不得在回调中阻塞；触发方必须非阻塞、不向采集链路抛异常。</para>
/// </summary>
public interface IUserSpeechActivity
{
    /// <summary>检测到用户语音活动；同一句话内可多次触发，订阅方应按「活动」而非「句子」理解。</summary>
    event Action? SpeechDetected;
}

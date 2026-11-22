using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Models;

/// <summary>输入模式。互斥，切换需重启生效（04 §6）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InputMode>))]
public enum InputMode
{
    /// <summary>按住说话（PTT）。</summary>
    PushToTalk = 0,

    /// <summary>语音唤醒。</summary>
    VoiceWake = 1,
}

using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 创建切句器。模型文件存在时加载 Silero；文件不存在才降级 RMS。
/// 加载失败抛出，避免把未加载的模型当成 RMS。
/// </summary>
internal static class SpeechSegmenterFactory
{
    internal static ISpeechSegmenter Create(
        AudioOptions audio,
        PttOptions ptt,
        string? sileroModelPath,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(ptt);
        ArgumentNullException.ThrowIfNull(logger);

        if (!string.IsNullOrWhiteSpace(sileroModelPath) && File.Exists(sileroModelPath))
        {
            var activity = SileroVoiceActivity.Create(
                sileroModelPath,
                (float)audio.VadThreshold,
                audio.SampleRate);
            logger.LogInformation("Silero VAD 已创建。");
            return new SpeechSegmenter(audio, ptt, activity);
        }

        logger.LogWarning(
            "Silero VAD 模型缺失，切句降级为 RMS。静音为块 RMS 低于 {SilenceRms}。",
            audio.SilenceRms);
        return new SpeechSegmenter(audio, ptt, new RmsVoiceActivity(audio.SilenceRms));
    }
}

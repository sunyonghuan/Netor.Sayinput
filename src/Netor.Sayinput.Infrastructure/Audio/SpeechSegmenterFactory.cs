using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 创建切句器。只在创建时看一次模型路径，不读取文件内容。
/// 文件存在时不加载 Silero，也不改走 RMS。文件缺失时记一条降级警告。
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
            throw new InvalidOperationException(
                "Silero VAD 模型文件存在，但 v5 适配尚未接入。不能把它当成已加载，也不能改走 RMS。");
        }

        logger.LogWarning(
            "Silero VAD 模型缺失，切句降级为 RMS。静音为块 RMS 低于 {SilenceRms}。",
            audio.SilenceRms);
        return new SpeechSegmenter(audio, ptt, new RmsVoiceActivity(audio.SilenceRms));
    }
}

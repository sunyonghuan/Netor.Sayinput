using System.Runtime.CompilerServices;

// 单元测试需要访问 internal 纯逻辑类型；仅对本测试程序集开放，不放宽其他可见性。
[assembly: InternalsVisibleTo("Netor.Sayinput.Providers.QwenRealtime.Tests")]

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 播放容量规划（10-G3 §3.2）。纯逻辑，不接触设备与互操作：源音频固定为 24kHz 单声道 S16LE
/// （每帧 2 字节），设备侧按自身每帧字节与采样率换算，用于「按设备剩余可用帧切片提交」
/// 与「GetBuffer 帧数折算」两处规划。中间运算统一使用 <see cref="long"/>，避免 int 溢出。
/// </summary>
internal static class PlaybackPlan
{
    /// <summary>源侧每帧字节数：24kHz 单声道 S16LE 为 1 声道 × 2 字节。</summary>
    private const int SourceFrameBytes = 2;

    /// <summary>源侧采样率：固定 24000 Hz。</summary>
    private const int SourceRate = 24000;

    /// <summary>
    /// 按设备剩余可用帧规划本次应提交的源字节数：把设备剩余帧按采样率折算成源帧容量，
    /// 与输入可用源帧数取较小值后折回字节数（天然向下取偶，保证整帧 S16LE）。
    /// 用于「整批下行音频远大于设备缓冲」时不再整批丢弃。
    /// </summary>
    /// <param name="inputBytes">待提交的源 PCM 字节数（24kHz 单声道 S16LE）；&lt;= 0 视为非法。</param>
    /// <param name="remainingFrames">设备剩余可用帧数（<c>capacity - padding</c>）；&lt;= 0 视为非法。</param>
    /// <param name="frameBytes">设备每帧字节数（bytesPerSample × channels），仅用于入参合法性校验；&lt;= 0 视为非法。</param>
    /// <param name="rate">设备采样率（Hz），用于把设备帧容量折算为 24kHz 源帧；&lt;= 0 视为非法。</param>
    /// <returns>
    /// 本次可提交的源字节数：<c>min(inputBytes / 2, remainingFrames * 24000 / rate) * 2</c>；
    /// 任一入参非正时为 0，且结果恒为不小于 0、不超过 <paramref name="inputBytes"/> 的偶数字节数。
    /// </returns>
    public static int PlanSlice(int inputBytes, int remainingFrames, int frameBytes, int rate)
    {
        if (inputBytes <= 0 || remainingFrames <= 0 || frameBytes <= 0 || rate <= 0)
        {
            return 0;
        }

        // 设备剩余帧 → 源帧容量（向下取整）：剩余帧 × 源采样率 / 设备采样率。
        var capacitySourceFrames = (long)remainingFrames * SourceRate / rate;
        var availableSourceFrames = inputBytes / SourceFrameBytes;
        var takeSourceFrames = Math.Min(availableSourceFrames, capacitySourceFrames);
        if (takeSourceFrames <= 0)
        {
            return 0;
        }

        var bytes = takeSourceFrames * SourceFrameBytes;
        if (bytes > inputBytes)
        {
            bytes = inputBytes;
        }

        return (int)bytes;
    }

    /// <summary>设备缓冲写满时的最长等待上限（ms）：超过后放弃本块剩余部分，避免无限阻塞消费线程。</summary>
    public const int BufferStarvationTimeoutMs = 500;

    /// <summary>设备缓冲写满时的重试间隔（ms）：5ms 量级，兼顾响应速度与 CPU 占用。</summary>
    public const int BufferStarvationRetryDelayMs = 5;

    /// <summary>
    /// 判定设备缓冲写满时是否还应继续等待：累计等待未超 <see cref="BufferStarvationTimeoutMs"/> 即继续，
    /// 达到上限则放弃本块剩余部分（有界阻塞，不会无限等待）。
    /// </summary>
    /// <param name="waitedMs">本次 Play 内缓冲不足的累计等待毫秒数（首次等待前传 0）。</param>
    /// <returns>true 表示仍可等待后重试写入；false 表示已达超时上限，应放弃剩余部分。</returns>
    public static bool ShouldWaitForBufferSpace(long waitedMs)
        => waitedMs < BufferStarvationTimeoutMs;

    /// <summary>把源字节数折算为设备帧数，用于 IAudioRenderClient.GetBuffer 的请求帧数。</summary>
    /// <param name="sourceBytes">待提交的源 PCM 字节数（24kHz 单声道 S16LE）；&lt;= 0 视为非法。</param>
    /// <param name="rate">设备采样率（Hz）；&lt;= 0 视为非法。</param>
    /// <returns>设备帧数：sourceBytes / 2 * rate / 24000 向下取整；任一入参非正时为 0。</returns>
    public static int ToDeviceFrames(int sourceBytes, int rate)
    {
        if (sourceBytes <= 0 || rate <= 0)
        {
            return 0;
        }

        var frames = (long)sourceBytes / SourceFrameBytes * rate / SourceRate;
        return frames > int.MaxValue ? int.MaxValue : (int)frames;
    }
}

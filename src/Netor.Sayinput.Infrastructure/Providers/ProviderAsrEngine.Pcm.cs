using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// <see cref="ProviderAsrEngine"/> 的上行编码：float32 -1..1 → 16 kHz / mono / s16le，
/// 以及偏置文本的热词拆分。
/// <para>
/// 与预览、回落均无关，单独放一处好按帧长核对（1280 字节 = 40 ms）；
/// 留在主文件里会让它越过 400 行上限（AT-07）。
/// </para>
/// </summary>
public sealed partial class ProviderAsrEngine
{
    /// <summary>
    /// float32 -1..1 → 16 kHz / mono / s16le，固定 1280 字节一帧（40 ms）。
    /// 末帧不足补零到整帧，保证子进程按固定帧长解析。
    /// </summary>
    internal static async IAsyncEnumerable<ReadOnlyMemory<byte>> ToPcm16Chunks(
        ReadOnlyMemory<float> samples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (samples.Length == 0)
        {
            yield break;
        }

        var index = 0;

        while (index < samples.Length)
        {
            ct.ThrowIfCancellationRequested();

            var take = Math.Min(samples.Length - index, SamplesPerChunk);
            var chunk = new byte[SpeechFrameType.AudioChunkBytes];
            WriteChunk(samples.Span.Slice(index, take), chunk);

            index += take;
            yield return chunk;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>偏置文本按行拆成热词候选；剔除空行与重复项。</summary>
    private static IReadOnlyList<string>? SplitHotwords(string? biasContext)
    {
        if (string.IsNullOrWhiteSpace(biasContext))
        {
            return null;
        }

        var words = biasContext
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return words.Length == 0 ? null : words;
    }

    /// <summary>
    /// float32 -1..1 → s16le 写入固定长度缓冲，不足部分清零。
    /// 流式会话按 640 样本一帧调用它，整段转写按 1280 字节一块调用，编码规则只此一处。
    /// </summary>
    internal static void WriteChunk(ReadOnlySpan<float> source, byte[] destination)
    {
        var target = MemoryMarshal.Cast<byte, short>(destination.AsSpan());
        target.Clear();

        for (var i = 0; i < source.Length; i++)
        {
            var value = Math.Clamp(source[i], -1f, 1f);
            target[i] = (short)(value * short.MaxValue);
        }
    }
}

using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Speech;

/// <summary>
/// 设置页试听（FR-TTS-03 的可验证入口）。与队列播报分开实现，原因有三：
/// 1. 语速与音色来自未保存草稿，不能进缓存，否则会挤掉「我来了」这类真正的预加载提示音；
/// 2. 试听是用户主动点按，不进入回声抑制，否则点一次会静默麦克风一段时间；
/// 3. 试听要能被打断后立刻重试，排队会让人以为按钮没反应。
/// 播放设备只有一套，所以试听会打断正在播的提示音；队列里剩下的条目在试听结束后继续。
/// </summary>
public sealed partial class SpeechService
{
    /// <summary>
    /// 试听。同一时刻只允许一条：后一次调用会先打断前一次。
    /// 语速、音色为空时回落到已保存配置，便于只改一个字段也能试听。
    /// 返回 false 表示没有出声，由界面如实提示。
    /// </summary>
    public async Task<bool> PreviewAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return false;

        // 试听也要尊重已保存的播报开关：关掉播报后点试听不该出声。
        if (Volatile.Read(ref _disposed) == 1 || !IsEnabled)
        {
            _logger?.LogInformation("[Speech] 试听被跳过：播报未启用。");
            return false;
        }

        var speech = _settings.Current.Speech;
        var merged = new SynthesisOptions(
            PreferOnline: options.PreferOnline || speech.PreferOnline,
            VoiceName: string.IsNullOrWhiteSpace(options.VoiceName) ? speech.VoiceName : options.VoiceName,
            Rate: options.Rate > 0 ? options.Rate : speech.Rate,
            // 草稿参数不写缓存，避免污染预加载的提示音。
            Cache: false);

        PreviewStop();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        lock (_gate)
        {
            _preview = linked;
        }

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var audio = await _synthesizer
                .SynthesizeAsync(trimmed, merged, linked.Token)
                .ConfigureAwait(false);
            sw.Stop();

            if (audio is null)
            {
                _logger?.LogWarning(
                    "[Speech] 试听合成失败（后端 {Backend}，{Elapsed}ms）：'{Text}'",
                    _synthesizer.ActiveBackend, sw.ElapsedMilliseconds, trimmed);
                return false;
            }

            if (audio.Format != AudioFormat.WavPcm16)
            {
                _logger?.LogWarning("[Speech] 试听音频格式 {Format} 不可播放：'{Text}'", audio.Format, trimmed);
                return false;
            }

            linked.Token.ThrowIfCancellationRequested();
            _logger?.LogInformation(
                "[Speech] 试听开始：'{Text}'，语速 {Rate}，后端 {Backend}，{Bytes} 字节",
                trimmed, merged.Rate, _synthesizer.ActiveBackend, audio.Data.Length);
            await _player.PlayAsync(audio, linked.Token).ConfigureAwait(false);
            _logger?.LogInformation("[Speech] 试听结束：'{Text}'", trimmed);
            return true;
        }
        catch (OperationCanceledException)
        {
            // 用户连点或页面切走，属正常路径，不算失败。
            return false;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[Speech] 试听失败：'{Text}'", trimmed);
            return false;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_preview, linked))
                    _preview = null;
            }
        }
    }

    /// <summary>
    /// 停掉正在播放的试听。只取消试听自己的令牌，不碰队列，
    /// 也不调 <see cref="IAudioPlayer.StopAll"/>——那会连正在播的提示音一起掐断。
    /// </summary>
    private void PreviewStop()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            previous = _preview;
            _preview = null;
        }

        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

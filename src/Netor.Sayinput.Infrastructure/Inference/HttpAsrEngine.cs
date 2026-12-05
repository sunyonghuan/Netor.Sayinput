using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>HTTP 降级转写（04 §4.2）。与整理引擎共用一个会话，保证单槽。</summary>
public sealed class HttpAsrEngine : IAsrEngine
{
    private readonly LlamaHttpSession _session;
    private readonly AsrOptions _asr;

    internal HttpAsrEngine(LlamaHttpSession session, AsrOptions asr)
    {
        _session = session;
        _asr = asr;
    }

    public EngineState State => _session.State;

    public Task WarmupAsync(CancellationToken ct) => _session.LoadAsync(ct);

    public Task UnloadAsync(CancellationToken ct) => _session.UnloadAsync(ct);

    public async Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<float> samples,
        string biasContext,
        CancellationToken ct)
    {
        if (samples.Length == 0)
        {
            throw new AsrInferenceException("没有可转写的音频。");
        }

        var language = string.IsNullOrWhiteSpace(_asr.Language) ? "Chinese" : _asr.Language.Trim();
        var wav = Pcm16Wav.Encode(samples, sampleRate: 16000);
        var json = LlamaChatJson.WriteTranscribe(
            biasContext ?? string.Empty,
            Convert.ToBase64String(wav),
            language,
            _session.Loras.AllZero());
        var completed = await _session.CompleteAsync(json, ct).ConfigureAwait(false);
        var text = AsrPrefill.Strip(completed.Text, language).Trim();
        if (text.Length == 0)
        {
            throw new AsrEmptyResultException(samples.Length / 16000d);
        }

        return new TranscriptionResult
        {
            Text = text,
            Confidence = completed.Confidence,
            ElapsedMs = completed.ElapsedMs,
        };
    }

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}

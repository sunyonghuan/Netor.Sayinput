using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Speech;

public sealed partial class SpeechService
{
    private async Task PlayOneAsync(Utterance item)
    {
        try
        {
            if (item.IsCancelled || !IsEnabled)
                return;

            var generation = Volatile.Read(ref _generation);
            var audio = await GetAudioAsync(item, generation).ConfigureAwait(false);
            if (audio is null)
            {
                _logger?.LogWarning("[Speech] No audio available: '{Text}'", item.Text);
                return;
            }

            if (audio.Format != AudioFormat.WavPcm16)
            {
                _logger?.LogWarning("[Speech] Unsupported audio format {Format}: '{Text}'", audio.Format, item.Text);
                return;
            }

            if (item.IsCancelled || !IsEnabled)
                return;
            if (generation != Volatile.Read(ref _generation))
                return;

            using var play = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, item.Token);
            if (!TryAttach(play, generation))
                return;

            var began = false;
            var natural = false;
            try
            {
                _echo.BeginPlayback();
                began = true;
                _logger?.LogDebug("[Speech] Playback started: '{Text}', {Bytes} bytes", item.Text, audio.Data.Length);
                await _player.PlayAsync(audio, play.Token).ConfigureAwait(false);
                natural = generation == Volatile.Read(ref _generation)
                    && !item.IsCancelled
                    && !play.IsCancellationRequested;
                _logger?.LogInformation("[Speech] Playback ended: '{Text}', natural={Natural}", item.Text, natural);
            }
            catch (OperationCanceledException)
            {
                natural = false;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "[Speech] Playback failed: '{Text}'", item.Text);
                natural = false;
            }
            finally
            {
                Detach(play);
                if (began && natural)
                    _echo.EndPlayback(_clock.GetUtcNow());
                else if (began && generation == Volatile.Read(ref _generation))
                    _echo.CancelPlayback();
            }
        }
        finally
        {
            item.Finish();
        }
    }

    private async Task<SynthesizedAudio?> GetAudioAsync(Utterance item, int generation)
    {
        var speech = _settings.Current.Speech;
        var rate = speech.Rate > 0 ? speech.Rate : 1;
        var voice = string.IsNullOrWhiteSpace(speech.VoiceName) ? null : speech.VoiceName;
        var key = CacheKey(item.Text, rate, voice);
        if (_cache.TryGet(key, out var cached))
        {
            _logger?.LogInformation("[Speech] Memory cache hit: '{Text}'", item.Text);
            return cached;
        }

        using var synth = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, item.Token);
        if (!TryAttach(synth, generation))
            return null;

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var audio = await _synthesizer.SynthesizeAsync(
                item.Text,
                new SynthesisOptions(VoiceName: voice, Rate: rate),
                synth.Token).ConfigureAwait(false);
            sw.Stop();
            if (audio is not null)
            {
                _logger?.LogInformation(
                    "[Speech] Synthesis succeeded: '{Text}', backend {Backend}, {Bytes} bytes, {Elapsed}ms",
                    item.Text, _synthesizer.ActiveBackend, audio.Data.Length, sw.ElapsedMilliseconds);
                if (generation == Volatile.Read(ref _generation) && !item.IsCancelled)
                    _cache.Store(key, audio);
            }
            else
            {
                _logger?.LogWarning(
                    "[Speech] Synthesis returned no audio: '{Text}', backend {Backend}, {Elapsed}ms",
                    item.Text, _synthesizer.ActiveBackend, sw.ElapsedMilliseconds);
            }

            return audio;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[Speech] Synthesis failed: '{Text}'", item.Text);
            return null;
        }
        finally
        {
            Detach(synth);
        }
    }
}

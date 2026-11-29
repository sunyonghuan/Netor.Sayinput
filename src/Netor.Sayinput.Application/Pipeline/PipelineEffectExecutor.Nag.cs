using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

public sealed partial class PipelineEffectExecutor
{
    private async Task HandleNagTranscriptAsync(TranscriptionOutcome outcome, CancellationToken ct)
    {
        if (outcome is not TranscriptionOutcome.Success success)
        {
            Post(new NagUtteranceEvent());
            return;
        }

        switch (NagPhraseBook.Classify(success.Result.Text, _options.Commands))
        {
            case NagUtteranceKind.Acknowledge:
                await _nag.AcknowledgeAsync(ct).ConfigureAwait(false);
                Post(new NagUtteranceEvent());
                Post(new NagAcknowledgedEvent());
                return;
            case NagUtteranceKind.Sleep:
                _nag.StopWithoutAck(postFinished: false);
                Post(new NagUtteranceEvent());
                Post(new NagFinishedEvent(_machine.WokenByNag));
                return;
            case NagUtteranceKind.Quit:
                _nag.StopWithoutAck(postFinished: false);
                Post(new QuitRequestedEvent(true));
                return;
            default:
                Post(new NagUtteranceEvent());
                return;
        }
    }

    private async Task EnsureNagCaptureAsync(CancellationToken ct)
    {
        if (_capture.PttGate)
        {
            return;
        }

        if (!_capture.IsRunning)
        {
            await StartCaptureAsync(ct).ConfigureAwait(false);
        }

        await OpenGateAsync(true, ct).ConfigureAwait(false);
    }

    private void ReleaseNagCapture(TransitionResult result)
    {
        if (result.Effects.Any(effect => effect is StandbyAudioEffect or UnloadModelEffect))
        {
            return;
        }

        _capture.PttGate = false;
        _capture.KeywordSpottingEnabled = _options.InputMode == InputMode.VoiceWake;
    }
}

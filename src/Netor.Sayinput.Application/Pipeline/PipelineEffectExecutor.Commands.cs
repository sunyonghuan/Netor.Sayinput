using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>
/// 命令词派发（04 §5.2）。与整段转写、流式终稿共用同一个入口：
/// 两边的文本只要被判成命令词，就都从这里派发动作，不各写一份 switch。
/// </summary>
public sealed partial class PipelineEffectExecutor
{
    // internal 而非 private：命令词派发是唯一入口，测试要直接驱动单个命令分支（不驱动整段转写）。
    internal async Task DispatchCommandAsync(VoiceCommand command, CancellationToken ct)
    {
        switch (command)
        {
            case VoiceCommand.Send:
                Post(new SendRequestedEvent(_options.Output.AutoEnter, SendSource.VoiceCommand, Guid.NewGuid().ToString("N")));
                break;
            case VoiceCommand.ConfirmDialog:
                await _injector.ClickPermissionButtonAsync(null, ct).ConfigureAwait(false);
                break;
            case VoiceCommand.Polish:
                Post(new SendRequestedEvent(false, SendSource.VoiceCommand, Guid.NewGuid().ToString("N")));
                break;
            case VoiceCommand.Sleep:
                Post(new IdleTimeoutEvent("命令词"));
                break;
            case VoiceCommand.CancelSession:
                Post(new SessionCancelledEvent("命令词"));
                break;
            case VoiceCommand.Quit:
                Post(new QuitRequestedEvent(true));
                break;
            case VoiceCommand.ToDictation:
                Post(new ExitToDictationEvent());
                break;
            case VoiceCommand.ToAssistant:
                // 助理可用才投事件；不可用时既不能假装进了助理，也不能把这句话写进缓冲。
                if (_assistant is { IsEnabled: true })
                {
                    Post(new AssistantModeRequestedEvent());
                }
                else
                {
                    _speech.Enqueue(AssistantUnavailableCue, CuePriority.Normal);
                }
                break;
            case VoiceCommand.Undo:
                await UndoAsync(ct).ConfigureAwait(false);
                break;
            case VoiceCommand.Backspace:
                _buffer.DeleteLastCharacter();
                break;
            case VoiceCommand.Clear:
                _buffer.Clear();
                break;
        }
    }

    private async Task UndoAsync(CancellationToken ct)
    {
        var undone = _buffer.Undo();
        if (undone is null || undone.CharacterCount <= 0)
        {
            return;
        }

        await _injector.SendBackspaceAsync(undone.CharacterCount, ct).ConfigureAwait(false);
    }
}

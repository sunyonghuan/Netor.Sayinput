using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Services;

public sealed partial class AssistantSessionOrchestrator
{
    // 与释放副作用串行，避免建连成功与首批事件触发的停采相互覆盖。
    internal async Task<bool> TryAttachInputAsync(
        IRealtimeConversationSession session, Func<Task> attach, Func<Task> resetCapture)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session is not { } binding || !ReferenceEquals(binding.Instance, session) ||
                _machine.Current is not (AssistantCallState.Active or AssistantCallState.Interrupting))
            {
                return false;
            }

            binding.ResetCapture = resetCapture;
            await attach().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopInputUnderGate(SessionBinding binding)
    {
        // 先封住宿主，泵里已取出的旧帧也不能在工具结果之后送出。
        try
        {
            _stopInput?.Invoke(binding.Instance);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] Stop input failed: {SessionId}", binding.Id);
        }

        // 关采集开关和摘泵均在首个 await 之前完成。审批不能等发送循环、工具回送或 Closed。
        _ = ResetCaptureUnderGateAsync(binding);
    }

    private Task ResetCaptureUnderGateAsync(SessionBinding binding)
        => binding.CaptureResetTask ??= ResetCaptureAsync(binding);

    private async Task ResetCaptureAsync(SessionBinding binding)
    {
        if (binding.ResetCapture is not { } reset)
        {
            return;
        }

        try
        {
            await reset().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] Capture reset failed: {SessionId}", binding.Id);
        }
    }

    // 唤醒入口的建连/绑定失败可能迟于上一代的 Closed，不能无条件停止当前会话。
    internal async Task StopIfCurrentAsync(IRealtimeConversationSession? expected)
    {
        var binding = Volatile.Read(ref _session);
        if (binding is null || (expected is not null && !ReferenceEquals(binding.Instance, expected)))
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopBoundSessionAsync(binding).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // 调用方持有 _gate；排队期间原绑定可能已被释放或替换。
    private async Task StopBoundSessionAsync(SessionBinding binding)
    {
        if (!ReferenceEquals(binding, _session))
        {
            return;
        }

        // 这两态不接受直接关闭。先执行挂断副作用，再由 CallClosed 统一回 Idle 并释放。
        if (_machine.Current is AssistantCallState.Connecting or AssistantCallState.Interrupting)
        {
            await TransitionUnderGateAsync(new HangUpRequested(binding.Id)).ConfigureAwait(false);
        }

        await TransitionUnderGateAsync(new CallClosed(binding.Id)).ConfigureAwait(false);
    }
}

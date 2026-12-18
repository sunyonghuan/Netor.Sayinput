namespace Netor.Sayinput.Infrastructure.Realtime;

public sealed partial class RealtimeProviderProcessHost
{
    private volatile bool _toolResultsRevoked;

    internal void RevokeOutbound(bool audio, bool toolResults)
    {
        if (!audio && !toolResults) return;

        lock (_eventGate)
        {
            if (IsStarted)
            {
                // 仅显式 StopInput 需要排 0x12；撤回本身不与挂断争用控制槽。
                if (audio) StopAudioUnderGate();
                if (toolResults && !_toolResultsRevoked) RevokeToolResultsUnderGate();
            }
        }

        // 出锁即返回：不等待写锁、流、替代委托或写泵（AU1-A3 裁决）。
        // 已在锁内完成交接标记的整帧不截断、不重发，按「已发送」计；
        // 未交接的帧因权限已封而一律不写。写泵真实完成见 WritePumpCompletion。
    }

    private void StopAudioUnderGate()
    {
        if (_inputPhase == InputPhase.Stopped) return;

        int dropped = _inputPhase == InputPhase.AwaitingWrite ? 1 : 0;
        _inputPhase = InputPhase.Stopped;
        audioQueue.Writer.TryComplete();
        lock (pcmBufferLock)
        {
            // 封队之后等最后一次转换结清，残余不补发、不计为整帧。
            pcmBufferLength = 0;
            Array.Clear(pcmBuffer);
        }

        while (audioQueue.Reader.TryRead(out _))
        {
            dropped++;
        }

        Interlocked.Add(ref droppedInput, dropped);
    }

    private void RevokeToolResultsUnderGate()
    {
        _toolResultsRevoked = true;
        // 直接摘除失效节点，不抢写泵的出队权，也不重排任何存活控制帧。
        var node = _controlQueue.First;
        while (node is not null)
        {
            var current = node;
            node = node.Next;
            if (current.Value.Bytes[0] != RealtimeFrameType.ToolResult) continue;
            _controlQueue.Remove(current);
            current.Value.Completion.TrySetResult(false);
        }
    }

    // 持有 stdinWriteLock 时调用。锁内只做末次核权与交接标记；交接一经完成即为「已发送」，
    // 撤回不得截断或重发。调用流或替代委托一律在离开 _eventGate 之后进行。
    private bool TryBeginOutboundWrite(byte type)
    {
        lock (_eventGate)
        {
            if (type == RealtimeFrameType.ToolResult) return IsStarted && !_toolResultsRevoked;
            if (_inputPhase != InputPhase.AwaitingWrite || !CanAcceptInput) return false;

            _inputPhase = InputPhase.Open;
            return true;
        }
    }

    private async Task<bool> WriteToStdinAsync(byte[] frame, CancellationToken ct,
        Func<byte[], CancellationToken, Task>? writeFrame = null)
    {
        // 核权与交接标记都在 _eventGate 内完成；此后不再持有任何锁才调用流或替代委托。
        // 与 RevokeOutbound 的顺序只由标记时刻决定：标记早于封权即整帧写出，晚于封权即丢弃。
        if (frame[0] is RealtimeFrameType.InputAudio or RealtimeFrameType.ToolResult)
        {
            if (!TryBeginOutboundWrite(frame[0])) return false;
        }

        await StartFrameWrite(frame, ct, writeFrame).ConfigureAwait(false);
        if (writeFrame is null) await StartFlushAsync(frame, ct).ConfigureAwait(false);
        return true;
    }

    private ValueTask StartFrameWrite(byte[] frame, CancellationToken ct,
        Func<byte[], CancellationToken, Task>? writeFrame)
    {
        // 替代委托一次接管写入和刷新，沿用 SessionClose 登记原任务的逻辑。
        if (writeFrame is not null) return new ValueTask(StartFlushAsync(frame, ct, writeFrame));
        var stdin = _stdin ?? throw new IOException("Realtime stdin is unavailable.");
        return stdin.WriteAsync(frame, ct);
    }
}

namespace Netor.Sayinput.Providers.MossLiveRealtime;

internal sealed partial class RealtimeSession
{
    private InputLedger? GetMatchingInput(string sessionId) =>
        _input is { } input && string.Equals(input.SessionId, sessionId, StringComparison.Ordinal) ? input : null;

    // 读泵只在复用播放资源或 EOF 时等待旧代收尾，不等待音频发送。
    private async Task FinishPreviousAsync()
    {
        if (_input is not { } input)
        {
            return;
        }

        if (await input.TrySealAsync().ConfigureAwait(false) is null)
        {
            await input.Finished.ConfigureAwait(false);
            return;
        }

        await ReleaseAsync(input).ConfigureAwait(false);
    }

    private async Task ReleaseAsync(InputLedger input)
    {
        try
        {
            await CloseUpstreamAsync().ConfigureAwait(false);
            await StopPlaybackAsync().ConfigureAwait(false);
        }
        finally
        {
            input.Complete();
        }
    }

    /// <summary>实例身份即 Open 代次。每次发送独占一个节点，即使发送方复用 Task 也分别结算。</summary>
    internal sealed class InputLedger(string sessionId)
    {
        private const int FrameBytes = 640;
        private const int ChunkFrames = 5;
        private readonly object _gate = new();
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly LinkedList<Task> _pending = new();
        private byte[] _buffer = new byte[FrameBytes * ChunkFrames];
        private int _frames;
        private long _dropped;
        private bool _inputEnabled = true;
        private volatile bool _sealed;
        private bool _settled;
        private Task _registration = Task.CompletedTask;

        internal string SessionId { get; } = sessionId;
        internal bool IsOpen => !_sealed;
        internal Task Finished => _finished.Task;
        internal void Complete() => _finished.TrySetResult();

        internal void SetInputEnabled(bool enabled)
        {
            lock (_gate)
            {
                if (_sealed || _inputEnabled == enabled)
                {
                    return;
                }

                _inputEnabled = enabled;
                if (!enabled)
                {
                    // 已预约的整块持有独立缓冲，仍按原发送结果结算；恢复时只拼接新帧。
                    DropBufferedFramesLocked();
                }
            }
        }

        private void DropBufferedFramesLocked()
        {
            _dropped += _frames;
            _frames = 0;
            Array.Clear(_buffer);
        }

        internal Task? Append(ReadOnlySpan<byte> pcm, Func<byte[], Task>? send)
        {
            lock (_gate)
            {
                if (_sealed)
                {
                    return null;
                }

                if (!_inputEnabled || send is null)
                {
                    _dropped++;
                    return null;
                }

                pcm.CopyTo(_buffer.AsSpan(_frames * FrameBytes));
                if (++_frames < ChunkFrames)
                {
                    return null;
                }

                var chunk = _buffer;
                _buffer = new byte[chunk.Length];
                _frames = 0;
                // 移交整块与预约不可分割。外层任务串行登记，内层任务仅用于观察网络结果。
                var registration = RegisterAsync(_registration, send, chunk);
                _registration = registration;
                return registration.Unwrap();
            }
        }

        private async Task<Task> RegisterAsync(Task previous, Func<byte[], Task> send, byte[] chunk)
        {
            // 即使前一块已登记，也不在读泵或持锁调用栈中执行发送委托。
            await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            Task task;
            try
            {
                task = send(chunk) ?? throw new InvalidOperationException("发送未返回任务");
            }
            catch (OperationCanceledException)
            {
                return Task.CompletedTask;
            }
            catch (Exception)
            {
                lock (_gate)
                {
                    _dropped += ChunkFrames;
                }
                return Task.CompletedTask;
            }

            if (task.IsCompletedSuccessfully)
            {
                return Task.CompletedTask;
            }

            LinkedListNode<Task> node;
            lock (_gate)
            {
                node = _pending.AddLast(task);
            }
            return ObserveAudioSendAsync(node);
        }

        private async Task ObserveAudioSendAsync(LinkedListNode<Task> node)
        {
            bool failed = false;
            try
            {
                await node.Value.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 取消无法证明该块发送失败。
            }
            catch (Exception)
            {
                failed = true;
            }
            finally
            {
                lock (_gate)
                {
                    _pending.Remove(node);
                    if (failed && !_settled)
                    {
                        _dropped += ChunkFrames;
                    }
                }
            }
        }

        internal async Task<long?> TrySealAsync()
        {
            Task registration;
            lock (_gate)
            {
                if (_sealed)
                {
                    return null;
                }

                _sealed = true;
                registration = _registration;
            }

            // 仅等封口前预约的同步发起和登记；未决网络任务不进入等待链。
            await registration.ConfigureAwait(false);
            lock (_gate)
            {
                DropBufferedFramesLocked();
                long dropped = _dropped;
                // 已故障但观察器续体尚未执行的块也要计入；不等待未知结果。
                foreach (var task in _pending)
                {
                    if (task.IsFaulted && task.Exception?.InnerException is not OperationCanceledException)
                    {
                        dropped += ChunkFrames;
                    }
                }

                _settled = true;
                return dropped;
            }
        }
    }
}

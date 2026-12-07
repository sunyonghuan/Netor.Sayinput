namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 界面回调的暂存队列，用于「UI 线程还没起好就要往界面上推东西」的场景。
/// <para>
/// 时序问题：<c>SettingsViewModel</c> 在 <c>Program.Main</c> 里、Avalonia 初始化之前就被构造，
/// 而它的构造函数会启动后台任务（设备枚举、术语表读取），回调里又直接调
/// <c>Dispatcher.UIThread.Post</c>。后台线程第一次访问 <c>Dispatcher.UIThread</c> 会以
/// 「当前线程」初始化调度器，随后主线程再初始化就抛出
/// <c>InvalidOperationException: The calling thread cannot access this object</c>——进程直接退出，
/// 连日志都写不进去。是否触发取决于后台任务与 Avalonia 初始化的相对快慢，
/// 所以本地卷偶然能起、线上卷偶然崩塌，靠时序碰运气的修法不可接受。
/// </para>
/// <para>
/// 只放纯逻辑，不碰 Avalonia：判定与补发由 <see cref="UiDispatch"/> 负责。
/// </para>
/// </summary>
public sealed class UiActionQueue
{
    private readonly object _gate = new();
    private readonly Queue<Entry> _items = new();
    private bool _closed;

    /// <summary>已关闭表示调度器就绪，新回调应直接投递，不再入队。</summary>
    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    /// <summary>入队。返回 <see langword="false" /> 表示队列已关闭，调用方应自己执行。</summary>
    public bool TryEnqueue(Action action, string caller)
    {
        ArgumentNullException.ThrowIfNull(action);

        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            _items.Enqueue(new Entry(action, caller));
            return true;
        }
    }

    /// <summary>
    /// 关闭队列并取走全部待执行回调（FIFO）。再次调用返回空数组。
    /// </summary>
    public IReadOnlyList<Entry> Close()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return [];
            }

            _closed = true;
            var drained = new Entry[_items.Count];
            var index = 0;
            while (_items.Count > 0)
            {
                drained[index++] = _items.Dequeue();
            }

            return drained;
        }
    }

    /// <summary>待执行数量，仅用于诊断与测试。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    /// <summary>一条待执行的界面回调，<c>Caller</c> 记调用方方法名，补发时写进日志便于定位。</summary>
    public readonly record struct Entry(Action Action, string Caller);
}

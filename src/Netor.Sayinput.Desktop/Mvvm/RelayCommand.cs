using System.Windows.Input;

namespace Netor.Sayinput.Desktop.Mvvm;

/// <summary>同步命令。界面线程只入队，不同步等待任务结束。</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => _execute();

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}


/// <summary>异步命令。Execute 返回后不阻塞调用方。</summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private bool _busy;

    public AsyncRelayCommand(Func<Task> execute) => _execute = execute;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_busy;

    public async void Execute(object? parameter) => await ExecuteAsync(parameter).ConfigureAwait(true);

    /// <summary>
    /// 与 <see cref="Execute"/> 同一条路径，但可以 await。
    /// 界面用 Execute 即发即忘，测试需要知道保存真做完了才能断言。
    /// </summary>
    public async Task ExecuteAsync(object? parameter)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        RaiseCanExecuteChanged();
        try
        {
            await _execute().ConfigureAwait(true);
        }
        finally
        {
            _busy = false;
            RaiseCanExecuteChanged();
        }
    }

    private void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

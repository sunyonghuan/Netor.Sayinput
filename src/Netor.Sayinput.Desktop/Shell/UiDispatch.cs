using Avalonia.Threading;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 把界面回调投递到 UI 线程，并容忍「调度器尚未就绪」这个窗口期。
/// <para>
/// 规则只有一条：<see cref="FlushPending" /> 之前一律入队，之后直接投递。
/// 为什么不能用「Avalonia 是否已初始化」来判断：设置页在 <c>Program.Main</c> 里、
/// <c>AppBuilder.StartWithClassicDesktopLifetime</c> 之前就构造完了，构造函数会启动后台任务
/// （设备枚举、术语表读取），回调里要往界面推属性通知。后台线程第一次访问
/// <c>Dispatcher.UIThread</c> 会以「它自己」作为 UI 线程初始化调度器，
/// 随后主线程在 <c>Win32Platform.Initialize</c> 里再初始化一次就抛
/// <c>InvalidOperationException: The calling thread cannot access this object</c>，
/// 进程直接退出，连日志都写不进去。是否触发取决于后台任务与平台初始化的相对快慢，
/// 所以会出现「同一个包有时能起、有时崩」。
/// </para>
/// <para>
/// 这里用一个显式闸门代替任何猜测：<c>App.OnFrameworkInitializationCompleted</c> 在 UI 线程上
/// 调用一次 <see cref="FlushPending" /> 开闸。之前不碰 <c>Dispatcher.UIThread</c>（连读都不读），
/// 因为读它本身就会触发上述初始化。
/// </para>
/// </summary>
public static class UiDispatch
{
    private static readonly UiActionQueue Queue = new();

    /// <summary>闸门是否已开。开闸后所有回调直接进 UI 队列。</summary>
    public static bool IsOpen => Queue.IsClosed;

    /// <summary>投递一条界面回调。<paramref name="caller" /> 只用于补发时记日志。</summary>
    public static void Post(Action action, [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Queue.TryEnqueue(action, caller))
        {
            return;
        }

        // 已开闸：说明补发已跑完，此时 UI 线程一定已就绪。
        Dispatcher.UIThread.Post(action);
    }

    /// <summary>
    /// 开闸并就地执行全部积压回调。由 <c>App.OnFrameworkInitializationCompleted</c> 在 UI 线程上调一次。
    /// </summary>
    /// <returns>补发过的调用方方法名（去重后按首次出现顺序），供调用方写日志。</returns>
    public static IReadOnlyList<string> FlushPending()
    {
        var pending = Queue.Close();
        if (pending.Count == 0)
        {
            return [];
        }

        var callers = new List<string>();
        foreach (var entry in pending)
        {
            if (!callers.Contains(entry.Caller, StringComparer.Ordinal))
            {
                callers.Add(entry.Caller);
            }

            // 就地执行：此刻已在 UI 线程，再走 Post 只是多一次排队。
            // 回调只做属性通知，正常情况下不抛；真抛出来照常向上冒，交给启动路径记录。
            entry.Action();
        }

        return callers;
    }
}

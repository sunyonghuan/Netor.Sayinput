using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 启动阶段「开闸补发界面回调」这一步的收尾。
/// <para>
/// 单独放在 Composition 目录是必须的：补发要写一条日志，取日志器就得 <c>GetService</c>，
/// 而架构测试禁止组合根之外出现 Service Locator。把这一步圈进组合根，
/// App 只负责在正确的时机（UI 线程已就绪）调用它，不接触容器。
/// </para>
/// </summary>
public static class UiStartup
{
    /// <summary>开闸补发全部积压回调，并把补发情况记进日志。</summary>
    public static void FlushPending(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var callers = UiDispatch.FlushPending();
        if (callers.Count == 0)
        {
            return;
        }

        // 这条日志有诊断价值：出现它说明有界面通知抢在 UI 初始化之前发生，
        // 也就是曾经会崩掉的那个时序窗口。数量异常增长意味着又有新的启动期后台任务。
        services.GetService<ILogger<App>>()?.LogInformation(
            "已补发 {Count} 类界面回调（产生于 UI 初始化之前）：{Callers}",
            callers.Count,
            string.Join("、", callers));
    }
}

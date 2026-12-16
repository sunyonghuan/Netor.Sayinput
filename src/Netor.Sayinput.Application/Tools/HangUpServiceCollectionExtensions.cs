using Microsoft.Extensions.DependencyInjection;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// 主程序内置 hang_up 工具的 DI 注册扩展（3c 裁定 3）：由 CompositionRoot 调用。
/// 同一 <see cref="HangUpTool"/> 单例同时以具体类型与 <see cref="IAiTool"/> 暴露（后者由 AddAiToolRegistry 汇总为工具来源），
/// 供注册表汇总描述、主程序在新会话 Activate 时取实例调用 Reset。
/// 外部工具重名 hang_up 由 <see cref="AiToolRegistry"/> 既有重名拒绝机制处理。
/// </summary>
public static class HangUpServiceCollectionExtensions
{
    /// <summary>
    /// 注册内置 hang_up 工具单例，并把结束信号回调绑定到编排器。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="onHangUp">结束信号回调，由主程序在组合时绑定到编排器。</param>
    /// <returns>原服务集合，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> 或 <paramref name="onHangUp"/> 为 null。</exception>
    public static IServiceCollection AddHangUpAiTool(
        this IServiceCollection services,
        Action<AssistantHangUpRequested> onHangUp)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(onHangUp);

        services.AddSingleton(sp => new HangUpTool(onHangUp));
        services.AddSingleton<IAiTool>(sp => sp.GetRequiredService<HangUpTool>());
        return services;
    }
}
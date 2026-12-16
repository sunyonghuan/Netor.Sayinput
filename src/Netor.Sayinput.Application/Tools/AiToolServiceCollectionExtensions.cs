using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具的依赖注入注册扩展：把强类型处理器与公共适配器一次性登记进容器。
/// </summary>
/// <remarks>
/// <para>
/// 供各工具项目在自己的 AddXxxAiTools 扩展内调用 <see cref="AddAiTool{TArguments,THandler}"/>；
/// CompositionRoot 只调用工具项目的扩展与 <see cref="AddAiToolRegistry"/>，不直接接触适配器构造。
/// </para>
/// <para>
/// 注册全程不使用反射与程序集扫描：适配器实例由工厂委托显式构造，
/// 参数绑定仅走传入的源生成 <see cref="JsonTypeInfo{TArguments}"/>，兼容 Native AOT。
/// 工具重名错误不在注册时检查，而是在解析 <see cref="AiToolRegistry"/>
/// （构造时汇总全部 <see cref="IAiToolProvider"/> 来源）时抛出。
/// </para>
/// </remarks>
public static class AiToolServiceCollectionExtensions
{
    /// <summary>
    /// 注册一个 AI 工具：以单例登记强类型处理器 <typeparamref name="THandler"/>，
    /// 并追加一个由 <see cref="AiToolAdapter{TArguments}"/> 包装的 <see cref="IAiTool"/> 单例。
    /// </summary>
    /// <typeparam name="TArguments">工具参数类型，须为引用类型，且已在源生成 JsonSerializerContext 中登记。</typeparam>
    /// <typeparam name="THandler">实现 <see cref="IAiTool{TArguments}"/> 的业务处理器类型；须有公共构造器（DI 约定）。</typeparam>
    /// <param name="services">服务集合。</param>
    /// <param name="name">工具名，非空白；重名在 <see cref="AiToolRegistry"/> 构造时拒绝。</param>
    /// <param name="description">工具用途说明，非空白。</param>
    /// <param name="parameters">参数元数据列表，Schema 生成与参数绑定共用。</param>
    /// <param name="typeInfo">参数类型的源生成 JSON 类型信息。</param>
    /// <returns>同一 <paramref name="services"/>，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> 为 null。</exception>
    /// <remarks>
    /// 名称、说明与元数据的合法性校验由 <see cref="AiToolAdapter{TArguments}"/> 构造函数在解析时执行，
    /// 本方法只做登记，不提前构造适配器。
    /// </remarks>
    public static IServiceCollection AddAiTool<TArguments, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IServiceCollection services,
        string name,
        string description,
        IReadOnlyList<AiToolParameterMetadata> parameters,
        JsonTypeInfo<TArguments> typeInfo)
        where TArguments : class
        where THandler : class, IAiTool<TArguments>
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<THandler>();
        services.AddSingleton<IAiTool>(sp => new AiToolAdapter<TArguments>(
            name,
            description,
            parameters,
            typeInfo,
            sp.GetRequiredService<THandler>()));

        return services;
    }

    /// <summary>
    /// 登记 <see cref="AiToolRegistry"/> 单例（TryAdd，重复调用不叠加）；
    /// 解析时把容器中零散登记的全部 <see cref=“IAiTool”/> 汇总为一个 <see cref=“AiToolProvider”/> 来源，
    /// 再连同其他 <see cref=“IAiToolProvider”/> 来源一起交给注册表；重名工具在此刻抛出。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一 <paramref name="services"/>，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> 为 null。</exception>
    public static IServiceCollection AddAiToolRegistry(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IAiToolProvider>(sp => new AiToolProvider(sp.GetServices<IAiTool>()));
        services.TryAddSingleton(sp => new AiToolRegistry(sp.GetServices<IAiToolProvider>()));

        return services;
    }
}
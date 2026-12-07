// 泛型接口 IAiTool<TArguments>；C# 文件名不含泛型符号，故用 OfT 后缀
namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具强类型业务入口：业务工具只实现本接口，拿到的是已绑定、已校验的参数对象。
/// </summary>
/// <typeparam name="TArguments">工具参数类型。</typeparam>
/// <remarks>
/// 不接收 JsonElement、原始 JSON 或参数字典；
/// 参数已由公共适配器完成校验并应用默认值，业务实现无需再做格式检查。
/// </remarks>
public interface IAiTool<TArguments>
{
    /// <summary>
    /// 以强类型参数执行一次工具调用。
    /// </summary>
    /// <param name="context">调用上下文（会话 / 响应 / 调用标识）。</param>
    /// <param name="arguments">已校验并应用默认值的参数对象。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>工具执行结果。</returns>
    ValueTask<AiToolResult> ExecuteAsync(AiToolCallContext context, TArguments arguments, CancellationToken cancellationToken);
}
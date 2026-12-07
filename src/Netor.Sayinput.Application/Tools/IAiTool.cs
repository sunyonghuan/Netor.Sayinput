namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具非泛型统一调度接口：注册表与调度器只面向本接口，屏蔽各工具的参数类型差异。
/// </summary>
/// <remarks>
/// 实现由公共适配器承担参数绑定与校验（UTF-8 JSON → 强类型参数），
/// 业务工具实现 <see cref="IAiTool{TArguments}"/>，不直接实现本接口。
/// </remarks>
public interface IAiTool
{
    /// <summary>工具描述：名称、用途说明与参数 JSON Schema。</summary>
    AiToolDescriptor Descriptor { get; }

    /// <summary>
    /// 按调度上下文执行一次工具调用。
    /// </summary>
    /// <param name="context">调用上下文（会话 / 响应 / 调用标识）。</param>
    /// <param name="argumentsUtf8">完整参数 JSON 对象的 UTF-8 字节。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>工具执行结果。</returns>
    ValueTask<AiToolResult> InvokeAsync(AiToolCallContext context, ReadOnlyMemory<byte> argumentsUtf8, CancellationToken cancellationToken);
}
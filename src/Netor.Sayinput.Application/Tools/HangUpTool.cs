using System.Text.Json;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// 主程序内置 hang_up 工具（3c 裁定 1/2/4）：无参数，直接实现非泛型 <see cref="IAiTool"/>，不走泛型适配器。
/// 校验参数为空对象后同步触发 <see cref="AssistantHangUpRequested"/> 结束信号并返回成功结果；
/// 协议顺序为「工具结果先返回、结束信号同步触发」，会话关闭由编排器消费信号后执行（步骤 4），
/// 本工具不持有会话 / 设备，不直接调用 HangUpAsync。
/// </summary>
/// <remarks>
/// 用 Interlocked 门闩保证同一实例只触发一次信号：重复调用返回同一成功结果但不重复触发；
/// 回调抛异常时门闩回滚为 0，允许重试触发。新会话开始时由主程序调用 <see cref="Reset"/> 归零门闩。
/// 参数解析使用 <see cref="JsonDocument"/>，不使用反射，兼容 Native AOT。
/// </remarks>
public sealed class HangUpTool : IAiTool
{
    private const string SuccessResultJson = "{\"hangUp\":true}";

    private readonly Action<AssistantHangUpRequested> _onHangUp;
    private int _hangUpSignaled;

    /// <summary>
    /// 构造内置挂断工具；描述与空参数 Schema 在构造时生成缓存。
    /// </summary>
    /// <param name="onHangUp">结束信号回调，由主程序在组合时绑定到编排器。</param>
    /// <exception cref="ArgumentNullException"><paramref name="onHangUp"/> 为 null。</exception>
    public HangUpTool(Action<AssistantHangUpRequested> onHangUp)
    {
        ArgumentNullException.ThrowIfNull(onHangUp);
        _onHangUp = onHangUp;
        Descriptor = new AiToolDescriptor(
            "hang_up",
            "结束当前助理会话，回到等待唤醒。",
            AiToolSchemaBuilder.Build(Array.Empty<AiToolParameterMetadata>()));
    }

    /// <summary>工具描述：Name=hang_up，参数 Schema 为空对象（无任何字段）。</summary>
    public AiToolDescriptor Descriptor { get; }

    /// <summary>
    /// 门闩归零：新会话开始（Activate）时由主程序调用，使本实例可再次触发结束信号。
    /// </summary>
    public void Reset() => Interlocked.Exchange(ref _hangUpSignaled, 0);

    /// <summary>
    /// 执行一次挂断调用：参数必须为空对象（空字节视为 {}），否则返回 <see cref="AiToolErrorKind.InvalidArguments"/>；
    /// 校验通过后首次触发结束信号，重复调用不重复触发，两种情况均返回 Ok("{\"hangUp\":true}")；
    /// 回调抛异常返回 <see cref="AiToolErrorKind.ExecutionFailed"/> 并回滚门闩，允许重试触发。
    /// </summary>
    /// <param name="context">调用上下文（会话 / 响应 / 调用标识），随结束信号透传。</param>
    /// <param name="argumentsUtf8">参数 JSON 对象的 UTF-8 字节，必须为空对象。</param>
    /// <param name="cancellationToken">取消令牌（本工具为同步瞬时操作，不产生挂起）。</param>
    /// <returns>工具执行结果。</returns>
    public ValueTask<AiToolResult> InvokeAsync(
        AiToolCallContext context,
        ReadOnlyMemory<byte> argumentsUtf8,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateEmptyObject(argumentsUtf8);
        if (validationError is not null)
        {
            return new ValueTask<AiToolResult>(AiToolResult.Fail(AiToolErrorKind.InvalidArguments, validationError));
        }

        if (Interlocked.CompareExchange(ref _hangUpSignaled, 1, 0) == 0)
        {
            try
            {
                _onHangUp(new AssistantHangUpRequested(context.SessionId, context.ResponseId, context.CallId));
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _hangUpSignaled, 0);
                return new ValueTask<AiToolResult>(AiToolResult.Fail(
                    AiToolErrorKind.ExecutionFailed, $"hang_up 结束信号回调执行失败：{ex.Message}"));
            }
        }

        return new ValueTask<AiToolResult>(AiToolResult.Ok(SuccessResultJson));
    }

    /// <summary>
    /// 校验参数为空对象：空字节视为 {}；否则必须是合法 JSON、根为 Object 且无任何属性。
    /// 合法返回 null，不合法返回中文错误说明。
    /// </summary>
    private static string? ValidateEmptyObject(ReadOnlyMemory<byte> argumentsUtf8)
    {
        if (argumentsUtf8.IsEmpty)
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(argumentsUtf8);
        }
        catch (JsonException)
        {
            return "hang_up 参数不是合法的 JSON。";
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return "hang_up 参数必须是 JSON 对象。";
            }

            if (document.RootElement.EnumerateObject().MoveNext())
            {
                return "hang_up 不接受任何参数字段，参数必须为空对象 {}。";
            }
        }

        return null;
    }
}
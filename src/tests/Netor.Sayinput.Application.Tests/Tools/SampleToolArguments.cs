// 测试夹具：示例 AI 工具的参数类型、JSON 上下文、处理器与注册扩展（一文件多类型）。
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Netor.Sayinput.Application.Tools;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// 示例工具参数：全部属性可空且不写初始化器，默认值由公共适配器按元数据补写。
/// </summary>
public sealed class SampleToolArguments
{
    /// <summary>日程标题（必填）。</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>持续分钟数（可选，默认 30）。</summary>
    [JsonPropertyName("durationMinutes")]
    public int? DurationMinutes { get; set; }

    /// <summary>分类（可选，默认 work）。</summary>
    [JsonPropertyName("category")]
    public string? Category { get; set; }

    /// <summary>是否详细输出（可选，默认 false）。</summary>
    [JsonPropertyName("verbose")]
    public bool? Verbose { get; set; }

    /// <summary>比例（可选，默认 0.5）。</summary>
    [JsonPropertyName("ratio")]
    public double? Ratio { get; set; }
}

/// <summary>
/// 示例参数的源生成 JSON 上下文：供适配器绑定使用，兼容 Native AOT。
/// </summary>
[JsonSerializable(typeof(SampleToolArguments))]
internal sealed partial class SampleToolJsonContext : JsonSerializerContext
{
}

/// <summary>
/// 示例工具处理器：记录调用次数与最近一次入参，可通过 <see cref="Behavior"/> 定制返回结果。
/// </summary>
public sealed class SampleToolHandler : IAiTool<SampleToolArguments>
{
    /// <summary>累计调用次数（用 Interlocked 递增，支持并发断言）。</summary>
    public int InvocationCount;

    /// <summary>最近一次收到的参数对象。</summary>
    public SampleToolArguments? LastArguments;

    /// <summary>最近一次收到的调用上下文。</summary>
    public AiToolCallContext? LastContext;

    /// <summary>自定义行为；为 null 时返回固定成功 JSON。</summary>
    public Func<SampleToolArguments, AiToolResult>? Behavior;

    /// <inheritdoc />
    public ValueTask<AiToolResult> ExecuteAsync(AiToolCallContext context, SampleToolArguments arguments, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref InvocationCount);
        LastArguments = arguments;
        LastContext = context;

        var result = Behavior is not null
            ? Behavior(arguments)
            : AiToolResult.Ok("{\"ok\":true}");
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// 示例工具的注册扩展：提供参数元数据并登记进 DI 容器。
/// </summary>
public static class SampleToolServiceCollectionExtensions
{
    /// <summary>示例参数元数据；每次访问返回新列表，避免测试间共享可变状态。</summary>
    public static IReadOnlyList<AiToolParameterMetadata> SampleParameters =>
    [
        new("title", AiToolParameterKind.String, "日程标题", Required: true, MinLength: 1, MaxLength: 100),
        new("durationMinutes", AiToolParameterKind.Integer, "持续分钟数", Required: false, Default: 30, Minimum: 1, Maximum: 1440),
        new("category", AiToolParameterKind.String, "分类", Required: false, Default: "work", EnumValues: ["work", "life"]),
        new("verbose", AiToolParameterKind.Boolean, "是否详细输出", Required: false, Default: false),
        new("ratio", AiToolParameterKind.Number, "比例", Required: false, Default: 0.5, Minimum: 0, Maximum: 1),
    ];

    /// <summary>登记示例工具 sample_tool（处理器单例 + 适配器包装）。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一服务集合，便于链式调用。</returns>
    public static IServiceCollection AddSampleAiTools(this IServiceCollection services)
        => services.AddAiTool<SampleToolArguments, SampleToolHandler>(
            "sample_tool",
            "测试用日程工具",
            SampleParameters,
            SampleToolJsonContext.Default.SampleToolArguments);
}
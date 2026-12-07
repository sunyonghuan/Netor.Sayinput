using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具公共适配器：把业务侧 <see cref="IAiTool{TArguments}"/> 适配为调度侧 <see cref="IAiTool"/>，
/// 承担 UTF-8 JSON → 强类型参数的绑定与校验（Schema 子集 v1）。
/// Schema 生成（<see cref="AiToolSchemaBuilder"/>）与参数绑定共用同一份
/// <see cref="AiToolParameterMetadata"/> 与默认值，保证声明与校验语义一致。
/// </summary>
/// <typeparam name="TArguments">工具参数类型，须为引用类型。</typeparam>
/// <remarks>
/// <para>
/// 缺省字段与显式 null 的可选字段一律按元数据 Default 补写后再反序列化，
/// 不依赖 CLR 属性初始化器兜底（沿用 dotnet/runtime#90089 的教训：
/// 源生成反序列化对 JSON 中缺失/null 的属性不会触发属性初始化器语义）。
/// </para>
/// <para>
/// 反序列化仅走构造传入的 <see cref="JsonTypeInfo{TArguments}"/> 源生成路径，不使用反射，兼容 Native AOT。
/// 全部校验失败路径返回 <see cref="AiToolErrorKind.InvalidArguments"/>，不抛异常、不调用处理器；
/// 会话校验、去重与超时属后续 3b，不在本类职责内。
/// </para>
/// </remarks>
public sealed class AiToolAdapter<TArguments> : IAiTool
    where TArguments : class
{
    private readonly IReadOnlyList<AiToolParameterMetadata> _parameters;
    private readonly Dictionary<string, AiToolParameterMetadata> _parametersByName;
    private readonly JsonTypeInfo<TArguments> _typeInfo;
    private readonly IAiTool<TArguments> _handler;

    /// <summary>
    /// 构造适配器：校验工具名与说明，构建并缓存 Schema 描述与按字段名索引的元数据字典。
    /// </summary>
    /// <param name="name">工具名，非空白。</param>
    /// <param name="description">工具用途说明，非空白。</param>
    /// <param name="parameters">参数元数据列表，合法性由 <see cref="AiToolSchemaBuilder.Build"/> 集中校验。</param>
    /// <param name="typeInfo">参数类型的源生成 JSON 类型信息，反序列化唯一入口。</param>
    /// <param name="handler">强类型业务处理器。</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> 或 <paramref name="description"/> 为空白，或元数据违反子集 v1 规则。</exception>
    /// <exception cref="ArgumentNullException">任一引用参数为 null。</exception>
    public AiToolAdapter(
        string name,
        string description,
        IReadOnlyList<AiToolParameterMetadata> parameters,
        JsonTypeInfo<TArguments> typeInfo,
        IAiTool<TArguments> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(handler);

        var schemaJson = AiToolSchemaBuilder.Build(parameters);
        Descriptor = new AiToolDescriptor(name, description, schemaJson);

        _parameters = parameters;
        _parametersByName = new Dictionary<string, AiToolParameterMetadata>(parameters.Count, StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            // Build 已拒绝重复字段名，此处 Add 不会因重复抛出。
            _parametersByName.Add(parameter.Name, parameter);
        }

        _typeInfo = typeInfo;
        _handler = handler;
    }

    /// <inheritdoc />
    public AiToolDescriptor Descriptor { get; }

    /// <inheritdoc />
    /// <remarks>
    /// 流程：解析 JSON → 逐字段校验（未知字段 / 类型 / 枚举 / 长度 / 范围 / null 语义）→
    /// 缺失字段补默认值 → 源生成反序列化 → 调用处理器。
    /// 处理器抛 <see cref="OperationCanceledException"/> 时原样向上传播（取消语义留给 3b）；
    /// 抛其他异常返回 <see cref="AiToolErrorKind.ExecutionFailed"/>；正常结果原样透传。
    /// </remarks>
    public async ValueTask<AiToolResult> InvokeAsync(
        AiToolCallContext context,
        ReadOnlyMemory<byte> argumentsUtf8,
        CancellationToken cancellationToken)
    {
        var completed = new JsonObject();

        // 1. 解析：空字节视为空对象 {}；解析失败或根非对象 → InvalidArguments。
        if (argumentsUtf8.Length > 0)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(argumentsUtf8);
            }
            catch (JsonException ex)
            {
                return Invalid($"参数 JSON 解析失败：{ex.Message}");
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return Invalid("参数 JSON 根必须是对象（{...}）。");
                }

                // 2. 遍历根对象每个属性：未知字段拒绝，已知字段按元数据校验。
                foreach (var property in root.EnumerateObject())
                {
                    if (!_parametersByName.TryGetValue(property.Name, out var metadata))
                    {
                        return Invalid($"未知参数字段「{property.Name}」。");
                    }

                    var value = property.Value;
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        if (metadata.Required)
                        {
                            return Invalid($"参数「{metadata.Name}」为必填，不允许显式 null。");
                        }

                        if (metadata.Default is null)
                        {
                            return Invalid($"参数「{metadata.Name}」不支持 null：v1 不支持可空且无默认值的参数。");
                        }

                        // 可选且有默认值：显式 null 视为省略，走下方缺失补写。
                        continue;
                    }

                    var error = ValidateValue(metadata, value);
                    if (error is not null)
                    {
                        return Invalid(error);
                    }

                    var node = JsonNode.Parse(value.GetRawText());
                    completed[property.Name] = node!.DeepClone();
                }
            }
        }

        // 3. 缺失字段：必填拒绝；可选有默认值补写；可选无默认值拒绝。
        foreach (var metadata in _parameters)
        {
            if (completed.ContainsKey(metadata.Name))
            {
                continue;
            }

            if (metadata.Required)
            {
                return Invalid($"缺少必填参数「{metadata.Name}」。");
            }

            if (metadata.Default is null)
            {
                return Invalid($"缺少参数「{metadata.Name}」且未定义默认值：v1 不支持可空且无默认值的参数。");
            }

            completed[metadata.Name] = CreateDefault(metadata);
        }

        // 4. 源生成反序列化：仅传 JsonTypeInfo，不走反射路径。
        TArguments? bound;
        try
        {
            bound = completed.Deserialize(_typeInfo);
        }
        catch (JsonException ex)
        {
            return Invalid($"参数绑定到 {typeof(TArguments).Name} 失败：{ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            return Invalid($"参数绑定到 {typeof(TArguments).Name} 失败：{ex.Message}");
        }

        if (bound is null)
        {
            return Invalid($"参数绑定结果为 null，无法构造 {typeof(TArguments).Name}。");
        }

        // 5. 调用处理器：取消原样传播，其他异常转 ExecutionFailed，正常结果透传。
        try
        {
            return await _handler.ExecuteAsync(context, bound, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return AiToolResult.Fail(
                AiToolErrorKind.ExecutionFailed,
                $"工具「{Descriptor.Name}」执行失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 按元数据校验单个非 null 字段值：类型匹配 + 枚举 / 长度 / 范围约束。
    /// 通过返回 null，失败返回含字段名的中文错误说明。
    /// </summary>
    private static string? ValidateValue(AiToolParameterMetadata metadata, JsonElement value)
    {
        var name = metadata.Name;
        switch (metadata.Kind)
        {
            case AiToolParameterKind.String:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return $"参数「{name}」期望字符串类型，实际为 {value.ValueKind}。";
                }

                var text = value.GetString()!;
                if (metadata.EnumValues is not null)
                {
                    var allowed = false;
                    foreach (var candidate in metadata.EnumValues)
                    {
                        if (string.Equals(candidate, text, StringComparison.Ordinal))
                        {
                            allowed = true;
                            break;
                        }
                    }

                    if (!allowed)
                    {
                        return $"参数「{name}」的值「{text}」不在允许的枚举取值内。";
                    }
                }

                if (metadata.MinLength is not null && text.Length < metadata.MinLength.Value)
                {
                    return $"参数「{name}」长度 {text.Length} 小于最小长度 {metadata.MinLength.Value}。";
                }

                if (metadata.MaxLength is not null && text.Length > metadata.MaxLength.Value)
                {
                    return $"参数「{name}」长度 {text.Length} 超过最大长度 {metadata.MaxLength.Value}。";
                }

                return null;

            case AiToolParameterKind.Integer:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var integer))
                {
                    return $"参数「{name}」期望整数（拒绝小数与非数值），实际为 {value.ValueKind}。";
                }

                return ValidateRange(name, integer, metadata);

            case AiToolParameterKind.Number:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
                {
                    return $"参数「{name}」期望数值类型，实际为 {value.ValueKind}。";
                }

                return ValidateRange(name, number, metadata);

            case AiToolParameterKind.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return $"参数「{name}」期望布尔类型，实际为 {value.ValueKind}。";
                }

                return null;

            default:
                return $"参数「{name}」的类型 {metadata.Kind} 不受支持：Schema 子集 v1 仅支持四种标量。";
        }
    }

    /// <summary>
    /// 数值范围校验（含边界）：小于 Minimum 或大于 Maximum 时返回中文错误，否则返回 null。
    /// </summary>
    private static string? ValidateRange(string name, double value, AiToolParameterMetadata metadata)
    {
        if (metadata.Minimum is not null && value < metadata.Minimum.Value)
        {
            return $"参数「{name}」的值 {value} 小于下限 {metadata.Minimum.Value}。";
        }

        if (metadata.Maximum is not null && value > metadata.Maximum.Value)
        {
            return $"参数「{name}」的值 {value} 大于上限 {metadata.Maximum.Value}。";
        }

        return null;
    }

    /// <summary>
    /// 按 Kind 将元数据 Default 归一化为 JSON 标量补写：
    /// String→string；Integer→Convert.ToInt64；Number→Convert.ToDouble；Boolean→bool。
    /// 调用前 Default 已确认非 null，且类型匹配已由 <see cref="AiToolSchemaBuilder.Build"/> 校验。
    /// </summary>
    private static JsonNode CreateDefault(AiToolParameterMetadata metadata) => metadata.Kind switch
    {
        AiToolParameterKind.String => JsonValue.Create((string)metadata.Default!),
        AiToolParameterKind.Integer => JsonValue.Create(Convert.ToInt64(metadata.Default)),
        AiToolParameterKind.Number => JsonValue.Create(Convert.ToDouble(metadata.Default)),
        AiToolParameterKind.Boolean => JsonValue.Create((bool)metadata.Default!),
        _ => throw new InvalidOperationException($"参数「{metadata.Name}」的类型 {metadata.Kind} 不受支持。"),
    };

    /// <summary>
    /// 构造 InvalidArguments 失败结果的简写。
    /// </summary>
    private static AiToolResult Invalid(string error) =>
        AiToolResult.Fail(AiToolErrorKind.InvalidArguments, error);
}
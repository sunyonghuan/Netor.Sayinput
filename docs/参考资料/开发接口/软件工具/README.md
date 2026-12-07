# AI 工具接入契约（草案）

本文规定主程序与 `src/tools/` 下工具实现之间的进程内契约。工具是提供给 AI 调用的能力，不是面向用户的独立软件插件 API。具体 C# 类型和 schema 子集仍待架构评审；本文不表示代码接口已经落地。

## 职责

- 主程序拥有通用工具接口、注册表、会话调度和供应商适配。它枚举已注册工具，将名称、用途说明及参数 schema 组装为供应商无关的 `AiToolDescriptor` 集合，并在创建或配置实时会话时注入 Provider 契约指定的 AI 工具上下文槽位。
- `src/tools/` 项目实现主程序定义的接口，声明一个或多个 AI 工具并处理调用；不依赖具体语音 Provider，不自行拼装供应商格式，也不负责向模型注入描述。
- 实时 Provider 接收工具描述并映射为供应商格式；模型调用转交主程序，执行结果也由主程序返回后再映射为供应商协议响应。Provider 不实现工具业务。

## 注册与业务接口（方案已确认，签名为示意）

每个工具项目公开 `AddXxxAiTools(this IServiceCollection services)`，一次注册本项目的业务依赖、强类型处理器和对应的非泛型调度适配器。`CompositionRoot` 只调用扩展方法，例如 `services.AddCalendarAiTools()`；不登记具体工具类或参数类型，不扫描程序集。主程序从 Service Provider 取得 `IEnumerable<IAiTool>` 建立名称索引；重名在组装时报告错误，不静默覆盖。

```csharp
public interface IAiTool<TArguments>
{
    ValueTask<AiToolResult> ExecuteAsync(
        AiToolCallContext context, TArguments arguments,
        CancellationToken cancellationToken);
}
```

具体工具只实现强类型业务入口，不接收 `JsonElement`、原始 JSON 或参数字典。非泛型 `IAiTool` 供统一调度：公开 `AiToolDescriptor`，接收边界传入的 UTF-8 参数，由公共或生成的适配器绑定为 `TArguments` 后再调用业务接口。工具作者不为每个工具重复编写解析代码。

## 同一参数契约的两个用途

- 工具作者声明参数模型及字段元数据；编译期生成模型可读的参数 JSON Schema，包含稳定字段名、类型、用途、必填性，适用时包含默认值、枚举、范围、长度、单位或格式。主程序把它随工具名和用途注入模型的工具槽位，不让 AI 从 CLR 类型名或示例猜参数。
- 调度适配器依据同一契约校验输入、应用缺省值，并使用源生成的 `JsonTypeInfo<TArguments>` 绑定强类型对象。JSON Schema 的 `default` 是给模型的说明，不会自动填值。缺少必填项、类型或约束错误返回结构化参数错误，不执行工具。显式 `null` 仅在契约允许时接受，不视为省略。
- 示例：参数 `durationMinutes` 表示事件持续分钟数，类型为整数，可省略，范围 1–1440，默认 30。模型看到这些约束；调用省略该字段时处理器收到 `30`，传入 `0` 时处理器不执行。描述与绑定使用同一默认值，不分别维护。
- 工具项目在自己的 `JsonSerializerContext` 登记参数和需要序列化的结果类型，注册的适配器携带对应类型元数据；主程序不维护工具 DTO 清单，也不回退到运行时反射。`SessionId`、`CallId` 和取消令牌由主程序提供，不作为模型填写的参数。

## 调用闭环

1. CompositionRoot 注册内置工具及工具项目的实现，工具名全局唯一；`hang_up` 由主程序实现并保留。
2. 主程序筛选会话可用工具，汇总完整描述集合并注入 AI 工具上下文槽位。描述属于模型输入，不是对话正文或字幕。
3. Provider 将模型调用事件转交主程序；主程序按注册表查找实现，校验会话、参数和重复调用，再执行。
4. 主程序将结果绑定原 `SessionId`/`CallId` 交回 Provider，由 Provider 编码为供应商协议结果。旧会话迟到结果不得进入新会话。
5. `hang_up` 的业务执行及会话收尾由主程序掌握；供应商要求工具响应时按协议返回后收尾，不继续普通回复。

未知工具、无效参数、重复调用、执行错误、超时和取消须有可区分语义。注册表按名称查找，不引入授权或逐次确认。工具执行不得阻塞音频采集与播放；有副作用的调用不得因超时自动重试。

## 待评审

`src/tools/` 按软件集成边界组织，一个项目可实现多个工具。新增能力只增加实现与 CompositionRoot 注册，不按软件名增加主程序或 Provider 分支，不要求独立进程或自行发现协议。接口程序集归属、命名规则、AOT 安全 schema 校验、上下文槽位模型及注册生命周期须评审定稿后再编码。目前没有具体软件工具实现。

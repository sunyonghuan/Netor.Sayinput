# AI 工具接入契约（草案）

本文规定主程序与 `src/tools/` 下工具实现之间的进程内契约。工具是提供给 AI 调用的能力，不是面向用户的独立软件插件 API。具体 C# 类型和 schema 子集仍待架构评审；本文不表示代码接口已经落地。

## 职责

- 主程序拥有通用工具接口、注册表、会话调度和供应商适配。它枚举已注册工具，将名称、用途说明及参数 schema 组装为供应商无关的 `AiToolDescriptor` 集合，并在创建或配置实时会话时注入 Provider 契约指定的 AI 工具上下文槽位。
- `src/tools/` 项目实现主程序定义的接口，声明一个或多个 AI 工具并处理调用；不依赖具体语音 Provider，不自行拼装供应商格式，也不负责向模型注入描述。
- 实时 Provider 接收工具描述并映射为供应商格式；模型调用转交主程序，执行结果也由主程序返回后再映射为供应商协议响应。Provider 不实现工具业务。

## 接口形状（概念草案）

```csharp
public interface IAiTool
{
    AiToolDescriptor Descriptor { get; }
    ValueTask<AiToolResult> ExecuteAsync(
        AiToolCallContext context,
        JsonElement arguments,
        CancellationToken cancellationToken);
}
```

`AiToolDescriptor` 至少包含稳定名称、供模型理解的说明和参数 JSON Schema；调用上下文至少绑定 `SessionId`、`CallId` 与取消令牌；结果表达成功数据或结构化失败。最终类型、schema 表达能力和参数校验责任由评审决定。

## 调用闭环

1. CompositionRoot 注册内置工具及工具项目的实现，工具名全局唯一；`hang_up` 由主程序实现并保留。
2. 主程序筛选会话可用工具，汇总完整描述集合并注入 AI 工具上下文槽位。描述属于模型输入，不是对话正文或字幕。
3. Provider 将模型调用事件转交主程序；主程序按注册表查找实现，校验会话、参数和重复调用，再执行。
4. 主程序将结果绑定原 `SessionId`/`CallId` 交回 Provider，由 Provider 编码为供应商协议结果。旧会话迟到结果不得进入新会话。
5. `hang_up` 的业务执行及会话收尾由主程序掌握；供应商要求工具响应时按协议返回后收尾，不继续普通回复。

未知工具、无效参数、重复调用、执行错误、超时和取消须有可区分语义。注册表按名称查找，不引入授权或逐次确认。工具执行不得阻塞音频采集与播放；有副作用的调用不得因超时自动重试。

## 待评审

`src/tools/` 按软件集成边界组织，一个项目可实现多个工具。新增能力只增加实现与 CompositionRoot 注册，不按软件名增加主程序或 Provider 分支，不要求独立进程或自行发现协议。接口程序集归属、命名规则、AOT 安全 schema 校验、上下文槽位模型及注册生命周期须评审定稿后再编码。目前没有具体软件工具实现。

# WAKE-04 `IWakeWordSpotter` 与 C# 端 KWS 接入

## 目标

按 04 §2.2.1 与 [策划/01](../策划/01-唤醒词关键词生成规范.md) §5，把 sherpa-onnx 1.13.8 的 `KeywordSpotter` 接到采集旁路，命中后投递 `WakeWordDetectedEvent`。加载失败必须降级为仅 PTT，不阻塞启动。

## 前置条件

- WAKE-03 代码已落地（关键词文件生成器）。
- 新增 NuGet 已获授权：`org.k2fsa.sherpa.onnx` 1.13.8，仅主包与随包 RID 运行时。见 [记录/2026-11-28-sherpa-onnx依赖授权](../记录/2026-11-28-sherpa-onnx依赖授权.md)。

## 行为

```mermaid
flowchart TD
    A["组合根启动"] --> B{"注册 IWakeWordSpotter?"}
    B -->|否，本阶段故意不注册| C["采集构造时 wake 为 null"]
    C --> D["KeywordSpottingEnabled 置位也不调用 Accept"]
    B -->|将来注册| E["SherpaWakeWordSpotter.TryCreate"]
    E --> F{"关键词文件非空<br/>且模型文件齐备"}
    F -->|否| G["不可用实例<br/>wake=disabled"]
    F -->|是| H{"new KeywordSpotter 抛异常?"}
    H -->|是| G
    H -->|否| I["可用实例"]
    I --> J["Accept：喂块 → IsReady → Decode"]
    J --> K{"GetResult 非空且取到 @ 后原文"}
    K -->|是| L["Reset 并返回原文"]
    K -->|否| M["返回 null"]
    L --> N["采集经 IPipelineEventIngress.TryPost<br/>投递 WakeWordDetectedEvent"]
```

| 项 | 规则 |
|---|---|
| 采集线程约束 | `Accept` 只做推理与状态读取，无 I/O、无 await；异常全部吞掉并只首次记警告 |
| 命中原文 | 关键词行 `音素 @原文`，取最后一个 `@` 之后并 Trim；库若已给原文则原样返回 |
| 加载参数 | chunk-16 left-64；encoder/joiner 用 int8，decoder 用 fp32；`keywords_score=1.0`；`num_threads=2`；provider `cpu`；阈值取 `wake.threshold` |
| 空块/空文件 | `Accept` 直接返回 null；没有关键词文件时不创建检测器 |
| 投递 | 只用非阻塞 `TryPost`；通道满或关闭返回 false，不重试、不阻塞采集 |
| 现有入队行为 | `KeywordSpottingEnabled` 为真时音频块仍进 VAD 队列。这是既有采集测试锁定的行为，本步不改 |

## 已知与总纲的偏差

| 项 | 现状 | 影响 |
|---|---|---|
| `NumTrailingBlanks` | 代码写 1 | Python 实测用 8；未做 A/B，不改写实测结论 |
| 待唤醒只喂 KWS | 未实现，块同时进 VAD 队列 | 待唤醒态若 PTT 关闭，队列内容不会被切句消费；需在 WAKE-05 与状态机联动时定案 |

## 步骤

| 步骤 | 负责人 | 前置条件 | 操作 | 产出 | 完成条件 | 状态 |
|---|---|---|---|---|---|---|
| 1 核对契约 | 开发 | WAKE-03 代码在 | 对齐 04 §2.2.1 的 `Accept`/`Reset` 语义与回调约束 | 本文件 | 不把未编译写成通过 | 完成 |
| 2 取得依赖授权 | 开发 | 用户明确授权 | 仅允许 `org.k2fsa.sherpa.onnx` 1.13.8 | 授权记录 | 授权项与不授权项写清 | 完成 |
| 3 实现检测器 | 开发 | 步骤 1、2 | 落 `SherpaWakeWordSpotter`、`IPipelineEventIngress`、采集旁路调用 | 下列源码 | 失败降级为不可用实例，不抛给调用方 | 完成 |
| 4 restore 与编译 | 开发 | 用户要求编译 | `dotnet restore` 后 `dotnet build src/Netor.Sayinput.slnx` | 记录中的命令与结果 | 1.13.8 能在 net10.0 上引用 | 未开始 |
| 5 Native AOT 验证 | 开发 | 步骤 4 通过 | 五 RID 各发布一次 | AOT 结果 | 失败则降级为仅 PTT 并写明 | 未开始 |
| 6 集成命中测试 | 开发 | 步骤 4 通过 | 真实关键词文件 + 合成音频，验 KW-AC-3/7 | 集成测试与记录 | 返回中文原文而非音素串 | 未开始 |

## 源码

- `src/Netor.Sayinput.Domain/Abstractions/IWakeWordSpotter.cs`
- `src/Netor.Sayinput.Domain/Abstractions/IPipelineEventIngress.cs`
- `src/Netor.Sayinput.Application/Pipeline/PipelineEventIngress.cs`
- `src/Netor.Sayinput.Application/Pipeline/PipelineChannel.cs`（新增 `TryWrite`）
- `src/Netor.Sayinput.Infrastructure/Wake/SherpaWakeWordSpotter.cs`
- `src/Netor.Sayinput.Infrastructure/Audio/AudioCapture.cs`（旁路调用 `Accept`）
- `src/Netor.Sayinput.Desktop/Composition/CompositionRoot.cs`（只注册事件入口）

## 未执行

- 未 `restore`、未编译、未跑测试。
- 未验证 1.13.8 在 net10.0 上可引用，也未验证五 RID 原生库齐备。
- Native AOT 未验证。
- 未把生成的关键词文件交给 `KeywordSpotter` 实际加载。
- 组合根故意不注册检测器，因此运行时不会拉起本机库。

# 实时音频 Provider 项目骨架与工具边界

## 1. 目的与状态

本文为助理模式实时音频对音频能力提出独立项目骨架，界定实时 Provider 与主程序工具网关的边界。它是待评审的方案，不代表项目、模块编号、依赖或发布结构已经批准，也不代表代码已建立。

上游协议摘要见[实时语音供应商官方文档摘录](./02-实时语音供应商官方文档摘录.md)，会话行为见[助理模式实时双工方案](./01-助理模式实时双工方案.md)。

实时会话标识、帧、背压、挂断及 EOF 已定稿为 [realtime 双工协议 v1](../../../../参考资料/开发接口/语音供应商/05-realtime双工协议.md)。本文原未决项第 2 条已解除；共享协议程序集和工程迁移仍须按本文评审。

2026-12-08 按用户裁定完成播放归属修订（下行播放全部归 Provider 子进程，主程序只管麦克风采集与上行推送），详见[播放归属修订草案](./04-播放归属修订草案.md)与协议 v1 同日变更记录。

## 2. 为什么实时 Provider 独立

现有 ASR Provider 以单向音频上行为主，围绕转写 Partial/Final 和段落收尾设计。实时 S2S Provider 需要持续输入、连续音频输出、字幕、双工期间插话、模型轮次和工具调用生命周期。两者不得共用 ASR 会话协议、帧生命周期或 `SessionEnd` 语义。即便同一供应商可能复用鉴权/HTTP 客户端等底层代码，也必须实现独立、版本化的 realtime 会话协议与能力声明。

- `qianwen-asr` 与现有 `mosslive` 听写能力保持不变。
- 千问和 MOSS 各自建立实时音频 Provider，供应商 wire protocol 互相隔离。
- 主程序经独立 realtime IPC 会话契约消费双向媒体、字幕和工具事件；现有 ASR stdio 帧协议不静默扩展为 S2S。
- 第三方协议适配源码集中在 `src/providers/`；此目录是物理归类，不是新依赖层。运行时产物仍输出至 `speechs/<id>/`。
- Provider 解码/重采样下行音频并在本地播放（待播队列、播放设备、打断清队列、播放回执均为 Provider 内部行为）；主程序只持有麦克风采集设备。

### 实时媒体与控制事件

| 输入或事件 | Provider | 主程序 |
| --- | --- | --- |
| 麦克风音频 | 持续上送；采用上游降噪/回声处理或在适配端处理 | 持有设备，播放期间照常采集；不启动用户 ASR |
| AI 回复 | 下行音频本地入队播放，文字映射同一会话/回复标识上送 | 仅显示 AI 文字；无文字也可正常播放（Provider 侧） |
| 协议打断 | 映射上游打断为内部事件，立即清空本地待播、停止播放、拒收迟到帧，上送 OutputInterrupted | 作废该回复的字幕/展示状态，忽略迟到字幕，不关闭会话，录音继续 |
| 播放参考（可选） | Provider 内部按需处理，不跨 IPC | 主程序不提供播放帧 |

## 3. 工具边界

工具项目实现主程序定义的 AI 工具契约，按[接入草案](../../../../参考资料/开发接口/软件工具/README.md)提供 `AddXxxAiTools` 注册扩展、参数元数据与强类型调用处理器。本轮不接入具体软件。主程序汇总工具描述并注入 Provider 对应的 AI 上下文槽位。

```mermaid
sequenceDiagram
    participant M as 实时模型
    participant P as 供应商实时 Provider
    participant A as 主程序 Application
    participant G as 主程序注册/调度/上下文组装
    participant T as 强类型工具处理器
    A->>G: 汇总 AiToolDescriptor
    G->>P: 注入 AI 工具上下文槽位
    M->>P: 上游 function/tool call
    P->>A: AssistantToolCallEvent
    A->>G: 当前会话和调用校验
    G->>G: 校验参数、应用默认值并按生成元数据绑定
    G->>T: 使用强类型参数执行工具
    T-->>G: 结果
    G-->>A: AssistantToolResult
    A->>P: 同会话工具结果
    P->>M: 供应商协议 tool result
```

主程序定义工具接口与注册表，负责汇总供应商无关的工具描述并注入 AI 工具上下文槽位，同时负责参数契约、超时、取消、去重和调度。`src/tools/` 项目实现工具接口并处理具体软件操作。Provider 只映射描述、转发调用和结果，不实现工具业务。

工具调用请求和结果应至少绑定 `SessionId`、`CallId`、工具名及受限大小的参数/结果。主程序校验活动会话、工具是否存在、参数格式和重复调用；工具完成后将结果交回 Provider，由 Provider 转译为对应供应商消息。

`hang_up` 是主程序内置控制工具。模型发起调用后，主程序验证调用属于当前活动会话，立即使会话代次失效，停止持续音频上行，取消未开始的工具并关闭 Provider 会话，最后回到等待下一次唤醒；下行停播由 Provider 在收到工具结果/关闭时自行执行。挂断后不自动切换听写模式，也不要求模型再生成一轮语音确认。Provider 负责其协议所需的最小工具响应或关闭消息，但不拥有挂断的业务决策和生命周期。

若某供应商协议要求工具结果才能完成当前响应，Provider 可以按协议转发主程序返回的结果；主程序对 `hang_up` 的成功处理仍应终止当前会话，不能因为回传工具结果而继续普通回复生成。

## 4. 候选项目骨架

```text
src/
├─ Netor.Sayinput.Domain/
├─ Netor.Sayinput.Application/
├─ Netor.Sayinput.Infrastructure/
│  └─ Realtime/RealtimeProviderProcessHost.cs
├─ Netor.Sayinput.Desktop/
├─ providers/                                   # 第三方 Provider 源码归类
│  ├─ Netor.Sayinput.Providers.QwenRealtime/
│  ├─ Netor.Sayinput.Providers.MossLiveRealtime/
│  ├─ Netor.Sayinput.Providers.QianwenAsr/       # 现有项目，搬迁另行评审
│  ├─ Netor.Sayinput.Providers.Mosslive/         # 现有项目，搬迁另行评审
│  └─ Netor.Sayinput.RealtimeProtocol/           # 仅确需独立共享 DTO 时新增
├─ tools/                                       # 外部软件工具项目；一项目可提供多项工具
└─ tests/
   ├─ Netor.Sayinput.Application.Tests/
   └─ providers/
      ├─ Netor.Sayinput.Providers.QwenRealtime.Tests/
      └─ Netor.Sayinput.Providers.MossLiveRealtime.Tests/
```

`src/providers/` 仅改变源码物理位置，不改变程序集名称、依赖方向或发布契约。现有工程迁移前需核对 `.sln`、项目引用、测试、CI、脚本、发布路径及文档链接，不在此方案中直接移动。保持 `speechs/<id>/` 为运行时分发位置。


### 4.1 项目职责与依赖

| 项目 | 职责 | 依赖边界 |
| --- | --- | --- |
| `Netor.Sayinput.Domain` | 供应商无关的实时会话、双向媒体、字幕、工具事件模型 | 不引用其他项目，不含 `Process`、网络 SDK 或文件系统 |
| `Netor.Sayinput.Application` | 助理会话编排、工具接口与注册/执行、描述汇总及上下文注入 | 只引用 Domain；内置工具在主程序；工具项目实现主程序接口 |
| `Netor.Sayinput.Infrastructure` | Provider 子进程与 realtime IPC、主进程麦克风采集 | 实现 Domain 端口；由 Desktop CompositionRoot 注册 |
| `Netor.Sayinput.RealtimeProtocol` | 仅在跨进程共享程序集确有必要时承载版本化实时 IPC DTO/帧与 JSON 元数据 | 只依赖 BCL；无供应商消息和工具实现；不复用 ASR wire contract |
| Qwen/MOSS Realtime Provider | 各自 S2S 上游协议、鉴权、双向媒体与事件映射、Provider CLI | 不依赖 Application/Desktop；本地播放下行音频，持有播放设备；不访问麦克风 |
| Provider CLI | 音色列表/校验、连接与实时会话测试，结构化输出和退出码 | 由 manifest 声明；密钥从配置/安全环境读取，不输出密钥 |
| Provider 测试项目 | 协议映射、CLI、生命周期及 AOT 序列化测试 | 可通过 CLI 黑盒验证；真实供应商测试显式标记 |

依赖方向继续遵守 `Desktop → Application → Domain`。Provider 作为独立可执行适配端，不得反向引用 Application。主程序只持有麦克风；Provider 将上游音频解码/重采样后本地播放，下行 PCM 不跨 IPC。新增 JSON 类型显式登记源生成 `JsonSerializerContext`。

## 5. 发布、发现与音色 CLI

实时 Provider 使用独立 manifest/能力声明和 ID，与 ASR Provider 并列发现。manifest 声明音频方向/格式、字幕、打断、工具调用、模型及 CLI 命令。每个 Provider 至少提供：

- `voices`：返回供应商 `voiceId`、显示名、语言/变体及可用能力；不支持动态拉取的 Provider 可返回官方静态目录并标注来源/时间，不能伪造供应商映射。
- `voice validate --voice-id <id>`：在当前模型/配置上下文校验 ID，可采用无计费校验时优先；结果返回实际支持与否及诊断码。
- `test connection`：校验配置、凭据和连接能力。
- `test conversation`：执行明确标记可能计费的最小实时双工测试，并报告上下行音频、AI 回复文字及所收到的协议事件。CLI 在 Provider 侧本地设备直接试播，并在 JSON 结果中报告播放成功与否与实际播放时长；CLI 与 serve 应共用同一播放实现。

CLI 输出采用版本化 JSON schema，退出码由通用 `ProviderCliRunner` 映射；设置页只展示 Provider 返回的映射，并允许直接输入不透明 `voiceId` 后调用 CLI 校验。选择项和手填项统一保存 `voiceId`，主程序不维护供应商音色枚举或跨供应商自动映射。

源码项目置于 `src/providers/`，发布仍按现有 `speechs/<id>/` 五 RID、Self-Contained + Native AOT 契约产出。实时媒体/控制与工具调用使用独立版本化 realtime IPC；ASR stdio 契约不因复用 Provider CLI 而改变。

## 6. 验收与未决项

- Provider 进程无法访问主程序工具实现或麦克风设备；播放设备归 Provider。
- Provider CLI `voices` JSON 与 `voice validate` 结果可供设置页无供应商硬编码消费。
- `voiceId` 切换 Provider 时不静默改写；无效 ID 的错误由 CLI 清晰返回。
- Provider 负责播放下行流、清理待播队列和停止播放设备；主程序只负责采集与上行。
- 未知工具、无效参数、超大参数、重复 CallId、过期 SessionId 均由主程序处理；这些是协议/业务正确性校验，不定义调用权限或用户确认策略。
- 挂断、断线、协议错误和超时均有主程序资源回收路径。
- CLI 与诊断不输出 API Key/Authorization，不记录敏感音频/参数。
- 实时协议与 ASR 协议各自测试，不能以 ASR CLI 或帧测试代替实时双工验收。

仍需单独评审：

1. `src/providers/` 迁移现有 Provider 项目的文件映射及解决方案/脚本影响。
2. ~~realtime IPC 的独立进程模型、帧格式、背压和版本协商~~ 已定稿，见 realtime 双工协议 v1。
3. CLI 的精确命令参数、输出 DTO、退出码和 manifest 表达；应兼容既有 `provider models` 等 ASR 命令。
4. 千问/MOSS 音色是否可通过 API 动态列出，还是需维护有来源的静态目录；官方协议核验和账号实测决定。
5. 模型/音色组合校验是否免费、是否产生计费，以及 `test conversation` 的最小真实调用。
6. 新增模块编号、FR 登记、解决方案文件及 CI/AOT 发布矩阵调整。

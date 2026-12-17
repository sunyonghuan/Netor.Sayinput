# ADR-S5｜实时会话的取消粒度与终态一致性

2026-12-18 · 0.3.0 · 架构师 · **提案，待评审**。补充 [S5-A 迁移方案](05-冻结契约与迁移方案.md)，不改变 [总纲 04](../../../../项目总纲/策划/04-模块详细设计.md) 或 [realtime v1](../../../../参考资料/开发接口/语音供应商/05-realtime双工协议.md)。[S5 执行条件](../执行/01-实时会话架构执行步骤.md)尚未满足。

## 决策与理由

**保留 v1；请求按回复取消，通知按实际被中断的轮次处理。** 仅允许用户明确选择的作用范围，不能把“停止这一轮”悄悄扩大到整条回复或会话。

一个 response 可包含多个 turn。`src/Netor.Sayinput.Infrastructure/Realtime/RealtimePayloads.Upstream.cs` 的 `InterruptOutputPayload` 只有 `sessionId`、`responseId`。如果用户看到 A 时点击停止，Provider 收到命令前可能已切到同回复的 B。即使宿主发送前检查 A 仍活动，也不能证明接收时仍是 A。`0x94` 带 turnId 是事后通知，不是事前条件。因此 S5-A 中“定向”在 v1 请求侧仅指 response。

| 备选 | 兼容性与代价 | 裁决 |
|---|---|---|
| v1 明示停止回复 | 不改 DTO；同回复内不能只停 A、保留 B | 推荐。只提供回复级操作，不能证明按回复隔离的旧端禁用此操作 |
| v1 偷加可选 turnId | 旧端可能忽略字段并停掉 B，收到通知时已无法挽回 | 拒绝 |
| 新版本强制比较目标轮次 | 双端需升级、协商版本、定义过期结果并验证旧端拒绝 | 若必须单轮取消，先修订总纲和公开协议再实施；未获批准 |

## 契约边界

```mermaid
sequenceDiagram
    actor U as 用户
    participant A as Application 单写者
    participant H as Infrastructure 宿主
    participant P as Provider
    participant D as 播放设备
    A->>H: 固定会话快照并登记等待器
    H->>P: 进程就绪后交写泵 0x10
    alt 同代 Ready 在总预算 5 秒内到达且能力合法
        P-->>H: 0x91 Ready
        H-->>A: 提交活动态与有效能力
        alt 用户停止回复 R1
            U->>A: 停止回复 R1
            A->>H: 校验会话与回复仍有效
            H->>P: 0x14 sessionId 和 R1
            alt R1 仍在输出
                P->>D: 废代并清停 R1 的输出
                P-->>H: 0x94 R1 实际轮次 explicitCancel
                H-->>A: 作废匹配轮次的预览
            else 已换到 R2
                P->>P: 不触碰 R2 不虚构中断
            end
        else 上游打断
            P->>D: 清停被打断轮次
            P-->>H: 0x94 upstreamInterrupted
            H-->>A: 仅更新对应轮次 不回送取消
        end
    else 到期或失败
        H-->>A: 锁定首因 不开放媒体
        H->>P: 通道可写且已开时请求关闭
    end
    H-->>A: Closed 或断流触发一次终结
```

图中终结发生在会话实际结束时，**停止回复本身不关会话、不停上行**。`0x94` 不是每条命令必有的 ACK；无通知不能显示“已停播”，也不能重试到其他目标。Provider 在同一串行操作内比较归属、废代并隔离设备队列；不支持定向上游取消时不得对新回复发无目标取消。实时设备、参考和 MOSS 实播回执留在 Provider；普通 TTS 仍由应用播放。`ResponseDone`、字幕 final 和写设备成功均不代表播放完成。

| 数据或接口 | 身份与不变量 |
|---|---|
| 会话 | 进程代次与 sessionId 联合校验；模式、槽位、音色、输入输出初值开会话时固定。保存下次生效，撤权立即停止相关外发，不自动换供应商 |
| 输出 | 会话下按 responseId、turnId 隔离；Provider 内部另校验播放代次和 chunkId。迟到中断只命中原键；同键重复无副作用，不清其他轮或听写 |
| Caption `0x93` | 每轮 seq 从 0 递增，快照替换而非拼接；只收更高序号，跳号不等待。final 只提交一次且封口；中断后拒绝迟到字幕，已提交终稿不重复投递为新事实 |
| 终态 | `Failed` 锁首因，等待 `Closed`；直接 `Closed` 也有效。EOF 结束本地等待，不伪造线帧。关闭先撤业务，保留收尾键；计时、旧代和重复终帧不得重结算 |

沿用[事件契约](04-事件契约.md)：Domain 定义端口，Application 独占裁决，Infrastructure 映射帧，Desktop 经 CompositionRoot 装配。可靠记录按 eventId 确认；UI 只按提交版本重读，不能用 Caption.seq 确认终态。PCM、凭据、字幕正文不进入广播或日志。

## 兼容、迁移与验收

```mermaid
flowchart TD
    M{manifest 声明 v1} -->|否| X[启动前禁用]
    M -->|是| O{Open 版本为 1}
    O -->|否且会话标识合法| E[Failed 2005 后 Closed 不连接上游]
    O -->|是| R{Ready 合法且未到截止点}
    R -->|否| F[启动失败并收尾]
    R -->|是| C[按 inputAudio 和 outputAudio 限制方向]
    C --> T{操作要求只停一个 turn}
    T -->|是| N[提示 v1 不支持 不发取消]
    T -->|否| B{已验证回复隔离且目标有效}
    B -->|是| S[允许停止指定回复]
    B -->|否| D[禁用该操作 保留独立挂断入口]
```

Ready 的两个键必须为布尔值，不能把缺项当 false；未知键不证明取消能力。**能力键已裁定（S5-D A）：以代码事实与协议为准，为两键 `inputAudio`/`outputAudio`**（协议 L91–98；`src/Netor.Sayinput.Infrastructure/Realtime/RealtimePayloads.Downstream.cs:33–45`）。总纲 L1216 的「四布尔键」是过期措辞，更正待基线维护人知情后授权，本 ADR 与 [S5-A](./05-冻结契约与迁移方案.md) §6 不改总纲文件；`assistant.enabled`（工作模式开关）与 `provider.active.*`（槽位）**均不是能力键**。回复隔离证据来自宿主与 Provider 配对验收，不新增 manifest 字段。无证据不放行；回退仅用已验证组合。不改配置、数据库或 JSON schema。若升级，须核对 `RealtimeJsonContext.cs` 与双端源生成类型、集合根及嵌套对象，验证往返和各 RID AOT 运行。

| 待验证场景 | 通过条件 |
|---|---|
| 同回复 A 切 B；不同回复 R1 切 R2 | 单轮请求发送 0 帧；延迟 R1 取消不清 R2、不影响其设备消费和字幕 |
| 上游中断与重复显式停止交错 | 同轮清停一次，无回显循环；上行持续；迟到 final 不恢复预览 |
| 旧端、过期 Ready、Failed 后 Closed 再 EOF | 不兼容不建连；5 秒正点按超时；同键启动与终结各结算一次 |
| MOSS A 尾 400 B、B 为 960 B | 分别消费 400、960 有效字节，补零不计，各完成一次；不得混轮 |

**冻结门槛**：产品确认回复级停止是否足够；若必须按 turn 取消，本案不满足该要求，进入新版协议评审。另须完成 S2 原型验收、解除 [S4 J-01](../记录/S4-双管道实测.md) 并补真机证据。已裁定项：A 能力键（两键 `inputAudio`/`outputAudio`）与 B C-15 适用范围（仅 ASR stdio 文本下行）按 [S5-A](./05-冻结契约与迁移方案.md) §5、§6 执行，总纲 L1216、04:1607、02:310 的措辞更正待基线维护人知情后另办。**仍待用户/产品确认**：C 非挂断缺 Closed 的 6 s 统一封顶（建议采用、待签字）、D 设备消费水位作完成门槛（建议 0.3.0 不采用，只记已知限制），退化记录见 S5-A §11。**本 ADR 与 S5-A 均为提案状态，S5 尚未整体冻结**；设计评审不替代运行验证。

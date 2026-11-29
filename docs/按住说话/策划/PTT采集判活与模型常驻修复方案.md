# PTT 采集判活与模型常驻修复方案

> 本方案落地总纲已定稿但代码未跟上的需求：FR-PTT-09（模型常驻，P0）、FR-AUDIO-09（采集常驻，P1）、03 §6.1（按下判活流程）。
> 目标：修复「按住说话卡正在说话」的根因，使 PTT 全链路（按下→采集→VAD→转写→整理→回填）可靠走通。

## 1. 背景与症状

- **现象**：快捷键能唤起面板，但说话后无任何响应，界面持续停留「正在说话」。
- **日志证据（2026-11-29 17:42 会话）**：`PttPressed` 使 `Sleeping→Warming`，`WarmupCompleted` 使 `Warming→Listening`，`OpenGate(true) released=False drained=0 IsSpeaking=True`；按住 6.31 秒期间**零** `SegmentReadyEvent`，松开后 `Polish failed: no text`、`Inject: no content`。
- **对照**：14:06 历史日志曾出现 `SegmentReadyEvent` 并成功转写，证明采集/VAD 链路曾工作；14:37、17:42 两次均无段产出。

## 2. 根因（代码确证）

### 缺陷 1：采集只启动一次，按下不判活、假死不可自愈

- 状态机在 `Bootstrapping→Sleeping`（`TransitionTable.cs:54`）发唯一一次 `StartAudioCaptureEffect`，并 `SetAudioCaptureRunning(true)`。
- PTT 按下转移 `Sleeping→Warming`（`TransitionTable.cs:71-77`）只发 `StartWarmupEffect`；预热完成 PTT 源（`TransitionTable.cs:112`）只发 `OpenPttGateEffect(true)`。**整条 PTT 路径从不重启采集。**
- `PipelineEffectExecutor.StartCaptureAsync`（`PipelineEffectExecutor.cs:188-199`）本有判活 `if (!_capture.IsRunning) StartAsync()`，但因上述原因在 PTT 路径上永远不被调用。
- **假死源**：`WindowsWasapiAudioSource.Run`（`WindowsWasapiAudioSource.cs:93-115`）只 catch `OperationCanceledException`。任何非取消异常（设备拔出、COM 异常、独占冲突）使采集线程静默崩溃退出，但 `_running` 无 `finally` 复位，恒为 `true` → `IsRunning` 假死 → 判活失效 → 永不重启 → 无音频流入 → 无段 → 卡死。

### 缺陷 2：模型空闲被卸载，按下才预热吞字

- FR-PTT-09 要求「模型默认常驻，空闲不卸载」；`PttOptions.KeepModel` 已默认 `true`（`PttOptions.cs:16`）。
- 但 `Listening` 的 `IdleTimeoutEvent` 转移（`TransitionTable.cs:179-181`）**无条件**发 `UnloadModelEffect`，无视 `KeepModel`。
- 结果：空闲后模型被卸载，下次按下需重新预热，首段音频在预热窗口内丢失（吞字）。

### 缺陷 3：启动/模型加载全程无语音播报

- 03 §6.1 H2 要求采集启动失败「语音提示 麦克风打不开」；§2 启动流程要求加载反馈。
- 现状：`SpeakEffect` 只在唤醒路径用（`TransitionTable.cs:87、113`）；启动预热完成（Startup 源，`TransitionTable.cs:114`）返回空效果集，PTT 源只开闸不播报。

## 3. 修改方案（按流程，不做直写补丁）

### A. 采集判活与重启（缺陷 1）— 落地 03 §6.1 G→H

1. **状态机 PTT 按下转移**（`Sleeping→Warming`，`TransitionTable.cs:71-77`）：在发 `StartWarmupEffect` 前，按 §6.1 判断采集流是否在跑。实现上让 PTT 路径在采集未跑时也发 `StartAudioCaptureEffect`（幂等，`StartCaptureAsync` 内部已判活）。
2. **预热完成 PTT 源**（`TransitionTable.cs:112`）：开闸前确保采集已启动。将 `OpenPttGateEffect(true)` 之前补 `StartAudioCaptureEffect`，由 `StartCaptureAsync` 的 `IsRunning` 判活保证幂等。
3. **修复假死**（`WindowsWasapiAudioSource.Run`）：增加 `catch (Exception)` 记录日志，并用 `finally` 在锁内将 `_running` 置 `false`，使 `IsRunning` 反映真实状态，下次判活能触发重启。
4. 其他平台采集源（`AlsaAudioSource`、`CoreAudioQueueSource`）同样核对 `Run` 的异常复位，保持一致。

### B. 模型常驻固化（缺陷 2）— 落地 FR-PTT-09

1. `Listening` 的 `IdleTimeoutEvent` 转移（`TransitionTable.cs:179-181`）：`KeepModel=true` 时不发 `UnloadModelEffect`，只发 `ClearBufferEffect`。
2. `KeepModel` 语义已在 `PttOptions` 注释固化（`KeepModel=false` 时 `IdleUnloadSeconds` 生效）。状态机需能读取 `KeepModel`：通过转移效果选择器读取注入的配置快照。
3. 催办专属卸载（`AppStateMachine.NagUnloadEffects`，`AppStateMachine.cs:112-116`）属催办语义，不在 `KeepModel` 管辖范围，保持现状。

### C. 启动播报补齐（缺陷 3）

1. **启动预热完成**（Startup 源，`TransitionTable.cs:114`）：补 `SpeakEffect`，文案与唤醒路径一致「模型加载完成，可以开始说话了。」（复用既有提示音，不新增文案）。
2. **采集启动失败**：按 §6.1 H2，在 `StartCaptureAsync` 失败路径语音提示「麦克风打不开」。文案复用既有播报通道，具体落点以实现时最小侵入为准。
3. PTT 预热完成保持开闸不播报（避免打断说话），仅修采集判活。

### D. 预录实测

修复后实测按住说话，验证按下不漏前 300ms（`ptt.prerollMs`），并验证 VAD→转写→整理→回填完整链路。

## 4. 改动文件清单

| 文件 | 改动 |
| --- | --- |
| `Application/StateMachine/TransitionTable.cs` | PTT 按下与预热完成补采集启动；IdleTimeout 按 KeepModel 条件卸载；Startup 源补播报 |
| `Application/StateMachine/AppStateMachine.cs` | 如需，暴露采集/配置读取以支持条件转移 |
| `Infrastructure/Audio/WindowsWasapiAudioSource.cs` | Run 异常捕获 + finally 复位 `_running` + 记日志 |
| `Infrastructure/Audio/AlsaAudioSource.cs`、`CoreAudioQueueSource.cs` | 核对并统一异常复位（如适用） |
| `Application/Pipeline/PipelineEffectExecutor.cs` | StartCaptureAsync 失败语音提示（按 §6.1 H2） |
| `Application.Tests`、`Infrastructure.Tests` | 新增/更新转移单测与采集源复位测试（硬约束第 6 条） |

## 5. 验收标准

1. `KeepModel=true`（默认）时，实测 60s 空闲无模型卸载（对照 FR-PTT-09）。
2. 模拟采集线程崩溃后，按下 PTT 能自动重启采集并出字（假死自愈）。
3. 启动完成后有「模型加载完成」语音播报。
4. PTT 全链路：按下→说话→松开→整理→回填，实测通过，不漏前 300ms。
5. 状态机新增/修改的转移均有单元测试；构建 0 警告 0 错误，全量测试通过。

## 6. 待确认与风险

- 采集启动失败的「麦克风打不开」播报，若现有提示音通道无对应 Cue，以实现时最小新增为准，**不引入 WebView2/不阻塞采集线程**（硬约束 1、4）。
- 模型常驻使内存常驻上升，对照 08 PT-09「常驻内存 ≤ 旧版 60%」基线复测。

### 触发即开闸（首字修订）

有效按下或命中唤醒词时立即放行后续音频。采集判活不得复位已经打开的闸门。模型未就绪时保存本次会话的语音段，就绪后按采集顺序转写。松开时完成尾段，预热失败时关闭闸门并清理本次暂存。

启动自检通过后默认预热并常驻模型。用户说“小月”，听完“我在”或“我来了”后开始口述。播报期间沿用现有回声保护。

验收覆盖热模型、冷模型和预热中松开。用含已知首音节的固定样本检查触发后前 300 ms，并分别实测按下即说、唤醒应答播完后开始口述。

切句器在已开闸音频内滚动保留最近 ptt.prerollMs 的样本，人声成立时补回起声。松键清除本轮预录。

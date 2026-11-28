# T3.1–T3.3、T3.6–T3.8 HTTP 路径

## 目标

按 04 §2.1、§2.1.1、§4.1、§4.2、§5.1、§5.3、§5.4 和 06 §4、§5.2，先落地不依赖新 NuGet 的推理代码。进程内 GGUF 宿主继续等 LLamaSharp 授权。AOT 与真实模型联调不在本步。

## 边界

- 不添加 LLamaSharp 或其他新包。
- 组合根不注册 `IAsrEngine`、`IPolishEngine`。默认引擎仍是进程内，不能在启动时拉起 llama-server。
- 不把未编译、未联调写成通过。
- HTTP 探测到的 CUDA/Vulkan 动态库不写回 `asr.backend`。外部 llama-server 的后端由那个可执行文件自己决定。

## 步骤

| 步骤 | 负责人 | 前置条件 | 操作 | 产出 | 完成条件 | 状态 |
| --- | --- | --- | --- | --- | --- | --- |
| 1 契约 | 开发 | 04 §2.1 可读 | 落地 `IAsrEngine`、`IPolishEngine`、`IInferenceHost` 与异常、状态 | Domain 抽象 | 签名与总纲一致；文本请求带用途，避免 LoRA 串味 | 完成 |
| 2 HTTP 引擎 | 开发 | 步骤 1；不新增包 | 实现 WAV、chat JSON、探活、子进程、转写与整理 | Infrastructure/Inference | 单飞；转写 scale 全 0；短输入与长度守卫在引擎内 | 完成 |
| 3 进程内外壳 | 开发 | 步骤 1 | 外壳委托宿主；不提供宿主实现 | `InProcessAsrEngine`、`InProcessPolishEngine` | 明确未接入 LLamaSharp | 完成 |
| 4 后端探测 | 开发 | 06 §5.2 | 只判断动态库能否加载 | `ComputeBackendProbe` | 不校验驱动版本，不改 HTTP 标签 | 完成 |
| 5 编译与联调 | 开发 | 用户要求编译，且 llama-server 与模型可用 | restore / build，再对固定样本打 HTTP | 记录中的命令与结果 | 未跑的不写成通过 | 未开始 |

步骤 5 的解除条件：用户明确要求编译或联调。当前按「AOT 验证和真实测试放最后」不做。

## 已落地行为

- 已有 `/health` 返回成功时复用，不重复启动，卸载时也不结束那个进程。
- 自己启动的进程：每 300 毫秒探活，120 秒超时；失败、取消或进程退出都回到 `Unloaded`，并结束自己启动的进程。
- 转写预填 `language {asr.language}<asr_text>`。置信度是正文 logprob 的平均值再取 exp；没有 logprob 则为 null。
- 整理提示词缺失或为空时告警并失败，不改用另一套提示词。
- `polish.loraDir` 只有目录名时，按 07 §5.1 解析到 `models/<loraDir>`。
- 提词在引擎未就绪时返回空串。extract LoRA 不存在时，若 multi 存在则用 multi 的 scale，避免全 0 锁死在 ASR。

## 明确不做

- 不实现 LLamaSharp 加载、mtmd 编码、显存释放。
- 不把 HTTP 引擎注册进组合根。
- 不运行 llama-server，不测准确率和延迟。

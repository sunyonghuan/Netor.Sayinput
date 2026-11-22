namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 全局运行状态。枚举值对应 03-工作流程设计.md 的 12 个状态，
/// 顺序即启动 → 运行 → 收尾的生命周期。
/// </summary>
public enum AppState
{
    /// <summary>启动引导：环境自检、资源初始化。</summary>
    Bootstrapping = 0,

    /// <summary>降级：运行环境缺件，禁用输入，等待补齐后重启。</summary>
    Degraded = 1,

    /// <summary>休眠：常驻后台，等待 PTT / 唤醒词。</summary>
    Sleeping = 2,

    /// <summary>预热：模型加载中，音频旁路只送 KWS。</summary>
    Warming = 3,

    /// <summary>聆听：采集与 VAD 切句，等待人声。</summary>
    Listening = 4,

    /// <summary>转写：一句送入 ASR 推理。</summary>
    Transcribing = 5,

    /// <summary>整理：转写原文送入本地 LoRA 整理。</summary>
    Polishing = 6,

    /// <summary>回填：把整理结果注入前台输入框。</summary>
    Injecting = 7,

    /// <summary>提醒：进入提醒创建 / 编辑会话。</summary>
    Reminding = 8,

    /// <summary>催办聆听：催办播报后的应答聆听。</summary>
    NagListening = 9,

    /// <summary>停止：收尾，释放资源。</summary>
    Stopping = 10,

    /// <summary>故障：未捕获异常兜底，写转储。</summary>
    Faulted = 11,
}

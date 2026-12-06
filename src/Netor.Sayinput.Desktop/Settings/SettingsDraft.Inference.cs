using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置草稿的推理开关部分。单独成文件是因为 <c>SettingsDraft.cs</c> 已接近 400 行上限。
/// </summary>
public sealed partial class SettingsDraft
{
    private bool _asrWarmupOnStart = true;
    private bool _asrAllowLocalFallback = true;
    private bool _asrStreamingPreview = true;
    private bool _asrStreamingTranscribe;

    /// <summary>启动时是否预热模型。关掉后首次按键会现加载，用户可自行决定。</summary>
    public bool AsrWarmupOnStart
    {
        get => _asrWarmupOnStart;
        set => SetField(ref _asrWarmupOnStart, value);
    }

    /// <summary>
    /// 供应商不可用时是否回落进程内推理。只在「语音供应商」引擎下显示。
    /// 默认开启：供应商一时连不上仍能说话。只想用线上的人该关掉，避免本地大模型被悄悄加载。
    /// </summary>
    public bool AsrAllowLocalFallback
    {
        get => _asrAllowLocalFallback;
        set => SetField(ref _asrAllowLocalFallback, value);
    }

    /// <summary>已选用语音供应商时才需要这个开关。</summary>
    public bool IsProviderInference => AsrEngine == AsrEngineKind.Provider;

    /// <summary>
    /// 实时预览：把供应商的中间结果作为未定稿草稿显示在面板上。
    /// 只影响预览层，不改变终稿与整理链路；关掉后回到整句说完再出字。
    /// </summary>
    public bool AsrStreamingPreview
    {
        get => _asrStreamingPreview;
        set => SetField(ref _asrStreamingPreview, value);
    }

    /// <summary>
    /// 按住说话期间就建连推流（语音识别/策划/02）。默认关闭。
    /// <para>
    /// 与 <see cref="AsrStreamingPreview"/> 是两个旋钮：这个决定「早不早开始识别」，
    /// 那个决定「识别中途的字上不上屏」。两者都开时草稿来自同一条会话。
    /// </para>
    /// </summary>
    public bool AsrStreamingTranscribe
    {
        get => _asrStreamingTranscribe;
        set => SetField(ref _asrStreamingTranscribe, value);
    }

    /// <summary>把推理部分写回配置。与 <see cref="SettingsDraft.cs"/> 的 ToOptions 配套。</summary>
    private AsrOptions ApplyAsrDraft(AsrOptions baseline) => baseline with
    {
        Backend = _asrBackend,
        DeviceId = string.IsNullOrWhiteSpace(_asrDeviceId) ? null : _asrDeviceId,
        CpuThreads = ClampInt(_asrCpuThreads, 0, Environment.ProcessorCount),
        Engine = _asrEngine,
        WarmupOnStart = _asrWarmupOnStart,
        AllowLocalFallback = _asrAllowLocalFallback,
        StreamingPreview = _asrStreamingPreview,
        StreamingTranscribe = _asrStreamingTranscribe,
    };
}

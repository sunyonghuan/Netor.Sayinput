using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>下拉和热键的显示名。设备枚举拿到的是端点 ID，这里只负责给人看的文字。</summary>
public static class SettingLabels
{
    public const string SaveSucceededTitle = "保存成功";
    public const string OnlineBaseUrlRequired = "选线上整理时必须填写 Base URL。";
    public const string OnlineBaseUrlInvalid = "Base URL 必须是完整的 http 或 https 地址，且不能带查询参数。";
    public const string OnlineApiKeyRequired = "选线上整理时必须填写 API Key。";
    public const string OnlineBaseUrlHint = "末尾是否要 /v1 取决于服务商。OpenAI 官方为 https://api.openai.com/v1，不填 /v1 会自动补上。";
    public const string OnlineModelHint = "可从下拉里搜索选择，也可切到手填输入服务商文档里的模型名。";
    public const string OnlineModelPlaceholder = "选择或搜索模型";
    public const string OnlineModelEmptyText = "没有匹配的模型";
    public const string OnlineModelToggleEntry = "切换手填 / 从列表选";
    public const string OnlineModelsNeedConfig = "先填好 Base URL 和 API Key，再拉取模型。";
    public const string OnlineModelsFetching = "正在拉取模型列表…";
    public const string OnlineModelsFetch = "拉取模型列表";
    public const string OnlineModelsEmpty = "接口返回了空列表，请确认 Base URL 指向的是不是 OpenAI 兼容服务。";
    public const string SaveFailedGeneric = "保存失败，请重试。";
    public const string DefaultDevice = "默认设备";

    // ── 助理模式（设置页「模式」卡片） ────────────────────────────────

    /// <summary>助理会话空闲自动挂断输入行的标题。</summary>
    public const string AssistantIdleHangUpTitle = "空闲自动挂断（秒）";

    /// <summary>助理会话空闲自动挂断输入行的说明。</summary>
    public const string AssistantIdleHangUpHint = "会话中连续这么久没有说话也没有回复就自动挂断（5–600 秒）";

    // ── 试听（设置页「播报」卡片） ────────────────────────────────

    /// <summary>试听输入框的默认文字。要有停顿和高低变化，否则听不出语速与音色差异。</summary>
    public const string PreviewDefaultText = "你好，我是小月。这段声音就是之后的播报音色。";

    public const string PreviewHint = "按当前语速与后端试听。用的是编辑中的参数，不需要先保存。";

    public const string PreviewButton = "试听";

    public const string PreviewButtonBusy = "播放中…";

    /// <summary>合成失败、后端全挂或没有可用音色时显示。必须与“正在播放”区分开。</summary>
    public const string PreviewFailed = "没有出声：当前后端合成失败，已记日志。请换后端或检查网络。";

    /// <summary>
    /// 出声成功后必须回报“实际用的是哪个后端”。
    /// 合成链会按配置降级，用户选了 CrossPlatform 而机器上没装 espeak-ng 时，
    /// 实际出声的仍是在线直连——不报实际后端，用户会以为选项没生效。
    /// </summary>
    public static string PreviewSpoke(string backend) =>
        "已出声，实际使用：" + BackendName(backend) + "。";

    /// <summary>把合成器的实际后端名译成界面文字。未知值原样返回，便于发现新后端。</summary>
    public static string BackendName(string backend) => backend switch
    {
        "Edge" => "在线直连（微软朗读）",
        "Http" => "自建合成服务",
        "WindowsSapi" => "Windows 系统语音",
        "Espeak" => "espeak 本地合成",
        "Say" => "macOS say",
        "" or "None" => "无（没有后端出声）",
        _ => backend,
    };

    public const string PreviewDisabled = "没有出声：播报开关已关闭。请先打开「启用播报」。";

    public const string PreviewEmptyText = "请先输入要试听的文字。";

    /// <summary>系统一个录音端点都没有时，输入设备行下方要明确说出来，否则下拉里只剩「默认设备」看不出异常。</summary>
    public const string NoInputDevice = "没有检测到麦克风。请接上麦克风后点“重新检测”。";

    /// <summary>有设备，但系统没给出默认端点：只能手动选，不能跟随系统。</summary>
    public const string NoDefaultInputDevice = "系统未指定默认录音设备，请手动选择一个。";

    public const string RescanDevices = "重新检测";
    public const string BackendDefaultDevice = "后端默认设备";

    /// <summary>
    /// 发行版标识。用户在下载页面对两个同名包时，首先要能确认自己装的是哪一卷：
    /// 线上版的「进程内推理」选项根本没东西可加载。
    /// </summary>
    public static string EditionLine(string displayName, bool hasLocalRuntime) =>
        hasLocalRuntime
            ? $"本次安装：{displayName}（含本地推理运行时）"
            : $"本次安装：{displayName}（不含本地推理运行时）";

    /// <summary>线上卷里把引擎选回进程内会直接报错，这里提前说清该选什么。</summary>
    public const string EditionWithoutLocalRuntime =
        "本安装不含本地推理运行时：转写请选「语音供应商」，整理请选线上。";

    public const string GpuInventoryLoading = "正在读取显卡型号和显存…";
    public const string GpuInventoryEmpty = "未探测到可用的推理显卡。";
    public const string ActiveInferenceExternal = "当前引擎：外部 HTTP 服务";

    /// <summary>
    /// 引擎选的是进程内，但本次启动没有创建进程内宿主（启动时引擎是供应商或 HTTP）。
    /// 只能重启后生效，不能显示成「外部 HTTP 服务」。
    /// </summary>
    public const string ActiveInferenceInProcessPending = "当前引擎：进程内（本地模型尚未加载，重启后生效）";
    public const string ActiveInferenceNotReady = "当前模型尚未就绪";
    public const string ActiveInferenceProviderPending = "当前引擎：语音供应商（尚未选用具体供应商，转写会回落进程内）";

    /// <summary>已选用供应商时的生效说明。参数：供应商 id。</summary>
    public static string ActiveInferenceProvider(string providerId) =>
        "当前引擎：语音供应商。所选 " + providerId + " 不可用时，转写自动回落进程内推理。";

    /// <summary>已选供应商、但回退已关闭：所选供应商不可用时直接报错，不回落进程内。</summary>
    public static string ActiveInferenceProviderNoFallback(string providerId) =>
        "当前引擎：语音供应商。所选 " + providerId + " 不可用时直接报错，不会回落到进程内推理。";

    /// <summary>未选供应商、且回退已关闭：转写会直接报错，不回落进程内。</summary>
    public const string ActiveInferenceProviderPendingNoFallback =
        "当前引擎：语音供应商（尚未选用具体供应商，回退已关闭，转写会直接报错）";

    // ── 推理宿主释放（01-工作模式与推理引擎 §4.3）──────────────────────

    /// <summary>保存后不再需要进程内宿主，显存已经归还。</summary>
    public const string InferenceReleased = "已释放本地模型显存，重启后按新引擎运行。";

    /// <summary>配置已写盘，但释放失败。不能让用户以为没保存成功。</summary>
    public const string InferenceReleaseFailed = "配置已保存，但释放本地模型失败，重启后按新引擎运行。";

    /// <summary>拓扑由「不需要宿主」变为「需要宿主」时，DI 里的宿主实例换不掉，只能提示重启。</summary>
    public const string InferenceSwitchNeedsRestart = "引擎切换需要重启才生效：当前进程内已加载的模型实例无法热替换，请重启应用后按新引擎运行。";

    /// <summary>当前设置会加载本地模型：给只想用线上的用户一句明确的劝退。</summary>
    public const string LocalModelLoadWarning = "当前设置会加载本地模型：进程内推理或本地整理需要约 1.4 GB 权重并占用显存。只想用线上，请把「整理方式」也切到线上。";

    // ── 实时出字（05 §7、语音识别/策划/01）──────────────────────────

    /// <summary>只读：进程内引擎为整句识别，不存在中间结果。</summary>
    public const string RealtimeUnsupportedInProcess =
        "不支持。本机进程内识别是整段识别，说完才出字。";

    /// <summary>只读：供应商声明支持且提供中间结果。</summary>
    public const string RealtimeSupported =
        "支持。说话过程中就把当前这句的草稿显示在面板上，说完才定稿。";

    /// <summary>只读：供应商声明为整句识别。</summary>
    public const string RealtimeUnsupportedProvider =
        "不支持。该供应商声明为整句识别，说完才出字。";

    /// <summary>只读：供应商不提供中间结果。</summary>
    public const string RealtimeUnsupportedNoPartial =
        "不支持。该供应商不提供中间结果，只在整句结束后返回文字。";

    /// <summary>实时预览开关的说明。开关本身只在「供应商引擎 + 声明 streaming」时出现。</summary>
    public const string StreamingPreviewHint =
        "关掉后只在整句识别完成后一次性出字，面板不显示未定稿草稿。";

    /// <summary>
    /// 按住即识别的说明。「按住即识别」与「实时预览草稿」是两个旋钮：
    /// 前者决定多早开始识别，后者决定中途的字上不上屏。
    /// <para>
    /// 必须写出代价：这个开关会让静音时长也计入识别会话，且上游中途失败时这一句没文本。
    /// 只写好处等于让用户在不知情的情况下多付钱。
    /// </para>
    /// </summary>
    public const string StreamingTranscribeHint =
        "开启后按下即开始识别，不等静音切句，文字出现更早。代价：静音时长也计入供应商会话，中途失败时这一句可能没有文字。";

    /// <summary>静音切句的补充说明：它同时决定实时预览的句子边界。</summary>
    public const string SilenceSecondsHint =
        "静音多少秒切一句 0.2–2.0。调短能让文字更早出现，但句子会被切碎，整理质量下降。";

    public const string TermsWriteFailedDefault = "热词写入失败。";

    /// <summary>可用逻辑处理器与 CPU 线程的说明。</summary>
    public static string CpuCapacity(int processorCount) =>
        $"可用逻辑处理器 {processorCount} 个。0 表示自动；当前引擎只能限制线程数，不能绑定物理核心。";

    /// <summary>当前实际生效的推理后端与细节。</summary>
    public static string ActiveInferenceEffective(string backendLabel, string? detail) =>
        "当前实际生效：" + backendLabel + (string.IsNullOrWhiteSpace(detail) ? "" : "。" + detail);

    /// <summary>热词文件已载入。保存后会立即生效。</summary>
    public static string TermsLoaded(string path, int termCount) =>
        $"已从 {path} 载入 {termCount} 个词。保存后会立即生效。";

    /// <summary>热词文件尚不存在，保存时会新建。</summary>
    public static string TermsMissing(string path) =>
        $"还没找到术语表文件，保存时会新建：{path}";

    /// <summary>读取热词文件失败。</summary>
    public static string TermsReadFailed(string reason) => "读取热词文件失败：" + reason;

    /// <summary>写入热词文件失败（带异常信息）。</summary>
    public static string TermsWriteFailed(string reason) => "热词写入失败：" + reason;

    /// <summary>保存热词成功。</summary>
    public static string TermsSaved(string path, int termCount) =>
        $"已保存 {termCount} 个热词到 {path}。";

    public static readonly Func<object?, string?> DeviceText = static item =>
        item is AudioDevice device ? DeviceName(device) : "";

    public static readonly Func<object?, object?> DeviceValue = static item =>
        item is AudioDevice device ? device.Id : "";

    public static readonly string[] Motion = ["System", "Reduce", "Off"];

    /// <summary>拉取成功：多少个可选模型。</summary>
    public static string OnlineModelsLoaded(int count) => $"已拉取 {count} 个模型，可以搜索选择。";

    /// <summary>拉取失败：原因来自接口层，已是不带 Key 的可读文案。</summary>
    public static string OnlineModelsFailed(string reason) => "拉取模型失败：" + reason;

    /// <summary>模型下拉的显示文字：列表里存的就是模型名本身。</summary>
    public static readonly Func<object?, string?> ModelText = static item => item as string ?? "";

    public static IReadOnlyList<AudioDevice> WithDefault(IReadOnlyList<AudioDevice> found)
    {
        var list = new List<AudioDevice> { new("", DefaultDevice, found.All(static device => !device.IsDefault)) };
        list.AddRange(found);
        return list;
    }

    public static string DeviceName(AudioDevice device)
    {
        var name = string.IsNullOrWhiteSpace(device.Name) ? DefaultDevice : device.Name;
        return device.IsDefault && device.Id.Length > 0 ? name + "（默认）" : name;
    }

    public static string Choice(object? item) => item switch
    {
        ComputeBackend.Auto => "自动选择（软件会选择可用的显卡）",
        ComputeBackend.Cpu => "仅使用 CPU（处理器）",
        ComputeBackend.Vulkan => "使用 Vulkan（跨平台显卡加速）",
        ComputeBackend.Cuda => "使用 CUDA（NVIDIA 显卡加速）",
        AsrEngineKind.InProcess => "进程内（推荐，速度快）",
        AsrEngineKind.Provider => "语音供应商（speechs/ 适配子进程）",
        AsrEngineKind.Http => "HTTP 降级（外部服务，逐步废弃）",
        PolishEngineKind.Local => "本地模型（默认，不联网）",
        PolishEngineKind.Online => "线上接口（OpenAI 兼容）",
        "Auto" => "自动选择",
        "CrossPlatform" => "跨平台",
        "WindowsSapi" => "Windows 系统语音",
        "System" => "跟随系统",
        "Reduce" => "减少动画",
        "Off" => "关闭动画",
        _ => item?.ToString() ?? "",
    };

    public static readonly Func<object?, string?> ChoiceText = Choice;


    public static string Hotkey(string key) => key.Trim().ToLowerInvariant() switch
    {
        "left windows" or "right windows" or "lwin" or "win" => "Win",
        "left alt" or "right alt" or "alt" => "Alt",
        "left ctrl" or "right ctrl" or "ctrl" => "Ctrl",
        "left shift" or "right shift" or "shift" => "Shift",
        "" => "",
        _ => char.ToUpperInvariant(key.Trim()[0]) + key.Trim()[1..].ToLowerInvariant(),
    };
}

/// <summary>推理后端下拉项。界面只显示中文说明，保存仍使用枚举值。</summary>
public sealed record InferenceBackendChoice(ComputeBackend Value, string Label);

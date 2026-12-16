using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页的线上模型选择：可搜索下拉 + 拉取按钮，另有手填/选列表切换。
/// 拆出来是为了不把 <see cref="SettingsViewModel"/> 撑过 400 行的仓库上限。
/// <para>
/// 下拉候选 = 当前配置值 + 拉取结果。当前值永远在列表里，所以没拉取过、
/// 或服务商不提供 <c>/models</c> 时，界面显示的仍是实际生效的模型，不会变成空选择框。
/// </para>
/// <para>
/// Arc 的下拉不支持自由文本输入，而 `GET /models` 只是便利、不是白名单：
/// 服务商不实现该接口时用户仍必须能手填模型名，因此保留一个手填模式。
/// </para>
/// </summary>
public sealed partial class SettingsViewModel
{
    private IReadOnlyList<string> _onlineModels = [];
    private IReadOnlyList<string> _fetchedOnlineModels = [];
    private bool _fetchingOnlineModels;
    private bool _manualModelEntry;
    private string _onlineModelsMessage = "";
    private bool _onlineModelsFailed;

    /// <summary>模型下拉的候选项：当前配置值在最前，之后是拉取结果。</summary>
    public IReadOnlyList<string> OnlineModels => _onlineModels;

    /// <summary>正在拉取模型列表；期间禁用按钮，避免连点发多次请求。</summary>
    public bool FetchingOnlineModels => _fetchingOnlineModels;

    /// <summary>拉取结果提示：成功几个、空列表、或失败原因。</summary>
    public string OnlineModelsMessage
    {
        get => _onlineModelsMessage;
        private set => SetField(ref _onlineModelsMessage, value);
    }

    /// <summary>提示是否属于失败。空列表与接口报错都要让用户看出区别。</summary>
    public bool OnlineModelsFailed
    {
        get => _onlineModelsFailed;
        private set
        {
            if (SetField(ref _onlineModelsFailed, value))
            {
                NotifyOnlineModelsVisibility();
            }
        }
    }

    /// <summary>失败提示显示条件：有文字且是失败。</summary>
    public bool ShowOnlineModelsError => _onlineModelsMessage.Length > 0 && _onlineModelsFailed;

    /// <summary>普通提示显示条件：有文字且不是失败。</summary>
    public bool ShowOnlineModelsInfo => _onlineModelsMessage.Length > 0 && !_onlineModelsFailed;

    /// <summary>模型行是否处于手填模式。默认下拉，因为拉取后选着快。</summary>
    public bool IsManualModelEntry
    {
        get => _manualModelEntry;
        private set
        {
            if (SetField(ref _manualModelEntry, value))
            {
                OnPropertyChanged(nameof(IsPickModelEntry));
            }
        }
    }

    /// <summary>下拉模式的显示条件，与 <see cref="IsManualModelEntry"/> 互补。</summary>
    public bool IsPickModelEntry => !_manualModelEntry;

    /// <summary>拉取按钮绑定的异步命令。构造设置页时创建，未注册目录时点下去只提示。</summary>
    public AsyncRelayCommand FetchOnlineModelsCommand { get; private set; } = null!;

    /// <summary>切到另一种输入方式：手填 → 从列表选，或反过来。</summary>
    public RelayCommand ToggleModelEntryCommand { get; private set; } = null!;

    private void InitializeOnlineModels()
    {
        FetchOnlineModelsCommand = new AsyncRelayCommand(FetchOnlineModelsAsync);
        ToggleModelEntryCommand = new RelayCommand(() => IsManualModelEntry = !IsManualModelEntry);
        RebuildOnlineModels();
    }

    /// <summary>
    /// 只在用户点按钮时联网。地址或 Key 没填齐就直接提示，不发出必然 401 的请求。
    /// 命令是异步的，请求期间界面照常可用。
    /// </summary>
    private async Task FetchOnlineModelsAsync()
    {
        if (_fetchingOnlineModels)
        {
            return;
        }

        var baseUrl = Draft.OnlineBaseUrl;
        var apiKey = Draft.OnlineApiKey;
        if (_models is null || string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            SetOnlineModelsMessage(SettingLabels.OnlineModelsNeedConfig, failed: true);
            return;
        }

        _fetchingOnlineModels = true;
        OnPropertyChanged(nameof(FetchingOnlineModels));
        SetOnlineModelsMessage(SettingLabels.OnlineModelsFetching, failed: false);
        try
        {
            var models = await _models
                .ListAsync(baseUrl, apiKey, (int)Draft.OnlineTimeoutSeconds, CancellationToken.None)
                .ConfigureAwait(true);
            _fetchedOnlineModels = models;
            RebuildOnlineModels();

            // 拉到东西就切回下拉：用户刚点的就是「想从列表里选」。
            if (models.Count > 0)
            {
                IsManualModelEntry = false;
            }

            // 空列表提示单独一条：接口通了但没解析到模型名，与请求失败不是一回事。
            SetOnlineModelsMessage(
                models.Count == 0 ? SettingLabels.OnlineModelsEmpty : SettingLabels.OnlineModelsLoaded(models.Count),
                failed: models.Count == 0);
        }
        catch (Exception ex)
        {
            SetOnlineModelsMessage(SettingLabels.OnlineModelsFailed(ex.Message), failed: true);
        }
        finally
        {
            _fetchingOnlineModels = false;
            OnPropertyChanged(nameof(FetchingOnlineModels));
        }
    }

    /// <summary>
    /// 重建下拉候选：当前配置值放最前，其后是拉取结果里与当前值不同的项。
    /// 不监听 <see cref="SettingsDraft.OnlineModel"/> 变化重排，否则用户刚选中就被重新排序。
    /// </summary>
    private void RebuildOnlineModels()
    {
        var selected = Draft.OnlineModel.Trim();
        var list = new List<string>();
        if (selected.Length > 0)
        {
            list.Add(selected);
        }

        list.AddRange(_fetchedOnlineModels.Where(name => !string.Equals(name, selected, StringComparison.Ordinal)));
        _onlineModels = list;
        OnPropertyChanged(nameof(OnlineModels));
    }

    private void SetOnlineModelsMessage(string message, bool failed)
    {
        OnlineModelsMessage = message;
        OnlineModelsFailed = failed;
        NotifyOnlineModelsVisibility();
    }

    /// <summary>提示文字与两条显隐条件一起通知，界面用两个 TextBlock 分别上色。</summary>
    private void NotifyOnlineModelsVisibility()
    {
        OnPropertyChanged(nameof(ShowOnlineModelsError));
        OnPropertyChanged(nameof(ShowOnlineModelsInfo));
    }

    /// <summary>
    /// 供应商参数区是否对用户可见：引擎走「语音供应商」、或处于语音助理模式（助理需要实时供应商）时才显示。
    /// 进程内识别用不到供应商，摆在这里只会让人误以为必须选一个。
    /// </summary>
    public bool ShowProviderPanel => HasProviders && (Draft.IsProviderInference || Draft.IsAssistantMode);
    /// <summary>
    /// 选了供应商引擎时的生效说明。是否回落进程内由「允许回退」开关决定，
    /// 必须写出来，否则界面只有一句“当前模型尚未就绪”会让人以为整体挂了。
    /// </summary>
    private string ProviderActiveText()
    {
        var active = _settings.Current.Provider.ActiveFor(ProviderSlot.Asr);
        var fallback = _settings.Current.Asr.AllowLocalFallback;
        return active.Length == 0
            ? fallback ? SettingLabels.ActiveInferenceProviderPending : SettingLabels.ActiveInferenceProviderPendingNoFallback
            : fallback ? SettingLabels.ActiveInferenceProvider(active) : SettingLabels.ActiveInferenceProviderNoFallback(active);
    }
}

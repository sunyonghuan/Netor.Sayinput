using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置页的语音供应商参数区（05 §5、§7.3）。表单一律由 manifest <c>fields[]</c> 驱动，
/// 本类不出现任何 providerId 字面量：新增供应商时无需改这里。
/// 面向用户文案集中在 <see cref="ProviderSettingsText"/>（AT-08）。
/// </summary>
public sealed partial class ProviderSettingsViewModel : Bindable
{
    private readonly IProviderRegistry _registry;
    private readonly IProviderConfigStore _store;
    private readonly IProviderCliRunner _cli;
    private readonly ISpeechStreamClient _stream;
    private readonly IAppSettings _settings;

    private IReadOnlyList<RegisteredProvider> _providers = [];
    private ProviderChoice? _selected;
    private IReadOnlyList<ProviderFieldGroup> _groups = [];
    private string _statusText = string.Empty;
    private bool _statusFailed;
    private string _commandResultText = string.Empty;
    private bool _commandFailed;
    private int _progress;
    private bool _busy;
    private bool _loading;

    public ProviderSettingsViewModel(
        IProviderRegistry registry,
        IProviderConfigStore store,
        IProviderCliRunner cli,
        ISpeechStreamClient stream,
        IAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(settings);
        _registry = registry;
        _store = store;
        _cli = cli;
        _stream = stream;
        _settings = settings;
        UseProviderCommand = new AsyncRelayCommand(UseProviderAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
    }

    /// <summary>扫描到的全部供应商，含不可用项与原因（05 §8）。</summary>
    public IReadOnlyList<ProviderChoice> Providers { get; private set; } = [];

    public ProviderChoice? Selected
    {
        get => _selected;
        set
        {
            if (!SetField(ref _selected, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(SelectedDetail));
            OnPropertyChanged(nameof(Commands));
            _ = LoadSelectedAsync();
        }
    }

    public bool HasSelection => _selected is not null;


    /// <summary>「选用」只要选中了就能点：不可用项也允许选用，界面会写明原因。</summary>
    public bool CanUse => HasSelection && !_busy;

    /// <summary>只有可用供应商才允许编辑配置与执行命令。</summary>
    public bool CanEdit => _selected is { Availability.IsAvailable: true } && !_busy;

    /// <summary>是否有可渲染的命令按钮。</summary>
    public bool HasCommands => Commands.Count > 0;

    /// <summary>状态文案是否按成功色显示。</summary>
    public bool ShowStatusOk => HasStatus && !_statusFailed;

    /// <summary>状态文案是否按失败色显示。</summary>
    public bool ShowStatusFailed => HasStatus && _statusFailed;
    /// <summary>设置页配色。本区 DataContext 不是外壳，颜色由宿主传入，避免写死色值。</summary>
    public ShellChrome Chrome { get; private set; } = new();

    /// <summary>换成外壳正在用的那一份配色，深浅色切换时跟着变。</summary>
    public void UseChrome(ShellChrome chrome)
    {
        ArgumentNullException.ThrowIfNull(chrome);
        if (ReferenceEquals(Chrome, chrome))
        {
            return;
        }

        Chrome = chrome;
        OnPropertyChanged(nameof(Chrome));
    }

    public string SelectedTitle => _selected?.DisplayName ?? ProviderSettingsText.NoSelection;


    public string SelectedDetail => _selected?.Detail ?? string.Empty;

    /// <summary>普通分组 + 「高级」分组（05 §5.4）。</summary>
    public IReadOnlyList<ProviderFieldGroup> Groups
    {
        get => _groups;
        private set
        {
            if (SetField(ref _groups, value))
            {
                OnPropertyChanged(nameof(HasFields));
            }
        }
    }

    public bool HasFields => _groups.Count > 0;

    /// <summary>命令按钮完全由 manifest <c>commands[]</c> 生成（05 §6.1）。</summary>
    public IReadOnlyList<ProviderCommandButton> Commands => _selected is { Availability.IsAvailable: true } choice
        ? choice.Registered.Descriptor.Commands
            .Select(command => new ProviderCommandButton(command, new AsyncRelayCommand(() => RunCommandAsync(command))))
            .ToArray()
        : [];

    public AsyncRelayCommand UseProviderCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetField(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => _statusText.Length > 0;

    public bool StatusFailed
    {
        get => _statusFailed;
        private set => SetField(ref _statusFailed, value);
    }

    public string CommandResultText
    {
        get => _commandResultText;
        private set
        {
            if (SetField(ref _commandResultText, value))
            {
                OnPropertyChanged(nameof(HasCommandResult));
                OnPropertyChanged(nameof(ShowCommandResultOk));
                OnPropertyChanged(nameof(ShowCommandResultFailed));
            }
        }
    }

    public bool HasCommandResult => _commandResultText.Length > 0;

    /// <summary>命令结果：成功（灰字）。</summary>
    public bool ShowCommandResultOk => HasCommandResult && !_commandFailed;

    /// <summary>命令结果：失败（红字）。</summary>
    public bool ShowCommandResultFailed => HasCommandResult && _commandFailed;

    public bool CommandFailed
    {
        get => _commandFailed;
        private set
        {
            if (SetField(ref _commandFailed, value))
            {
                OnPropertyChanged(nameof(ShowCommandResultOk));
                OnPropertyChanged(nameof(ShowCommandResultFailed));
            }
        }
    }

    /// <summary>命令进度（<c>progress: stderr</c> 时由子进程上报）。</summary>
    public int Progress
    {
        get => _progress;
        private set
        {
            if (SetField(ref _progress, value))
            {
                OnPropertyChanged(nameof(HasProgress));
            }
        }
    }

    public bool HasProgress => _progress > 0;

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (SetField(ref _busy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(CanUse));
            }
        }
    }


    public bool Loading
    {
        get => _loading;
        private set => SetField(ref _loading, value);
    }

    /// <summary>重新扫描并保持当前选择（供应商目录可能刚被用户改过）。</summary>
    public void Refresh()
    {
        _providers = _registry.Scan();
        Providers = _providers
            .Select(registered => new ProviderChoice(registered))
            .OrderBy(choice => choice.Availability.IsAvailable ? 0 : 1)
            .ThenBy(choice => choice.DisplayName, StringComparer.CurrentCulture)
            .ToArray();

        OnPropertyChanged(nameof(Providers));

        var activeId = _settings.Current.Provider.ActiveFor(ProviderSlot.Asr);
        var match = Providers.FirstOrDefault(choice => string.Equals(choice.Id, activeId, StringComparison.Ordinal));

        if (match is not null)
        {
            // 用户选过的 id 仍存在（即使此刻不可用）就继续选中，方便看到原因。
            Selected = match;
            return;
        }

        if (activeId.Length > 0)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.SelectionMissing;
            return;
        }

        ClearSelection();
    }

    private void ClearSelection()
    {
        _selected = null;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(SelectedDetail));
        OnPropertyChanged(nameof(Commands));
        Groups = [];
    }
}

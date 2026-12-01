using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置页的整理方式与线上接口字段。拆出来是为了不把 <see cref="SettingsDraft"/> 撑过 400 行的仓库上限。
/// 切到线上只影响 IPolishEngine 实现，重启后才换引擎；其余字段每次调用热读取，改完保存即生效。
/// </summary>
public sealed partial class SettingsDraft
{
    private PolishEngineKind _polishEngine = PolishEngineKind.Local;
    private string _onlineBaseUrl = "";
    private string _onlineApiKey = "";
    private string _onlineModel = "gpt-4o-mini";
    private double _onlineTimeoutSeconds = 60;

    /// <summary>整理方式。切到线上只影响 IPolishEngine 实现，重启后才换引擎。</summary>
    public PolishEngineKind PolishEngine
    {
        get => _polishEngine;
        set
        {
            if (SetField(ref _polishEngine, value))
            {
                OnPropertyChanged(nameof(IsOnlinePolish));
                OnPropertyChanged(nameof(IsLocalPolish));
            }
        }
    }

    /// <summary>线上模式才显示 Base URL、API Key、Model 与超时输入框。</summary>
    public bool IsOnlinePolish => _polishEngine == PolishEngineKind.Online;

    public bool IsLocalPolish => _polishEngine == PolishEngineKind.Local;

    public string OnlineBaseUrl { get => _onlineBaseUrl; set => SetField(ref _onlineBaseUrl, value ?? ""); }

    public string OnlineApiKey { get => _onlineApiKey; set => SetField(ref _onlineApiKey, value ?? ""); }

    public string OnlineModel { get => _onlineModel; set => SetField(ref _onlineModel, value ?? ""); }

    public double OnlineTimeoutSeconds { get => _onlineTimeoutSeconds; set => SetField(ref _onlineTimeoutSeconds, value); }
}

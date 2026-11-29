using Netor.Sayinput.Desktop.Mvvm;

namespace Netor.Sayinput.Desktop.Dialogs;

/// <summary>首启三步：打开麦克风设置、选择输入模式、模型就绪。跳过与完成都关闭浮层。</summary>
public sealed class FirstRunGuide : Bindable
{
    private readonly Action _close;
    private readonly Func<string?>? _openMicrophone;
    private int _step;
    private string _microphoneStatus = "";

    public FirstRunGuide(Action close, Func<string?>? openMicrophone = null)
    {
        _close = close;
        _openMicrophone = openMicrophone;
        BackCommand = new RelayCommand(Back, () => CanGoBack);
        NextCommand = new RelayCommand(Next);
        SkipCommand = new RelayCommand(close);
        OpenMicrophoneCommand = new RelayCommand(OpenMicrophone, () => ShowMicrophone);
    }

    public RelayCommand BackCommand { get; }

    public RelayCommand NextCommand { get; }

    public RelayCommand SkipCommand { get; }

    public RelayCommand OpenMicrophoneCommand { get; }

    public bool ShowStep2 => _step >= 1;

    public bool ShowStep3 => _step >= 2;

    public bool ShowMicrophone => _step == 0;

    public bool CanGoBack => _step > 0;

    public bool HasMicrophoneStatus => _microphoneStatus.Length > 0;

    public string MicrophoneStatus => _microphoneStatus;

    public string NextLabel => _step == 2 ? "完成" : "下一步";

    public string Title => _step switch
    {
        0 => "授权麦克风",
        1 => "选择输入模式",
        _ => "模型就绪",
    };

    public string Body => _step switch
    {
        0 => "说话前需要系统允许使用麦克风。拒绝后仍可打开设置，但无法采集。",
        1 => "默认按住左 Windows 和左 Alt 说话。也可以改成说出唤醒词后再说。",
        _ => "模型在本机加载。缺件时相关功能降级，不会改成云端识别。",
    };

    public string Detail => _step switch
    {
        0 => "如果系统稍后收回权限，设置页会显示权限状态，并可以打开系统设置。",
        1 => "模式可以之后在主窗口的「输入」页修改。",
        _ => "系统不允许自动粘贴时，面板上的复制会把文字放进剪贴板，需要你自己粘贴。",
    };

    private void Back()
    {
        if (_step == 0)
        {
            return;
        }

        _step--;
        Notify();
    }

    private void Next()
    {
        if (_step >= 2)
        {
            _close();
            return;
        }

        _step++;
        Notify();
    }

    private void OpenMicrophone()
    {
        var reason = _openMicrophone?.Invoke();
        _microphoneStatus = _openMicrophone is null
            ? "这里不能打开系统设置。"
            : string.IsNullOrEmpty(reason) ? "已打开系统麦克风设置。" : reason;
        OnPropertyChanged(nameof(MicrophoneStatus));
        OnPropertyChanged(nameof(HasMicrophoneStatus));
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(ShowStep2));
        OnPropertyChanged(nameof(ShowStep3));
        OnPropertyChanged(nameof(ShowMicrophone));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(NextLabel));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Body));
        OnPropertyChanged(nameof(Detail));
        BackCommand.RaiseCanExecuteChanged();
        OpenMicrophoneCommand.RaiseCanExecuteChanged();
    }
}

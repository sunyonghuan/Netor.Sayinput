using Netor.Sayinput.Desktop.Mvvm;

namespace Netor.Sayinput.Desktop.Dialogs;

/// <summary>首启三步：授权麦克风、选择输入模式、模型就绪。跳过与完成都关闭窗口。</summary>
public sealed class FirstRunGuide : Bindable
{
    private int _step;
    private readonly Action _close;

    public FirstRunGuide(Action close)
    {
        _close = close;
        BackCommand = new RelayCommand(Back, () => CanGoBack);
        NextCommand = new RelayCommand(Next);
        SkipCommand = new RelayCommand(close);
    }

    public RelayCommand BackCommand { get; }

    public RelayCommand NextCommand { get; }

    public RelayCommand SkipCommand { get; }

    public bool ShowStep2 => _step >= 1;

    public bool ShowStep3 => _step >= 2;

    public bool CanGoBack => _step > 0;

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

    private void Notify()
    {
        OnPropertyChanged(nameof(ShowStep2));
        OnPropertyChanged(nameof(ShowStep3));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(NextLabel));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Body));
        OnPropertyChanged(nameof(Detail));
        BackCommand.RaiseCanExecuteChanged();
    }
}

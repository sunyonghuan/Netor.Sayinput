using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 面板上的手动整理入口。整理失败必须看得见，所以失败原因落在 <see cref="PolishFailure"/>，
/// 面板据此显示一行提示；成功则清空提示。
/// </summary>
public sealed partial class ShellViewModel
{
    private string _polishFailure = "";

    /// <summary>整理失败的原因。空串表示没有失败，面板不显示这一行。</summary>
    public string PolishFailure
    {
        get => _polishFailure;
        private set
        {
            if (SetField(ref _polishFailure, value))
            {
                OnPropertyChanged(nameof(HasPolishFailure));
            }
        }
    }

    public bool HasPolishFailure => _polishFailure.Length > 0;

    private async Task RequestPolishAsync()
    {
        if (!Enum.TryParse<PolishMode>(Settings.Draft.PolishMode, out var mode))
        {
            mode = PolishMode.Light;
        }

        if (_editing || _machine.Current.Status is AppState.Transcribing or AppState.Polishing or AppState.Injecting)
        {
            return;
        }

        PolishFailure = "";
        // 线上整理自己有请求超时，外层再给一截余量做兜底：底层万一不回，
        // AsyncRelayCommand 的 _busy 会在 await 返回后才复位，不加这层「整理」按钮会永久置灰。
        // 本地推理不设外层超时：长文推理可能确实很久，不能按秒数把它截断。
        using var timeout = PolishTimeoutSource();
        try
        {
            await _buffer.PolishAsync(mode, timeout?.Token ?? CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (timeout?.IsCancellationRequested == true)
        {
            PolishFailure = ShellPages.PolishTimedOut;
        }
        catch (OperationCanceledException)
        {
            // 不是本层超时引起的取消（例如会话被中断），不当成失败处理。
            PolishFailure = "";
        }
        catch (Exception error)
        {
            // 失败必须看得见：之前这里只把复制标记清掉，面板毫无反应，用户会以为按钮坏了。
            PolishFailure = DescribePolishFailure(error);
        }
    }

    /// <summary>仅线上整理返回非空 CTS；本地推理返回 null，表示不设外层截止时间。</summary>
    private CancellationTokenSource? PolishTimeoutSource()
    {
        if (_settings.Current.Polish.Engine != PolishEngineKind.Online)
        {
            return null;
        }

        var request = OnlineEndpoint.TimeoutOf(_settings.Current.Polish.OnlineTimeoutSeconds);
        return new CancellationTokenSource(request + TimeSpan.FromSeconds(30));
    }

    private static string DescribePolishFailure(Exception error) =>
        error is AsrInferenceException { Message.Length: > 0 } known
            ? known.Message
            : ShellPages.PolishFailed;
}

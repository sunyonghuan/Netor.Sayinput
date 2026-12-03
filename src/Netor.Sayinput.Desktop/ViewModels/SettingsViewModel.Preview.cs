using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页「播报」卡片的试听（FR-TTS-03 的可验证入口）。
/// 单独成文件：主 ViewModel 已接近 400 行上限，且试听有“播放中/成功/失败/总开关关闭”四种终态，
/// 每种都要给用户不同反馈，代码不宜再挤进 Save 那条主路径。
/// </summary>
public sealed partial class SettingsViewModel
{
    private string _previewText = SettingLabels.PreviewDefaultText;
    private string _previewMessage = "";
    private bool _previewFailed;
    private bool _previewing;
    private CancellationTokenSource? _previewCancellation;

    /// <summary>试听用的文字。默认给一句有停顿的话，便于听出语速和音色差异。</summary>
    public string PreviewText
    {
        get => _previewText;
        set
        {
            if (SetField(ref _previewText, value))
            {
                // 清空文字后再点，提示要跟着消失，否则会一直挂着上一次的“请先输入”。
                if (_previewMessage.Length > 0)
                {
                    PreviewMessage = "";
                }
            }
        }
    }

    /// <summary>上一次试听的结果文字。空串表示还没试听过。</summary>
    public string PreviewMessage
    {
        get => _previewMessage;
        private set
        {
            if (SetField(ref _previewMessage, value))
            {
                OnPropertyChanged(nameof(HasPreviewMessage));
                OnPropertyChanged(nameof(PreviewSucceeded));
            }
        }
    }

    public bool HasPreviewMessage => _previewMessage.Length > 0;

    /// <summary>上一次试听是不是失败。用于切换提示颜色。</summary>
    public bool PreviewFailed
    {
        get => _previewFailed;
        private set
        {
            if (SetField(ref _previewFailed, value))
            {
                OnPropertyChanged(nameof(PreviewSucceeded));
            }
        }
    }

    /// <summary>
    /// 上一次试听出了声且有话要说（当前是报告实际后端）。
    /// 与 <see cref="PreviewFailed"/> 互斥：两个提示行共用 <see cref="PreviewMessage"/>，
    /// 同一条文字不能同时又用危险色又用中灰色显示。
    /// </summary>
    public bool PreviewSucceeded => !_previewFailed && _previewMessage.Length > 0;

    /// <summary>是否正在试听。按钮文字与可用性跟它联动，避免连点堆一串播放。</summary>
    public bool Previewing
    {
        get => _previewing;
        private set
        {
            if (SetField(ref _previewing, value))
            {
                OnPropertyChanged(nameof(PreviewButtonText));
                PreviewCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CanPreview));
            }
        }
    }

    public bool CanPreview => !_previewing;

    public string PreviewButtonText => _previewing ? SettingLabels.PreviewButtonBusy : SettingLabels.PreviewButton;

    public RelayCommand PreviewCommand { get; }

    /// <summary>
    /// 试听。参数取草稿里的语速，音色取已保存值（设置页目前没有音色下拉）。
    /// 不写盘、不碰缓存，所以用户可以放心反复试听再决定是否保存。
    /// </summary>
    public async Task PreviewAsync()
    {
        if (_previewing)
        {
            return;
        }

        var speech = _speech;
        if (speech is null)
        {
            // 没有注入播报服务时界面也不该出现这个按钮，这里只是双保险。
            return;
        }

        var text = PreviewText?.Trim() ?? "";
        if (text.Length == 0)
        {
            PreviewFailed = true;
            PreviewMessage = SettingLabels.PreviewEmptyText;
            return;
        }

        // 试听的是“保存后会怎样”，所以播报总开关看已保存值之外，还看草稿里刚改的值。
        if (!Draft.TtsEnabled || !Draft.SpeechEnabled)
        {
            PreviewFailed = true;
            PreviewMessage = SettingLabels.PreviewDisabled;
            return;
        }

        PreviewFailed = false;
        PreviewMessage = "";
        Previewing = true;

        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        try
        {
            // 语速、后端都取草稿：试听的意义就是“改了以后会怎样”，不能只看已保存值。
            var options = new SynthesisOptions(
                VoiceName: _settings.Current.Speech.VoiceName,
                Rate: Draft.SpeechRate,
                Cache: false,
                Backend: Draft.SpeechBackend);

            var result = await speech
                .PreviewAsync(text, options, cancellation.Token)
                .ConfigureAwait(true);

            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            // 出声了就不再刷“试听结束”，避免刚听完又被一行提示打扰；
            // 没出声必须明确说出来，否则用户以为是自己音量的问题。
            PreviewFailed = !result.Spoke;
            PreviewMessage = result.Spoke
                ? SettingLabels.PreviewSpoke(result.Backend)
                : SettingLabels.PreviewFailed;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            PreviewFailed = true;
            PreviewMessage = SettingLabels.PreviewFailed;
        }
        finally
        {
            if (ReferenceEquals(_previewCancellation, cancellation))
            {
                _previewCancellation = null;
                Previewing = false;
            }

            cancellation.Dispose();
        }
    }

    /// <summary>页面切走或窗口关闭时停掉试听，别让声音留在后台。</summary>
    public void CancelPreview()
    {
        var cancellation = _previewCancellation;
        _previewCancellation = null;
        Previewing = false;
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

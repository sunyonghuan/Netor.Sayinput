using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 悬浮层的两个派生信号，只给胶囊配色与形态用，不参与任何业务判断。
/// <para>
/// 单独立一个 partial 文件是因为它们跨了两处快照字段（回填结果与警告），
/// 塞进 <c>ShellViewModel.Panel.cs</c> 会让那个文件同时管面板显隐和胶囊形态，职责就混了。
/// </para>
/// </summary>
public sealed partial class ShellViewModel
{
    private bool _outputCopied;
    private bool _outputFailed;
    private bool _overlayWarning;

    /// <summary>
    /// 回填失败但文本已进剪贴板。胶囊据此用告警黄而不是失败红：
    /// 用户手上确实有可粘贴的内容，红色会让他以为文字丢了。
    /// </summary>
    public bool OutputCopied => _outputCopied;

    /// <summary>
    /// 这一轮投递确实失败过（<c>OutputFailure</c> 非空）。
    /// 面板据此把四个主按钮换成「复制 / 收起」两个降级按钮。
    /// <para>
    /// 不能用 <see cref="OutputCopied"/> 代替：自动粘贴失败且没复制成功的那些分支
    /// 不会置复制标志，但它们同样需要降级按钮。
    /// </para>
    /// </summary>
    public bool HasOutputFailure => _outputFailed;

    /// <summary>当前有一条需要显示的警告。胶囊用告警色提示，不弹窗打断输入。</summary>
    public bool HasOverlayWarning => _overlayWarning;

    private void SyncOverlayCues(AppStateSnapshot snapshot)
    {
        SetIf(ref _outputCopied, snapshot.OutputCopiedToClipboard, nameof(OutputCopied));
        SetIf(ref _overlayWarning, snapshot.Warning is not null, nameof(HasOverlayWarning));

        // 失败分支决定动作区是不是降级成「复制 / 收起」两个按钮。
        if (SetIf(ref _outputFailed, snapshot.OutputFailure is not null, nameof(HasOutputFailure)))
        {
            OnPropertyChanged(nameof(ShowCopyFallback));
            OnPropertyChanged(nameof(ShowPanelActions));
        }
    }
}

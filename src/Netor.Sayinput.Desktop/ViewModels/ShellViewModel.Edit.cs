using Netor.Sayinput.Application.Services;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 面板缓冲的手改入口。编辑期间 Tick 不覆盖文本，否则用户打字时会被状态回写冲掉。
/// 拆成单独分部文件是为了守住 400 行的文件长度上限（AT-07）。
/// </summary>
public sealed partial class ShellViewModel
{
    private void BeginEdit()
    {
        if (_editing)
        {
            return;
        }

        if (_buffer.BeginEdit() is not TextBufferEdit edit)
        {
            return;
        }

        _edit = edit;
        _editing = true;
        _editText = _buffer.GetFinalText();
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(EditText));
    }

    private void CommitEdit(bool save)
    {
        if (_edit is null)
        {
            return;
        }

        if (save)
        {
            _edit.Save(_editText);
        }
        else
        {
            _edit.Dispose();
        }

        _edit = null;
        _editing = false;
        OnPropertyChanged(nameof(IsEditing));
    }

    private void CancelEdit() => CommitEdit(false);
}

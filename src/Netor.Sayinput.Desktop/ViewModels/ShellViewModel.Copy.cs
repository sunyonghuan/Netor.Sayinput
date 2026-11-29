using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed partial class ShellViewModel
{
    private string _deliveryHint = string.Empty;
    public string DeliveryHint => _deliveryHint;

    private async Task CopyAsync()
    {
        if (_editing) CommitEdit(true);
        var text = _buffer.GetFinalText();
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var result = await _clipboard.SetTextAsync(text, CancellationToken.None).ConfigureAwait(true);
            _copyFailed = result.State != ClipboardWriteState.Written;
            if (!_copyFailed && _buffer.GetFinalText() == text)
            {
                _buffer.Clear();
                if (_machine.Current.Status == AppState.Listening) RequestSleep();
            }
        }
        catch (Exception)
        {
            _copyFailed = true;
        }
        OnPropertyChanged(nameof(CopyFailed));
    }
}

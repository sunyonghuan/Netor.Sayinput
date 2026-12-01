using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Settings;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页的热词编辑区：读取 terms.txt、维护「已保存」基线、写回文件。
/// 拆出来是为了不把 <see cref="SettingsViewModel"/> 撑过 400 行的仓库上限。
/// </summary>
public sealed partial class SettingsViewModel
{
    /// <summary>热词编辑区的状态行：加载中、已载入多少个词、保存结果或失败原因。</summary>
    public string StaticTermsMessage
    {
        get => _staticTermsMessage;
        private set => SetField(ref _staticTermsMessage, value);
    }

    /// <summary>热词编辑区是否处于错误状态（用危险色显示）。</summary>
    public bool StaticTermsFailed
    {
        get => _staticTermsFailed;
        private set => SetField(ref _staticTermsFailed, value);
    }

    /// <summary>热词是否还在加载；加载中禁用编辑框，避免用户刚输入就被覆盖。</summary>
    public bool StaticTermsLoading
    {
        get => _staticTermsLoading;
        private set
        {
            if (SetField(ref _staticTermsLoading, value))
            {
                OnPropertyChanged(nameof(StaticTermsEditable));
            }
        }
    }

    public bool StaticTermsEditable => !_staticTermsLoading;

    /// <summary>重新从文件读取热词，丢弃编辑框里的未保存改动。供「重新载入」使用。</summary>
    public Task ReloadStaticTermsAsync() => LoadStaticTermsAsync();

    private async Task LoadStaticTermsAsync()
    {
        StaticTermsLoading = true;
        StaticTermsFailed = false;
        try
        {
            var document = await _staticTerms.ReadAsync(CancellationToken.None).ConfigureAwait(true);
            Draft.MarkStaticTermsSaved(document.EditorText);
            StaticTermsMessage = document.Exists
                ? SettingLabels.TermsLoaded(document.Path, document.TermCount)
                : SettingLabels.TermsMissing(document.Path);
        }
        catch (Exception ex)
        {
            Draft.MarkStaticTermsSaved(string.Empty);
            StaticTermsMessage = SettingLabels.TermsReadFailed(ex.Message);
            StaticTermsFailed = true;
        }
        finally
        {
            StaticTermsLoading = false;
        }
    }

    /// <summary>
    /// 把编辑框里的热词写回 terms.txt。没改过就跳过，避免无谓地重写文件。
    /// 返回 false 表示写入失败，调用方不应报「已保存」。
    /// </summary>
    private async Task<bool> SaveStaticTermsAsync()
    {
        if (!Draft.IsStaticTermsDirty)
        {
            return true;
        }

        try
        {
            var result = await _staticTerms.SaveAsync(Draft.StaticTermsText, CancellationToken.None).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                StaticTermsMessage = result.Error ?? SettingLabels.TermsWriteFailedDefault;
                StaticTermsFailed = true;
                return false;
            }

            StaticTermsMessage = result.Warning ?? SettingLabels.TermsSaved(result.Path, result.TermCount);
            StaticTermsFailed = result.Warning is not null;
            return true;
        }
        catch (Exception ex)
        {
            StaticTermsMessage = SettingLabels.TermsWriteFailed(ex.Message);
            StaticTermsFailed = true;
            return false;
        }
    }
}

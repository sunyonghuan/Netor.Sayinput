using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// <see cref="ProviderSettingsViewModel"/> 的草稿提交入口（05 §7.1）。
/// 拆出独立文件以控制 <c>ProviderSettingsViewModel.Actions.cs</c> 的行数。
/// </summary>
public sealed partial class ProviderSettingsViewModel
{
    /// <summary>
    /// 用已落盘的助理开关做前置校验；设置页保存请改用带 <paramref name="assistantWillBeEnabled"/> 的重载。
    /// </summary>
    public ProviderCommitResult CommitDraft() => CommitDraftCore(_settings.Current.Assistant.Enabled);

    /// <summary>
    /// 页面保存入口：前置校验按本次将写入的助理开关判断，而不是已落盘值。
    /// 用户在同一次保存里既打开助理又选实时供应商时必须放行，否则会形成
    /// 「选实时供应商要先开助理、开助理又要先有实时供应商」的死循环。
    /// </summary>
    /// <param name="assistantWillBeEnabled">本次保存后助理是否开启（取自设置页草稿）。</param>
    public ProviderCommitResult CommitDraft(bool assistantWillBeEnabled) => CommitDraftCore(assistantWillBeEnabled);

    private ProviderCommitResult CommitDraftCore(bool assistantWillBeEnabled)
    {
        var choice = _selected;
        if (choice is null)
        {
            return ProviderCommitResult.Nothing;
        }

        // 助理关闭时 realtime 选择不会被任何代码读取，保存前的配置自愈会把它当残留清掉：
        // 用户看到「保存成功」，下拉里的选择却被静默清空。这里在写任何文件之前就拒绝保存。
        if (choice.Registered.Descriptor.Slot == ProviderSlot.Realtime && !assistantWillBeEnabled)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.RealtimeNeedsAssistant;
            return ProviderCommitResult.Failed(ProviderSettingsText.RealtimeNeedsAssistant);
        }

        // 不可用项允许被记住选择（界面会写明原因；回退开启时转写回落进程内，关闭时直接报错），
        // 但它没有可写的参数字段，所以只回传 id，不读不写 config.json。
        if (!choice.Availability.IsAvailable)
        {
            return ProviderCommitResult.Selected(choice.Id);
        }
        // 表单还没载入（用户本次没打开过供应商卡片）时只回传选择：
        // 此时 _groups 为空，写盘只会把读到的值原样回写一次，没有意义却会刷新文件时间。
        if (_groups.Count > 0 && !WriteDraft(choice))
        {
            return ProviderCommitResult.Failed(StatusText);
        }

        StatusFailed = false;
        StatusText = ProviderSettingsText.ConfigSaved;
        return ProviderCommitResult.Selected(choice.Id);
    }
}

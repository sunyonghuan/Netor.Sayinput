using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页的保存流程。拆出来是因为 <see cref="SettingsViewModel.cs"/> 已接近 400 行上限（AT-07）。
/// 顺序：合成配置 → 线上校验 → 供应商参数 → 写盘 → 设备 → 自启 → 热词 → 重启子进程。
/// </summary>
public sealed partial class SettingsViewModel
{
    /// <summary>
    /// 供应商下拉换人时，把引擎草稿同步成「语音供应商」。
    /// 用户选了线上供应商却看到引擎还是「进程内」，会以为选择没生效；
    /// 反向不自动做——把引擎改回进程内时，仍由 <c>ProviderSelectionCleanup</c> 在保存时清选择。
    /// <para>
    /// 只对 <see cref="ProviderSlot.Asr"/> 槽位的供应商生效：实时供应商写的是
    /// <c>provider.active.realtime</c>，与 <c>asr.engine</c> 无关，不能顺手把听写引擎也切掉。
    /// </para>
    /// </summary>
    private void ApplyProviderSelectionToDraft()
    {
        if (ProviderSettings?.SelectedSlot != ProviderSlot.Asr)
        {
            return;
        }

        if (Draft.AsrEngine != AsrEngineKind.Provider)
        {
            Draft.AsrEngine = AsrEngineKind.Provider;
        }
    }

    /// <summary>
    /// 页面底部唯一的保存入口。供应商参数区没有自己的按钮，它的参数与选择都在这里一并落盘。
    /// </summary>
    private async Task SaveAsync()
    {
        bool mainSaved = false;
        SaveFailed = false;
        SaveErrorMessage = string.Empty;

        try
        {
            // 保存会就地替换 Current，写入前固定本次的引擎、模式和比较基线。
            var current = _settings.Current;
            var previous = current.Autostart;
            var previousDevice = current.Audio.InputDevice ?? string.Empty;
            var next = Draft.ToOptions(current);
            // 线上整理没填齐时不能写盘：否则重启后引擎拿不到地址与 Key，整理、提词、提醒解析一起失效。
            if (ValidateOnline(next.Polish) is { } rejection)
            {
                SaveErrorMessage = rejection;
                SaveFailed = true;
                return;
            }

            // 两槽可以同时有草稿，且当前页甚至可以为空。ID 与引擎必须一次写入主配置。
            ProviderSettingsViewModel.PageCommit? commit = null;
            if (ProviderSettings is not null)
            {
                commit = await ProviderSettings.WritePageDraftsAsync(next, current).ConfigureAwait(true);
                if (commit.Error is { } error)
                {
                    SaveErrorMessage = error;
                    SaveFailed = true;
                    return;
                }

                if (commit.Valid?.Invoke() == false)
                {
                    SaveErrorMessage = "设置或选择已变化，请重新保存。供应商参数可能已写入。";
                    SaveFailed = true;
                    return;
                }

                next = commit.Options;
            }

            await _settings.SaveAsync(next, CancellationToken.None).ConfigureAwait(true);
            mainSaved = true;
            commit?.Saved?.Invoke(_settings.Current);

            // 由「需要进程内宿主」变成「不需要」时立刻释放显存；反向切换换不掉 DI 实例，只能提示重启。
            var needsHostNow = InferenceTopology.NeedsInProcessHost(next.Asr, next.Polish);
            if (_startupNeedsHost && !needsHostNow && _host is not null)
            {
                try
                {
                    await _host.UnloadAsync(CancellationToken.None).ConfigureAwait(true);
                    InferenceReleaseMessage = SettingLabels.InferenceReleased;
                }
                catch (Exception)
                {
                    // 配置已写入，显存释放失败不该让用户以为没保存。
                    InferenceReleaseMessage = SettingLabels.InferenceReleaseFailed;
                }
            }

            ShowInferenceRestartHint = _startupNeedsHost != needsHostNow;
            await ApplyInputDeviceAsync(previousDevice, next.Audio.InputDevice ?? string.Empty).ConfigureAwait(true);
            // 设备切换失败不能报保存成功，也不能让子进程带着没生效的设备重启。
            // 设备没变时 ApplyInputDeviceAsync 直接返回、不会清掉上次的失败标记，所以只认本次真的尝试过切换的情况。
            if (DeviceSwitchFailed && _capture is not null
                && !string.Equals(previousDevice, next.Audio.InputDevice ?? string.Empty, StringComparison.Ordinal))
            {
                SaveErrorMessage = "主配置已保存，输入设备切换失败，未重启供应商子进程。";
                SaveFailed = true;
                return;
            }
            var applied = _autostart.Apply(next.Autostart);
            if (!applied.Succeeded)
            {
                Draft.Autostart = previous;
                ShowAutostartFailure(applied.FailureReason);
                SaveErrorMessage = "主配置已保存，自启应用失败，未重启供应商子进程。";
                SaveFailed = true;
                return;
            }

            AutostartMessage = next.Autostart == previous
                ? string.Empty
                : next.Autostart ? ShellPages.AutostartEnabled : ShellPages.AutostartDisabled;

            // 热词先写文件：文件写失败就不能报保存成功，否则用户以为热词生效了。
            if (!await SaveStaticTermsAsync().ConfigureAwait(true))
            {
                SaveErrorMessage = "主配置已保存，静态词保存失败，未重启供应商子进程。";
                SaveFailed = true;
                return;
            }

            // 配置已全部落盘，最后才让子进程带新配置重启（05 §6.2）。
            // 重启失败不能报整体成功：主配置已生效，重启意图留在同页，再次保存会重试。

            if (commit?.CompleteAsync is { } complete && !await complete().ConfigureAwait(true))
            {
                SaveErrorMessage = "主配置已保存，供应商子进程重启失败，请重试。";
                SaveFailed = true;
                return;
            }

            SaveSucceeded?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            SaveErrorMessage = mainSaved
                ? "主配置已保存，后续步骤未全部完成。"
                : "主配置保存未确认，供应商参数可能已写入，请重试。";
            SaveFailed = true;
        }
    }

    /// <summary>保存后是否释放了显存（或释放失败）的用户提示，空串表示无提示。</summary>
    public string InferenceReleaseMessage
    {
        get => _inferenceReleaseMessage;
        private set
        {
            if (SetField(ref _inferenceReleaseMessage, value))
            {
                OnPropertyChanged(nameof(HasInferenceReleaseMessage));
            }
        }
    }

    /// <summary>是否有释放提示需要展示。</summary>
    public bool HasInferenceReleaseMessage => _inferenceReleaseMessage.Length > 0;

    /// <summary>引擎拓扑发生切换时提示「重启后生效」。</summary>
    public bool ShowInferenceRestartHint
    {
        get => _inferenceRestartHint;
        private set => SetField(ref _inferenceRestartHint, value);
    }

}

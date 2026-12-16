using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页的保存流程。拆出来是因为 <see cref="SettingsViewModel.cs"/> 已接近 400 行上限（AT-07）。
/// 顺序：供应商参数 → 合成配置 → 线上校验 → 写盘 → 设备 → 自启 → 热词 → 重启子进程。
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
        if (ProviderSettings?.SelectedSlot == ProviderSlot.Realtime)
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
        SaveFailed = false;
        SaveErrorMessage = string.Empty;

        try
        {
            // 供应商参数先提交：校验失败时不应把页面其余字段写进去。
            var provider = ProviderSettings?.CommitDraft(Draft.AssistantEnabled) ?? ProviderCommitResult.Nothing;
            if (!provider.Succeeded)
            {
                SaveErrorMessage = provider.Error;
                SaveFailed = true;
                return;
            }

            var previous = _settings.Current.Autostart;
            // 保存会就地替换 Current，所以「旧设备」必须在写盘前取，否则比较永远相等。
            var previousDevice = _settings.Current.Audio.InputDevice ?? string.Empty;
            var next = Draft.ToOptions(_settings.Current);

            // 按所选供应商的槽位写入对应的 provider.active.* 键（09-配置与槽位契约 §1）：
            // asr 槽位与现在一致，选择与引擎同一次写——分两次写时前一次会被 ProviderSelectionCleanup
            // 当成残留清掉，用户看到的结果就是「选了却没生效」；
            // realtime 槽位只写 provider.active.realtime，不动 provider.active.asr 与 asr.engine。
            // 引擎已明确选了「进程内」时不因下拉里残留的 asr 选择把引擎改回供应商：
            // 否则用户无论选什么引擎，保存后都会被覆盖成「语音供应商」。
            if (provider.ProviderId is { Length: > 0 }
                && (ProviderSettings?.SelectedSlot ?? ProviderSlot.Asr) == ProviderSlot.Asr
                && Draft.AsrEngine != AsrEngineKind.Provider)
            {
                provider = ProviderCommitResult.Nothing;
            }

            if (provider.ProviderId is { Length: > 0 } providerId)
            {
                var slot = ProviderSettings?.SelectedSlot ?? ProviderSlot.Asr;
                next = slot == ProviderSlot.Realtime
                    ? next with { Provider = next.Provider.WithActive(ProviderSlot.Realtime, providerId) }
                    : next with
                    {
                        Provider = next.Provider.WithActive(ProviderSlot.Asr, providerId),
                        Asr = next.Asr with { Engine = AsrEngineKind.Provider },
                    };

                // 让界面上的引擎下拉跟着走，否则用户刚选的供应商与显示的引擎互相矛盾。
                if (slot != ProviderSlot.Realtime)
                {
                    Draft.AsrEngine = AsrEngineKind.Provider;
                }
            }

            // 线上整理没填齐时不能写盘：否则重启后引擎拿不到地址与 Key，整理、提词、提醒解析一起失效。
            if (ValidateOnline(next.Polish) is { } rejection)
            {
                SaveErrorMessage = rejection;
                SaveFailed = true;
                return;
            }

            await _settings.SaveAsync(next, CancellationToken.None).ConfigureAwait(true);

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
            var applied = _autostart.Apply(next.Autostart);
            if (!applied.Succeeded)
            {
                Draft.Autostart = previous;
                await _settings.SaveAsync(next with { Autostart = previous }, CancellationToken.None).ConfigureAwait(true);
                ShowAutostartFailure(applied.FailureReason);
                SaveFailed = true;
                return;
            }

            AutostartMessage = next.Autostart == previous
                ? string.Empty
                : next.Autostart ? ShellPages.AutostartEnabled : ShellPages.AutostartDisabled;

            // 热词先写文件：文件写失败就不能报保存成功，否则用户以为热词生效了。
            if (!await SaveStaticTermsAsync().ConfigureAwait(true))
            {
                SaveFailed = true;
                return;
            }

            // 配置已全部落盘，最后才让子进程带新配置重启（05 §6.2）。
            // 重启失败不阻断保存：配置本身已经生效，失败原因由供应商区状态行展示。
            if (ProviderSettings is not null)
            {
                await ProviderSettings.RestartSubprocessAsync().ConfigureAwait(true);
            }

            SaveSucceeded?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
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

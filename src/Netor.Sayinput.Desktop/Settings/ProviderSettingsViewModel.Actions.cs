using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 供应商参数区的命令行为：随页面底部保存落盘、重启子进程、执行 manifest 命令（05 §6.2、§7.3）。
/// 拆自 <see cref="ProviderSettingsViewModel"/>，以控制单文件长度（AT-07）。
/// </summary>
public sealed partial class ProviderSettingsViewModel
{
    /// <summary>
    /// 配置落盘后让子进程带新配置重启。保存路径传入已提交的听写项，不跟随当前下拉。
    /// </summary>
    public Task RestartSubprocessAsync() => RestartIfAvailableAsync(_selected);

    private async Task<bool> RestartIfAvailableAsync(ProviderChoice? choice, PendingDraft? saved = null)
    {
        if (choice is null || !choice.Availability.IsAvailable)
        {
            return false;
        }

        Busy = true;

        try
        {
            return await RestartSubprocessAsync(choice, saved).ConfigureAwait(true);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task LoadSelectedAsync(ProviderChoice choice, SlotDraft draft, long version)
    {
        try
        {
            var descriptor = choice.Registered.Descriptor;
            var snapshot = await Task.Run(() => _store.Read(descriptor)).ConfigureAwait(true);

            // A → B → A 可能复用同一个下拉项，引用相等不能证明读取属于当前表单。
            if (version != Volatile.Read(ref _selectionVersion))
            {
                return;
            }

            var groups = ProviderFormBuilder.Build(descriptor.Fields, snapshot.Values);
            UpdateCurrentForm(version, () =>
            {
                WireChoicesCommands(choice, groups);
                draft.Attach(groups);
                Groups = groups;
            });

            // Groups 通知可能同步引起下一次切换。
            UpdateCurrentForm(version, () =>
            {
                StatusFailed = snapshot.WasReset;
                StatusText = snapshot.WasReset
                    ? ProviderSettingsText.ConfigReset(snapshot.BackupPath)
                    : snapshot.Existed ? string.Empty : ProviderSettingsText.DefaultsGenerated;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateCurrentForm(version, () =>
            {
                string error = ProviderSettingsText.ReadFailed(ex.Message);
                draft.ReadError = error;
                StatusFailed = true;
                StatusText = error;
            });
        }
        finally
        {
            UpdateCurrentForm(version, () => Loading = false);
        }
    }

    // 构造期可能还没有 UI 同步上下文。只保护代次校验与发布，读盘、构造表单均在锁外。
    private void UpdateCurrentForm(long version, Action update)
    {
        lock (_formGate)
        {
            if (version == _selectionVersion)
            {
                update();
            }
        }
    }

    /// <summary>
    /// 命令按钮与拉取候选值前的隐式落盘：只写参数并重启子进程，不动供商选择。
    /// 页面底部「保存」走 <see cref="WritePageDraftsAsync"/>，两者不重复实现落盘逻辑。
    /// </summary>
    private async Task SaveDraftAndRestartAsync()
    {
        var choice = _selected;
        if (choice is null || !choice.Availability.IsAvailable)
        {
            return;
        }

        Busy = true;

        try
        {
            if (!WriteDraft(choice))
            {
                return;
            }

            StatusFailed = false;
            StatusText = ProviderSettingsText.ConfigSaved;

            await RestartSubprocessAsync(choice).ConfigureAwait(true);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// 把表单当前值校验并落盘（不含子进程重启）。失败时已写入状态行并返回 false。
    /// 抽出来供「先存盘再执行命令」复用（05 §6.2、§5.5）：拉取候选值不应顺带重启子进程。
    /// </summary>
    /// <param name="skipKey">
    /// 跳过校验的字段键，仅拉取候选值时传入被拉取字段自己。跳过只影响本次落盘：
    /// 该字段为空时不写入（保留磁盘上的旧值），页面「保存」仍按完整规则校验。
    /// </param>
    private bool WriteDraft(ProviderChoice choice, string? skipKey = null)
    {
        if (!ReferenceEquals(_selected, choice))
        {
            return false;
        }

        string? error = CollectDraft(_groups, skipKey, out var values) ?? WriteDraft(choice.Registered.Descriptor, values);
        if (error is null)
        {
            return true;
        }

        StatusFailed = true;
        StatusText = error;
        return false;
    }

    private static string? CollectDraft(IReadOnlyList<ProviderFieldGroup> groups, string? skipKey,
        out Dictionary<string, object?> values)
    {
        values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var invalid = new List<string>();

        foreach (var row in groups.SelectMany(group => group.Rows))
        {
            if (string.Equals(row.Key, skipKey, StringComparison.Ordinal) && row.IsEmptyChoice())
            {
                continue;
            }

            if (!row.Validate())
            {
                invalid.Add(row.Label + "：" + row.Error);
                continue;
            }

            values[row.Key] = row.ReadValue();
        }

        return invalid.Count > 0 ? string.Join("；", invalid) : null;
    }

    private string? WriteDraft(ProviderDescriptor descriptor, IReadOnlyDictionary<string, object?> values)
    {
        try
        {
            // 保留未知键（05 §7.1）：先读既有内容，再把表单值覆盖上去。
            var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in _store.Read(descriptor).Values)
            {
                merged[key] = value;
            }

            foreach (var (key, value) in values)
            {
                merged[key] = value;
            }

            return _store.TryWrite(descriptor, merged, out var error)
                ? null : error ?? ProviderSettingsText.WriteFailedGeneric;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProviderSettingsText.WriteFailed(ex.Message);
        }
    }

    /// <summary>
    /// 保存后 Kill 旧子进程并以新配置重启（04 §4.2.1「变更生效」）。
    /// 重启失败不抛给界面，只把原因写进状态行——配置本身已经落盘。
    /// 返回 true 表示无需重启或重启成功；false 表示尝试重启但失败。
    /// </summary>
    private async Task<bool> RestartSubprocessAsync(ProviderChoice choice, PendingDraft? saved = null)
    {
        // 只有当前真的走供应商引擎时才需要拉起子进程。
        if (_settings.Current.Asr.Engine != AsrEngineKind.Provider)
        {
            return true;
        }

        // 这里的子进程流是听写供应商（asr 槽位）的。选的是实时供应商时它由助理会话按需启动，
        // 不能拿实时供应商的描述符去启动听写流：那样要等听写子进程就绪才返回，保存会莫名卡住数秒。
        if (choice.Registered.Descriptor.Slot != ProviderSlot.Asr)
        {
            return true;
        }

        long version = _selectionVersion;
        try
        {
            await _stream.StopAsync(CancellationToken.None).ConfigureAwait(true);
            await _stream.StartAsync(choice.Registered.Descriptor, CancellationToken.None).ConfigureAwait(true);

            bool ready = _stream.State == ProcessState.Ready;
            ReportRestart(!ready, ready
                ? ProviderSettingsText.SubprocessReady
                : ProviderSettingsText.SubprocessNotReady(_stream.StatusMessage));
            return ready;
        }
        catch (Exception ex) when (ex is SpeechStreamStartException or IOException or InvalidOperationException)
        {
            ReportRestart(true, ProviderSettingsText.SubprocessRestartFailed(ex.Message));
            return false;
        }

        void ReportRestart(bool failed, string text)
        {
            if (ReferenceEquals(_selected, choice) && version == _selectionVersion && (saved is null || IsCurrent(saved)))
            {
                StatusFailed = failed;
                StatusText = text;
            }
        }
    }

    private async Task RunCommandAsync(ProviderCommand command)
    {
        var choice = _selected;
        if (choice is null || !choice.Availability.IsAvailable)
        {
            return;
        }

        // 命令执行前先把草稿落盘，保证子进程读到最新配置（05 §6.2）。
        // 命令执行前先把草稿落盘，保证子进程读到最新配置（05 §6.2）。
        if (_groups.Count > 0)
        {
            await SaveDraftAndRestartAsync().ConfigureAwait(true);
        }

        Busy = true;
        Progress = 0;
        CommandResultText = string.Empty;
        CommandFailed = false;

        try
        {
            var progress = new Progress<int>(value => Progress = value);
            var result = await _cli
                .RunAsync(choice.Registered.Descriptor, command, value: null, progress, CancellationToken.None)
                .ConfigureAwait(true);

            CommandFailed = !result.Ok;

            var lines = new List<string> { result.Message };

            foreach (var (key, value) in result.Data)
            {
                lines.Add(key + "：" + value);
            }

            CommandResultText = string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            CommandFailed = true;
            CommandResultText = ProviderSettingsText.CommandFailed(ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// 给声明了 <c>fields[].choices</c> 的行注入拉取动作（05 §5.5）。
    /// 命令按名字在同一个 manifest 的 <c>commands[]</c> 里找，找不到就不注入——
    /// 校验规则 9 已拦住这种声明，这里只做防御。
    /// </summary>
    private void WireChoicesCommands(ProviderChoice choice, IReadOnlyList<ProviderFieldGroup> groups)
    {
        var commands = choice.Registered.Descriptor.Commands;

        foreach (var row in groups.SelectMany(group => group.Rows))
        {
            if (!row.HasChoices)
            {
                continue;
            }

            var command = commands.FirstOrDefault(
                c => string.Equals(c.Name, row.ChoicesCommand, StringComparison.Ordinal));

            if (command is not null)
            {
                row.AttachFetchCommand(new AsyncRelayCommand(() => FetchChoicesAsync(row, command)));
            }
        }
    }

    /// <summary>
    /// 跑 <c>fields[].choices.command</c> 并把 <c>data.choices</c> 灌进下拉。
    /// 先把草稿存盘，否则子进程读到的是旧配置；存盘失败就不去拉，避免用错密钥请求服务。
    /// </summary>
    private async Task FetchChoicesAsync(ProviderFieldRow row, ProviderCommand command)
    {
        var choice = _selected;
        long version = _selectionVersion;
        if (choice is null || !choice.Availability.IsAvailable || !_groups.Any(group => group.Rows.Contains(row)))
        {
            return;
        }

        Busy = true;
        CommandResultText = string.Empty;
        CommandFailed = false;
        Progress = 0;

        try
        {
            // 被拉取的字段允许为空：它正是用户此刻要选的值，不能让「必填」把拉取自己拦死（05 §5.5）。
            if (!WriteDraft(choice, skipKey: row.Key))
            {
                return;
            }

            var result = await _cli
                .RunAsync(choice.Registered.Descriptor, command, value: null, progress: null, CancellationToken.None)
                .ConfigureAwait(true);

            if (version != _selectionVersion)
            {
                return;
            }

            if (!result.Ok)
            {
                StatusFailed = true;
                StatusText = result.Message;
                return;
            }

            if (result.Choices.Count == 0)
            {
                StatusFailed = false;
                StatusText = ProviderSettingsText.ChoicesEmpty(row.Label);
                return;
            }

            row.ApplyChoices(result.Choices);
            await PersistChoiceLabelsAsync(choice.Registered.Descriptor, row.Key, result.Choices).ConfigureAwait(true);
            StatusFailed = false;
            StatusText = ProviderSettingsText.ChoicesFetched(result.Choices.Count);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            UpdateCurrentForm(version, () =>
            {
                StatusFailed = true;
                StatusText = ProviderSettingsText.CommandFailed(ex.Message);
            });
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// 把拉取到的 {id:名称} 对照表并入供应商 config.json 的保留键，重启后下拉才能显示名称（05 §5.5）。
    /// 对照表只是显示辅助：写盘失败不影响拉取成功的状态行；本类没有日志器，静默跳过。
    /// </summary>
    private async Task PersistChoiceLabelsAsync(
        ProviderDescriptor descriptor,
        string fieldKey,
        IReadOnlyList<ProviderEnumOption> choices)
    {
        try
        {
            var merged = ProviderChoiceLabels.Merge(_store.Read(descriptor).Values, fieldKey, choices);
            await Task.Run(() => _store.TryWrite(descriptor, merged, out _)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 静默跳过：保留键写不进去只影响重启后的显示名，不能覆盖「拉取成功」的状态。
        }
    }
}
using System.ComponentModel;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// <see cref="ProviderSettingsViewModel"/> 的草稿提交入口（05 §7.1）。
/// 拆出独立文件以控制 <c>ProviderSettingsViewModel.Actions.cs</c> 的行数。
/// </summary>
public sealed partial class ProviderSettingsViewModel
{
    /// <summary>
    /// 兼容独立表单：只提交当前选择。设置页使用 WritePageDraftsAsync。
    /// </summary>
    public ProviderCommitResult CommitDraft() => CommitDraftCore(_settings.Current.Assistant.Enabled);

    /// <summary>
    /// 兼容单槽调用。助理开关只控制会话，不限制实时供应商的保存。
    /// </summary>
    public ProviderCommitResult CommitDraft(bool assistantWillBeEnabled) => CommitDraftCore(assistantWillBeEnabled);

    private ProviderCommitResult CommitDraftCore(bool assistantWillBeEnabled)
    {
        var choice = _selected;
        if (choice is null)
        {
            return ProviderCommitResult.Nothing;
        }

        // 实时供应商在助理关闭时同样允许保存：配置自愈已不再清空 provider.active.realtime，
        // 用户明确配置的供应商与音色会原样保留，下次开启助理时直接生效。
        // assistant.enabled 只决定本轮是否建助理会话（ProviderSelectionSync 会记日志说明），不决定能否保存。

        // 不可用项允许被记住选择（界面会写明原因；回退开启时转写回落进程内，关闭时直接报错），
        // 但它没有可写的参数字段，所以只回传 id，不读不写 config.json。
        if (!choice.Availability.IsAvailable)
        {
            return ProviderCommitResult.Selected(choice.Id);
        }

        var draft = _drafts[SelectedSlot];
        if (draft.ReadError is { } error)
        {
            return ProviderCommitResult.Failed(error);
        }

        long revision = draft.Revision;
        // 表单还没载入（用户本次没打开过供应商卡片）时只回传选择：
        // 此时 _groups 为空，写盘只会把读到的值原样回写一次，没有意义却会刷新文件时间。
        if (_groups.Count > 0 && !WriteDraft(choice))
        {
            return ProviderCommitResult.Failed(StatusText);
        }

        if (_pageSlot is null && draft.Revision == revision)
        {
            draft.Accept(revision);
        }

        StatusFailed = false;
        StatusText = ProviderSettingsText.ConfigSaved;
        return ProviderCommitResult.Selected(choice.Id);
    }

    private ProviderChoice? FindChoice(ProviderSlot slot, string id) => Providers.FirstOrDefault(choice =>
        choice.Registered.Descriptor.Slot == slot && string.Equals(choice.Id, id, StringComparison.Ordinal));

    // 页面内每槽只保留最后一次选择。跨槽切换不丢弃脏表单，同槽另选才替换。
    private SlotDraft? OpenDraft(ProviderChoice? choice, bool requested)
    {
        if (_drafts.TryGetValue(SelectedSlot, out var previous) && (!previous.IsDirty || SelectedSlot == ProviderSlot.Unknown))
        {
            previous.Detach();
            _drafts.Remove(SelectedSlot);
        }

        if (choice is null)
        {
            return null;
        }

        var slot = choice.Registered.Descriptor.Slot;
        if (!_drafts.TryGetValue(slot, out var draft) || !string.Equals(draft.Id, choice.Id, StringComparison.Ordinal))
        {
            draft?.Detach();
            draft = new SlotDraft(slot, choice.Id);
            _drafts[slot] = draft;
        }

        if (requested)
        {
            // 异步读取返回之前就可能切走或保存，这时也要提交选择，但不能伪造参数。
            draft.MarkChanged();
        }

        if (choice.Availability.IsAvailable)
        {
            draft.ReadError = null;
        }

        return draft;
    }

    private long _saveOperation;
    private long _asrGeneration;
    private AsrSelection? _asrSelection;
    private AppOptions? _pendingRestart;

    private sealed record AsrSelection(AppOptions Source, string Id, bool Local);

    private void ResetAsrSelection()
    {
        _asrGeneration++;
        _asrSelection = null;
    }

    private void RequestAsrSelection(ProviderChoice choice)
    {
        _asrGeneration++;
        _asrSelection = new AsrSelection(_settings.Current, choice.Id, false);
    }

    private AsrSelection? SelectionFor(AppOptions source)
    {
        var selection = _asrSelection;
        if (selection is null || !ReferenceEquals(selection.Source, source))
        {
            return null;
        }

        return !selection.Local || (source.Asr.Engine == AsrEngineKind.InProcess
            && string.IsNullOrWhiteSpace(source.Provider.ActiveFor(ProviderSlot.Asr))) ? selection : null;
    }

    internal async Task<PageCommit> WritePageDraftsAsync(AppOptions options, AppOptions source)
    {
        var provider = options.Provider;
        long operation = ++_saveOperation;
        long generation = _asrGeneration;
        var selection = SelectionFor(source);
        PendingDraft[] pending;
        lock (_formGate)
        {
            pending = _drafts.Values.Where(draft => draft.IsDirty)
                .Select(draft => new PendingDraft(draft, draft.Revision, FindChoice(draft.Slot, draft.Id),
                    draft.Groups, draft.ReadError)).ToArray();
        }

        // 选择只来自真实改选、同页已确认的临时 ID 或主配置，不依赖当前展示哪个槽。
        var active = source.Provider.ActiveFor(ProviderSlot.Asr);
        var id = selection?.Id ?? active;
        var choiceForSave = string.IsNullOrWhiteSpace(id) ? null : FindChoice(ProviderSlot.Asr, id);
        bool available = choiceForSave is { Availability.IsAvailable: true };
        bool useProvider = options.Asr.Engine == AsrEngineKind.Provider;
        string? localId = options.Asr.Engine == AsrEngineKind.InProcess && available ? id : null;
        if (useProvider && selection is not null && available)
        {
            provider = provider.WithActive(ProviderSlot.Asr, id);
        }

        // 先对全部待提交的表单校验、取值，再写第一份文件。后续异步阶段不再读界面上的选择和行值。
        var writes = new List<(PendingDraft Item, ProviderDescriptor Descriptor, Dictionary<string, object?> Values)>();
        PendingDraft? asr = null;
        foreach (var item in pending)
        {
            var choice = item.Choice;
            var slot = item.Draft.Slot;
            if (choice is null || slot == ProviderSlot.Unknown || string.IsNullOrWhiteSpace(choice.Id))
            {
                return Reject(options, item, ProviderSettingsText.SelectionMissingNeutral);
            }

            if (item.ReadError is { } readError)
            {
                return Reject(options, item, readError);
            }

            // 不可用项允许只记住 ID；已编辑后又失效的表单不能被静默跳过。
            if (item.Groups.Count > 0 && item.Draft.IsParametersDirty)
            {
                if (!choice.Availability.IsAvailable)
                {
                    return Reject(options, item, choice.Availability.Reason ?? ProviderSettingsText.UnavailableFallback);
                }

                if (CollectDraft(item.Groups, null, out var values) is { } invalid)
                {
                    return Reject(options, item, invalid);
                }

                writes.Add((item, choice.Registered.Descriptor, values));
            }

            if (slot == ProviderSlot.Asr)
            {
                if (useProvider && choice.Id == provider.ActiveFor(slot) && choice.Availability.IsAvailable)
                {
                    asr = item;
                }

                continue;
            }

            provider = provider.WithActive(slot, choice.Id);
        }

        foreach (var (item, descriptor, values) in writes)
        {
            string? error = await Task.Run(() => WriteDraft(descriptor, values)).ConfigureAwait(true);
            if (error is not null)
            {
                return Reject(options, item, error + "（供应商参数可能已部分写入，主设置未提交。）");
            }
        }

        var next = options with { Provider = provider };
        bool restart = useProvider && available && (asr is not null || selection is not null
            || ReferenceEquals(_pendingRestart, source));
        AppOptions? confirmed = null;
        bool SameOperation() => operation == _saveOperation && generation == _asrGeneration;
        bool Valid() => SameOperation() && ReferenceEquals(confirmed ?? source, _settings.Current);

        void Saved(AppOptions saved)
        {
            if (operation != _saveOperation || !ReferenceEquals(saved, _settings.Current))
            {
                return;
            }

            // 写主配置期间的新改选仍待提交，只更新其基线，不确认新 revision。
            if (!SameOperation())
            {
                if (_asrSelection is { Local: false } newer && ReferenceEquals(newer.Source, source))
                {
                    _asrSelection = newer with { Source = saved };
                }

                return;
            }

            confirmed = saved;
            _asrSelection = localId is null ? null : new AsrSelection(saved, localId, true);
            _pendingRestart = restart ? saved : null;
        }

        return new PageCommit(next, null, Valid, Saved,
            () => CompletePageSaveAsync(pending, asr, restart ? choiceForSave : null, Valid));
    }

    private PageCommit Reject(AppOptions options, PendingDraft item, string error)
    {
        if (item.Choice is not null && ReferenceEquals(_selected, item.Choice) && IsCurrent(item))
        {
            StatusFailed = true;
            StatusText = error;
        }

        return new PageCommit(options, item.Draft.Id + ": " + error);
    }

    // 改选后可能又选回相同 ID；编辑原行则对象未变。两种情况都不能清掉新改动或覆盖新表单的提示。
    private bool IsCurrent(PendingDraft item) =>
        _drafts.TryGetValue(item.Draft.Slot, out var current) && ReferenceEquals(current, item.Draft)
        && current.Revision == item.Revision;

    private async Task<bool> CompletePageSaveAsync(PendingDraft[] pending, PendingDraft? asr,
        ProviderChoice? restart, Func<bool> valid)
    {
        // 无需重启也算成功；只有子进程真的重启成功才清除意图。
        bool restarted = true;
        if (valid() && restart is not null && (asr is null || IsCurrent(asr))
            && FindChoice(ProviderSlot.Asr, restart.Id) is { Availability.IsAvailable: true } current
            && _settings.Current.Provider.ActiveFor(ProviderSlot.Asr) == current.Id)
        {
            // 只有重启成功才清除意图；失败或跳过时意图保留，同页再次保存会重试。
            restarted = await RestartIfAvailableAsync(current, asr).ConfigureAwait(true);
            if (restarted)
            {
                _pendingRestart = null;
            }
        }

        lock (_formGate)
        {
            foreach (var item in pending)
            {
                if (!valid() || !IsCurrent(item))
                {
                    continue;
                }

                var draft = item.Draft;
                draft.Accept(item.Revision);
                if (SelectedSlot != draft.Slot)
                {
                    draft.Detach();
                    _drafts.Remove(draft.Slot);
                }
                else if (!ReferenceEquals(asr, item) && CanEdit && !Loading && draft.ReadError is null)
                {
                    // 听写子进程的重启结果已有自己的状态行，不用通用成功消息覆盖。
                    StatusFailed = false;
                    StatusText = draft.Slot == ProviderSlot.Realtime ? ProviderSettingsText.ConfigSaved : string.Empty;
                }
            }
        }

        return restarted;
    }

    internal sealed record PageCommit(AppOptions Options, string? Error, Func<bool>? Valid = null,
        Action<AppOptions>? Saved = null, Func<Task<bool>>? CompleteAsync = null);

    private sealed record PendingDraft(SlotDraft Draft, long Revision, ProviderChoice? Choice,
        IReadOnlyList<ProviderFieldGroup> Groups, string? ReadError);

    private sealed class SlotDraft(ProviderSlot slot, string id)
    {
        private long _savedRevision;
        private long _savedParameterRevision;

        public ProviderSlot Slot { get; } = slot;
        public string Id { get; } = id;
        public string? ReadError { get; set; }
        public IReadOnlyList<ProviderFieldGroup> Groups { get; private set; } = [];
        public long Revision { get; private set; }
        public bool IsDirty => Revision != _savedRevision;
        public bool IsParametersDirty => ParameterRevision != _savedParameterRevision;
        private long ParameterRevision { get; set; }

        public void MarkChanged() => Revision++;

        public void Accept(long revision)
        {
            _savedRevision = revision;
            _savedParameterRevision = ParameterRevision;
        }

        public void Attach(IReadOnlyList<ProviderFieldGroup> groups)
        {
            Groups = groups;
            foreach (var row in groups.SelectMany(group => group.Rows))
            {
                row.PropertyChanged += OnFieldChanged;
            }
        }

        public void Detach()
        {
            foreach (var row in Groups.SelectMany(group => group.Rows))
            {
                row.PropertyChanged -= OnFieldChanged;
            }
        }

        private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ProviderFieldRow.Text) or nameof(ProviderFieldRow.Number)
                or nameof(ProviderFieldRow.Flag) or nameof(ProviderFieldRow.Selected))
            {
                MarkChanged();
                ParameterRevision++;
            }
        }
    }
}

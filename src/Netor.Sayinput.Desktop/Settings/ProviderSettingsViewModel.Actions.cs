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
    /// 页面底部「保存」按下时调用：校验并写入供应商配置文件，回传选中的 id。
    /// <para>
    /// 供应商区不再有自己的「保存配置」「选用」两个按钮：两者各自只写一半状态
    /// （一个存参数、一个存 <c>provider.active.asr</c>），用户分不清该点哪个，
    /// 点错就是「参数存了但没选中」或「选中了但参数没存」。现在只有一个保存入口。
    /// </para>
    /// <para>
    /// 本方法只写供应商自己的 config.json，不动 <c>AppOptions</c>：
    /// <c>provider.active.asr</c> 与 <c>asr.engine</c> 必须和设置页其它字段
    /// 在同一次 <c>SaveAsync</c> 里写入，否则先写选择、后写引擎时
    /// <c>ProviderSelectionCleanup</c> 会把刚写进去的选择当成残留清掉。
    /// </para>
    /// </summary>
    public ProviderCommitResult CommitDraft()
    {
        var choice = _selected;
        if (choice is null)
        {
            return ProviderCommitResult.Nothing;
        }

        // 助理关闭时 realtime 选择不会被任何代码读取，保存前的配置自愈会把它当残留清掉：
        // 用户看到「保存成功」，下拉里的选择却被静默清空。这里在写任何文件之前就拒绝保存。
        // 开关取自已落盘的配置而非草稿：设置页目前没有助理开关，草稿原样带回该值，两者恒相等。
        if (choice.Registered.Descriptor.Slot == ProviderSlot.Realtime && !_settings.Current.Assistant.Enabled)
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

    /// <summary>
    /// 配置已随页面保存落盘后，按 05 §6.2 让子进程带新配置重启。
    /// 重启失败不抛：配置本身已经写入，失败原因只进状态行。
    /// </summary>
    public async Task RestartSubprocessAsync()
    {
        var choice = _selected;
        if (choice is null || !choice.Availability.IsAvailable)
        {
            return;
        }

        Busy = true;

        try
        {
            await RestartSubprocessAsync(choice).ConfigureAwait(true);
        }
        finally
        {
            Busy = false;
        }
    }



    private async Task LoadSelectedAsync()
    {
        var choice = _selected;

        if (choice is null)
        {
            Groups = [];
            return;
        }

        if (!choice.Availability.IsAvailable)
        {
            Groups = [];
            StatusFailed = true;
            StatusText = choice.Availability.Reason ?? ProviderSettingsText.UnavailableFallback;
            return;
        }

        Loading = true;

        try
        {
            var snapshot = await Task.Run(() => _store.Read(choice.Registered.Descriptor)).ConfigureAwait(true);
            Groups = ProviderFormBuilder.Build(choice.Registered.Descriptor.Fields, snapshot.Values);
            WireChoicesCommands(choice);

            StatusFailed = snapshot.WasReset;
            StatusText = snapshot.WasReset
                ? ProviderSettingsText.ConfigReset(snapshot.BackupPath)
                : snapshot.Existed ? string.Empty : ProviderSettingsText.DefaultsGenerated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Groups = [];
            StatusFailed = true;
            StatusText = ProviderSettingsText.ReadFailed(ex.Message);
        }
        finally
        {
            Loading = false;
        }
    }

    /// <summary>
    /// 命令按钮与拉取候选值前的隐式落盘：只写参数并重启子进程，不动供商选择。
    /// 页面底部「保存」走 <see cref="CommitAsync"/>，两者不重复实现落盘逻辑。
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
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var invalid = new List<string>();

        foreach (var row in _groups.SelectMany(group => group.Rows))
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

        if (invalid.Count > 0)
        {
            StatusFailed = true;
            StatusText = string.Join("；", invalid);
            return false;
        }

        try
        {
            // 保留未知键（05 §7.1）：先读既有内容，再把表单值覆盖上去。
            var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in _store.Read(choice.Registered.Descriptor).Values)
            {
                merged[key] = value;
            }

            foreach (var (key, value) in values)
            {
                merged[key] = value;
            }

            if (!_store.TryWrite(choice.Registered.Descriptor, merged, out var error))
            {
                StatusFailed = true;
                StatusText = error ?? ProviderSettingsText.WriteFailedGeneric;
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.WriteFailed(ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 保存后 Kill 旧子进程并以新配置重启（04 §4.2.1「变更生效」）。
    /// 重启失败不抛给界面，只把原因写进状态行——配置本身已经落盘。
    /// </summary>
    private async Task RestartSubprocessAsync(ProviderChoice choice)
    {
        // 只有当前真的走供应商引擎时才需要拉起子进程。
        if (_settings.Current.Asr.Engine != AsrEngineKind.Provider)
        {
            return;
        }

        try
        {
            await _stream.StopAsync(CancellationToken.None).ConfigureAwait(true);
            await _stream.StartAsync(choice.Registered.Descriptor, CancellationToken.None).ConfigureAwait(true);

            StatusFailed = _stream.State != ProcessState.Ready;
            StatusText = _stream.State == ProcessState.Ready
                ? ProviderSettingsText.SubprocessReady
                : ProviderSettingsText.SubprocessNotReady(_stream.StatusMessage);
        }
        catch (Exception ex) when (ex is SpeechStreamStartException or IOException or InvalidOperationException)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.SubprocessRestartFailed(ex.Message);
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
    private void WireChoicesCommands(ProviderChoice choice)
    {
        var commands = choice.Registered.Descriptor.Commands;

        foreach (var row in _groups.SelectMany(group => group.Rows))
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
        if (choice is null || !choice.Availability.IsAvailable)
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
            StatusFailed = false;
            StatusText = ProviderSettingsText.ChoicesFetched(result.Choices.Count);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.CommandFailed(ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }
}

using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 供应商参数区的命令行为：选用、保存、重启子进程、执行 manifest 命令（05 §6.2、§7.3）。
/// 拆自 <see cref="ProviderSettingsViewModel"/>，以控制单文件长度（AT-07）。
/// </summary>
public sealed partial class ProviderSettingsViewModel
{
    /// <summary>把当前选中项写入 <c>provider.active.asr</c>（05 §7.3）。</summary>
    private async Task UseProviderAsync()
    {
        var choice = _selected;
        if (choice is null)
        {
            return;
        }

        try
        {
            var options = _settings.Current;
            var next = options with
            {
                Provider = options.Provider.WithActive(ProviderSlot.Asr, choice.Id),
                Asr = options.Asr with { Engine = AsrEngineKind.Provider },
            };

            await _settings.SaveAsync(next, CancellationToken.None).ConfigureAwait(true);
            StatusFailed = false;
            StatusText = choice.Availability.IsAvailable
                ? ProviderSettingsText.Used(choice.DisplayName)
                : ProviderSettingsText.UsedButUnavailable(choice.DisplayName, choice.Availability.Reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.WriteFailed(ex.Message);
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

    /// <summary>校验并原子写入配置；成功后按 05 §6.2 让子进程带新配置重启。</summary>
    private async Task SaveAsync()
    {
        var choice = _selected;
        if (choice is null || !choice.Availability.IsAvailable)
        {
            return;
        }

        Busy = true;

        try
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            var invalid = new List<string>();

            foreach (var row in _groups.SelectMany(group => group.Rows))
            {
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
                return;
            }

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
                return;
            }

            StatusFailed = false;
            StatusText = ProviderSettingsText.ConfigSaved;

            await RestartSubprocessAsync(choice).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusFailed = true;
            StatusText = ProviderSettingsText.WriteFailed(ex.Message);
        }
        finally
        {
            Busy = false;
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
        if (_groups.Count > 0)
        {
            await SaveAsync().ConfigureAwait(true);
        }

        Busy = true;
        Progress = 0;
        CommandResultText = string.Empty;
        CommandFailed = false;

        try
        {
            var progress = new Progress<int>(value => Progress = value);
            var result = await _cli
                .RunAsync(choice.Registered.Descriptor, command, arguments: null, progress, CancellationToken.None)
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
}

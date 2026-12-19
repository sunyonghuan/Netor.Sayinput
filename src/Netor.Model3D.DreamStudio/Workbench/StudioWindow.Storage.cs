using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Storage;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private string CurrentExternalLabel => $"{_store.DisplayName}/studio.json";
    private static bool DataError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException;

    private StudioSession LoadStartup(bool customFolder)
    {
        if (!customFolder)
        {
            try
            {
                _store.EnsureDefaultWorkspaceSeeded();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notice($"初始化默认工作区失败，已回退内置包：{ex.Message}", true);
                _origin = "内置包 · 默认工作区不可写";
                _sourceVersion = PackageCodec.CurrentSchemaVersion;
                _sourceDiscarded = [];
                return new StudioSession(PackageCodec.Defaults());
            }
        }

        try
        {
            var decoded = _store.Read();
            var session = new StudioSession(decoded.Package);
            _origin = CurrentExternalLabel;
            RememberSource(decoded);
            if (decoded.Discarded is { Length: > 0 })
                Notice($"工作包包含多个角色，已保留「{session.Actor.Name}」，未载入：{string.Join("、", decoded.Discarded)}", true);
            else
                NotifyCatalogWarnings();
            return session;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (customFolder)
            {
                Notice($"{CurrentExternalLabel} 未找到，已回退内置包", true);
                _origin = "内置包 · 启动目录缺少工作包";
            }
            return new StudioSession(PackageCodec.Defaults());
        }
        catch (Exception ex) when (DataError(ex))
        {
            Notice($"{CurrentExternalLabel} 载入失败，已回退：{ex.Message}", true);
            _origin = "内置包 · 外部包异常";
            return new StudioSession(PackageCodec.Defaults());
        }
    }

    private void RememberSource(PackageCodec.Decoded decoded)
    {
        _scene.ReloadTextures(_store.TexturesFolder);
        _sourceVersion = decoded.SourceVersion;
        _sourceDiscarded = decoded.Discarded;
    }

    private void NotifyCatalogWarnings()
    {
        var warnings = _store.LastWarnings;
        if (warnings.Count == 0)
            return;
        string summary = warnings.Count == 1
            ? $"资产库跳过 1 个异常文件：{warnings[0]}"
            : $"资产库跳过 {warnings.Count} 个异常文件：{warnings[0]}（其余 {warnings.Count - 1} 项略）";
        Notice(summary, true);
    }

    private async Task<int> Ask(string prompt, string accept, string? discard = null)
    {
        _modal = true;
        try
        {
            var dialog = new Window
            {
                Title = AppTitle, Width = 390, CanResize = false,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var yes = ActionButton(accept, () => dialog.Close(1), true);
            var cancel = ActionButton("取消", () => dialog.Close(0));
            cancel.IsCancel = true;
            var row = discard == null ? Row(yes, cancel) : Row(yes, ActionButton(discard, () => dialog.Close(2)), cancel);
            dialog.Content = new Border { Padding = new Thickness(18), Child = Stack(Label(prompt, 14, true), row) };
            return await dialog.ShowDialog<int>(this);
        }
        finally
        {
            _modal = false;
            _scene.View.RequestRender();
        }
    }

    private async void OpenFolderCommand()
    {
        if (_modal || !await MayDiscard()) return;
        IReadOnlyList<IStorageFolder> picked;
        _modal = true;
        try
        {
            IStorageFolder? start = Directory.Exists(_store.Folder)
                ? await StorageProvider.TryGetFolderFromPathAsync(_store.Folder)
                : null;
            picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择角色工作区文件夹",
                AllowMultiple = false,
                SuggestedStartLocation = start
            });
        }
        finally
        {
            _modal = false;
            _scene.View.RequestRender();
        }
        if (picked.Count == 0) return;
        string? selectedPath = picked[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            Notice("所选文件夹不是本地目录，保留当前工作区", true);
            return;
        }
        string targetFile = Path.Combine(selectedPath, "studio.json");
        if (!File.Exists(targetFile))
        {
            Notice("该文件夹下未找到 studio.json，保留当前工作区", true);
            return;
        }
        try
        {
            var decoded = _store.SwitchFolder(selectedPath);
            _editor.Reload(decoded.Package);
            _selected = null;
            _trial = null;
            _origin = CurrentExternalLabel;
            RememberSource(decoded);
            Refresh();
            if (decoded.Discarded is { Length: > 0 })
                Notice($"工作包包含多个角色，已保留「{_editor.Actor.Name}」，未载入：{string.Join("、", decoded.Discarded)}", true);
            else if (_store.LastWarnings.Count > 0)
                NotifyCatalogWarnings();
            else
                Notice($"已打开工作区：{_store.DisplayName}");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException || DataError(ex))
        {
            Notice($"打开文件夹失败，保留现场：{ex.Message}", true);
        }
    }

    private async void SaveCommand() => await Save();

    private async Task<bool> Save()
    {
        try
        {
            bool force = _store.NeedsConfirmation();
            if (force && await Ask("磁盘包已改变或无法载入。保留备份并覆盖 studio.json？", "备份并保存") != 1) return false;
            if (_sourceVersion < PackageCodec.CurrentSchemaVersion)
            {
                // 首次保存会把文件升级为 schemaVersion 3：旧版程序无法再打开；v1 多角色包的其他角色不再保留。
                string others = _sourceDiscarded is { Length: > 0 }
                    ? $"，另外 {_sourceDiscarded.Length} 个角色（{string.Join("、", _sourceDiscarded)}）将不再保留" : "";
                if (await Ask($"当前文件是旧版格式（v{_sourceVersion}）。保存后将升级为 v{PackageCodec.CurrentSchemaVersion}{others}，旧版程序将无法打开。", "升级并保存") != 1) return false;
            }
            _store.Save(Pack, force);
            _editor.MarkSaved();
            _origin = CurrentExternalLabel;
            _sourceVersion = PackageCodec.CurrentSchemaVersion;
            _sourceDiscarded = [];
            Notice(_trial == null ? "工作包已保存" : "已保存，未包含试穿");
            Refresh(false);
            return true;
        }
        catch (Exception ex) when (DataError(ex))
        {
            Notice($"{CurrentExternalLabel} 保存失败：{ex.Message}", true);
            return false;
        }
    }

    private async Task<bool> MayDiscard()
    {
        if (!_editor.Dirty) return true;
        int result = await Ask("还有未保存的修改。是否先保存？", "保存", "放弃");
        return result == 2 || result == 1 && await Save();
    }

    private async void ReloadCommand()
    {
        if (!await MayDiscard()) return;
        try
        {
            string? previous = Player.Current?.Id;
            var decoded = _store.Read();
            _editor.Reload(decoded.Package);
            _origin = CurrentExternalLabel;
            _trial = null;
            RememberSource(decoded);
            Refresh();
            if (decoded.Discarded is { Length: > 0 })
                Notice($"工作包包含多个角色，已保留「{_editor.Actor.Name}」，未载入：{string.Join("、", decoded.Discarded)}", true);
            else if (_store.LastWarnings.Count > 0)
                NotifyCatalogWarnings();
            else
                Notice(previous != null && Player.Current == null ? "原动作不可用，已回待机" : "工作包已重载");
        }
        catch (Exception ex) when (DataError(ex))
        {
            Notice($"{CurrentExternalLabel} 重载失败，保留现场：{ex.Message}", true);
        }
    }

    private async void DefaultsCommand()
    {
        if (!await MayDiscard()) return;
        _editor = new StudioSession(PackageCodec.Defaults(), unsaved: true);
        _selected = null;
        _origin = "内置包";
        _trial = null;
        _sourceVersion = PackageCodec.CurrentSchemaVersion;
        _sourceDiscarded = [];
        Notice("已恢复内置包，保存后才替换磁盘文件");
        Refresh();
    }

    private async void ClosingWindow(object? sender, WindowClosingEventArgs args)
    {
        if (_closing || !_editor.Dirty) return;
        args.Cancel = true;
        if (_modal || !await MayDiscard()) return;
        _closing = true;
        Close();
    }
}

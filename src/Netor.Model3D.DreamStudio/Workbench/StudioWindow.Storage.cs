using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Storage;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private const string External = "data/studio.json";
    private static bool DataError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException;

    private StudioSession LoadStartup()
    {
        try
        {
            var decoded = _store.Read();
            var session = new StudioSession(decoded.Package);
            _origin = External;
            RememberSource(decoded);
            if (decoded.Discarded is { Length: > 0 })
                Notice($"工作包包含多个角色，已保留「{session.Actor.Name}」，未载入：{string.Join("、", decoded.Discarded)}", true);
            return session;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new StudioSession(PackageCodec.Defaults());
        }
        catch (Exception ex) when (DataError(ex))
        {
            Notice($"{External} 载入失败，已回退：{ex.Message}", true);
            _origin = "内置包 · 外部包异常";
            return new StudioSession(PackageCodec.Defaults());
        }
    }

    private void RememberSource(PackageCodec.Decoded decoded)
    {
        _sourceVersion = decoded.SourceVersion;
        _sourceDiscarded = decoded.Discarded;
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

    private async void SaveCommand() => await Save();

    private async Task<bool> Save()
    {
        try
        {
            bool force = _store.NeedsConfirmation();
            if (force && await Ask("磁盘包已改变或无法载入。保留备份并覆盖 studio.json？", "备份并保存") != 1) return false;
            if (_sourceVersion < 2)
            {
                // 首次保存会把文件升级为 schemaVersion 2：旧版程序无法再打开，其他角色不再保留。
                string others = _sourceDiscarded is { Length: > 0 }
                    ? $"，另外 {_sourceDiscarded.Length} 个角色（{string.Join("、", _sourceDiscarded)}）将不再保留" : "";
                if (await Ask($"当前文件是旧版格式。保存后将升级为新格式{others}，旧版程序将无法打开。", "升级并保存") != 1) return false;
            }
            _store.Save(Pack, force);
            _editor.MarkSaved();
            _origin = External;
            _sourceVersion = 2;
            _sourceDiscarded = [];
            Notice(_trial == null ? "工作包已保存" : "已保存，未包含试穿");
            Refresh(false);
            return true;
        }
        catch (Exception ex) when (DataError(ex))
        {
            Notice($"{External} 保存失败：{ex.Message}", true);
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
            _origin = External;
            _trial = null;
            RememberSource(decoded);
            Refresh();
            Notice(previous != null && Player.Current == null ? "原动作不可用，已回待机" : "工作包已重载");
            if (decoded.Discarded is { Length: > 0 })
                Notice($"工作包包含多个角色，已保留「{_editor.Actor.Name}」，未载入：{string.Join("、", decoded.Discarded)}", true);
        }
        catch (Exception ex) when (DataError(ex))
        {
            Notice($"{External} 重载失败，保留现场：{ex.Message}", true);
        }
    }

    private async void DefaultsCommand()
    {
        if (!await MayDiscard()) return;
        _editor = new StudioSession(PackageCodec.Defaults(), unsaved: true);
        _selected = null;
        _origin = "内置包";
        _trial = null;
        _sourceVersion = 2;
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

using System.Diagnostics;
using Avalonia.Platform.Storage;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private readonly CancellationTokenSource _shapeLifetime = new();
    private const string ShapeSuffix = ".shape.json";
    private static readonly FilePickerFileType ShapeFileType = new("调参预设 (*.shape.json)")
    {
        Patterns = ["*.shape.json"]
    };

    private async void OpenMeshCommand()
    {
        if (IsReference || _closing || _modal) return;
        var token = _shapeLifetime.Token;
        _modal = true;
        try
        {
            var obj = new FilePickerFileType("OBJ 模型 (*.obj)") { Patterns = ["*.obj"] };
            using var file = await PickShapeFileAsync("选择本地 OBJ 模型", obj);
            if (file is null || _closing || token.IsCancellationRequested) return;
            string path = LocalShapePath(file);
            if (!Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择本地 .obj 文件。");
            StudioWindow.OpenShapeMesh(path).Show();
        }
        catch (Exception ex)
        {
            if (!_closing && !token.IsCancellationRequested) ShapeFileError("打开模型", ex);
        }
        finally
        {
            _modal = false;
            if (!_closing) _scene.View.RequestRender();
        }
    }

    private async void SaveShapeCommand() => await ShapePresetAsync(save: true);

    private async void LoadShapeCommand() => await ShapePresetAsync(save: false);

    private async Task ShapePresetAsync(bool save)
    {
        if (!CanShapeMesh) return;
        var token = _shapeLifetime.Token;
        try
        {
            // 在 _modal 禁用编辑前提交滑块最后一帧，预设本身不与拖动合并。
            EndShapeGesture();
            _modal = true;
            UpdateShapeControls();
            string hash = _scene.ReferenceSourceSha256 ?? throw new InvalidDataException("请先重读模型。");
            var actor = Actor;
            var savedShape = Actor;
            bool Current() => !_closing && !token.IsCancellationRequested && _shapeLoaded &&
                _scene.ReferenceSourceSha256 == hash && ReferenceEquals(Actor, actor);

            using var file = save
                ? await PickShapeDestinationAsync()
                : await PickShapeFileAsync("载入调参预设", ShapeFileType);
            if (file is null || !Current()) return;
            string path = LocalShapePath(file);
            if (save)
            {
                string target = ShapeDestination(path);
                bool replace = await CheckShapeDestinationAsync(path, target, hash, actor, token);
                if (!Current()) return;
                await ReferenceShapePresetStore.SaveAsAsync(target, hash, actor, token, replace);
                if (Current())
                {
                    if (ReferenceEquals(Actor, savedShape) && _scene.ReferenceSourceSha256 == hash)
                        SetSavedShapeBaseline(savedShape, hash);
                    else RefreshShapeDirtyIndicator();
                    ReferenceStatus($"已保存预设：{Path.GetFileName(target)}");
                }
            }
            else
            {
                if (!path.EndsWith(ShapeSuffix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 .shape.json 预设。");
                var next = await ReferenceShapePresetStore.LoadAsync(path, hash, actor, token);
                if (Current() && ApplyReferenceShape(next, gesture: null))
                    UpdateShapeControls();
            }
        }
        catch (Exception ex)
        {
            if (!_closing && !token.IsCancellationRequested) ShapeFileError(save ? "保存预设" : "载入预设", ex);
        }
        finally
        {
            _modal = false;
            if (!_closing)
            {
                UpdateShapeControls();
                _scene.View.RequestRender();
            }
        }
    }

    private async Task<IStorageFile?> PickShapeFileAsync(string title, FilePickerFileType type)
    {
        if (!StorageProvider.CanOpen) throw new NotSupportedException("当前系统不支持打开文件。");
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [type]
        });
        return files.Count == 0 ? null : files[0];
    }

    private Task<IStorageFile?> PickShapeDestinationAsync()
    {
        if (!StorageProvider.CanSave) throw new NotSupportedException("当前系统不支持另存文件。");
        return StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "另存调参预设",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_referencePath) + ShapeSuffix,
            DefaultExtension = "shape.json",
            FileTypeChoices = [ShapeFileType],
            ShowOverwritePrompt = true
        });
    }

    private static async Task<bool> CheckShapeDestinationAsync(string selected, string target, string hash,
        Character actor, CancellationToken token)
    {
        // 原生覆盖确认只针对选择器返回的路径。补齐后缀不能绕开确认。
        try
        {
            _ = await ReferenceShapePresetStore.LoadAsync(target, hash, actor, token);
        }
        catch (FileNotFoundException)
        {
            // 目标不存在时用不覆盖重命名，避免并发创建的新文件被替换。
            return false;
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("目标不是当前模型的有效预设，或保存位置不受支持。请另选文件。", ex);
        }
        if (target != selected)
            throw new IOException("补齐后缀后文件已存在，请直接选择该预设并确认覆盖。");
        return true;
    }

    private static string ShapeDestination(string path)
    {
        if (path.EndsWith(ShapeSuffix, StringComparison.OrdinalIgnoreCase)) return path;
        if (path.EndsWith(".shape", StringComparison.OrdinalIgnoreCase)) return path + ".json";
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return path[..^5] + ShapeSuffix;
        return path + ShapeSuffix;
    }

    private static string LocalShapePath(IStorageFile file)
    {
        string? path = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network))
            throw new InvalidDataException("请选择本地磁盘上的文件。");
        return path;
    }

    private void ShapeFileError(string operation, Exception ex)
    {
        Trace.TraceError("Studio {0}: {1}\n{2}", operation, ex.GetType().Name, ex.StackTrace);
        string text = $"{operation}失败：{ex.Message}";
        if (IsReference) ReferenceStatus(text, error: true);
        else Notice(text, error: true);
    }
}

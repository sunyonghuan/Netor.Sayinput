using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Netor.Model3D.DreamStudio.Storage;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    // 只有原构造函数传入 null。参数错误也必须留在参考窗口。
    private readonly string? _referencePath;
    private CancellationTokenSource? _referenceLoad;
    private bool IsReference => _referencePath is not null;

    private bool IsShapeMesh { get; }
    private bool _shapeLoaded;
    private bool CanShapeMesh => IsShapeMesh && _shapeLoaded && _referenceLoad is null && !_closing && !_modal;

    internal static StudioWindow OpenShapeMesh(string path) => new(initialFolder: null, referencePath: path ?? "", shapeMesh: true);

    internal static StudioWindow OpenReference(string path) => new(initialFolder: null, referencePath: path ?? "");

    private void InitializeReference()
    {
        if (IsShapeMesh) _scene.ReferenceShapeRolledBack += RestoreReferenceShape;
        _workspace.Text = IsShapeMesh ? "参考网格 · 调参" : "参考网格 · 只读";
        _workspace.MaxWidth = 200;
        _scene.ShowAxes = false;
        _scene.ShowGrid = true;
        // 调参需为最大身高留出余量，改变身高时不自动调整镜头。
        _scene.Magnify(IsShapeMesh ? 1f : 1.12f);
        _scene.Angle(-.58f);
        Opened += (_, _) => ReloadReference();
        Closed += (_, _) =>
        {
            _closing = true;
            if (IsShapeMesh)
            {
                _scene.ReferenceShapeRolledBack -= RestoreReferenceShape;
                CancelBodyPreview();
            }
            _referenceLoad?.Cancel();
        };
    }

    private void ReferenceHotkey(object? sender, KeyEventArgs e)
    {
        if (_closing) return;
        if (_modal) return;
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.F6) Fold();
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.R) ReloadReference();
        else if (IsShapeMesh && e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O) LoadShapeCommand();
        else if (IsShapeMesh && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.S) SaveShapeCommand();
        else if (IsShapeMesh && e.KeyModifiers == KeyModifiers.Control && e.Key is Key.Z or Key.Y)
            MoveShapeHistory(redo: e.Key == Key.Y);
        else return;
        e.Handled = true;
    }

    private void ReloadReference()
    {
        if (_closing) return;
        if (string.IsNullOrWhiteSpace(_referencePath))
        {
            string option = IsShapeMesh ? "--shape-mesh" : "--studio-mesh";
            ReferenceStatus($"启动参数不正确。用法：{option} <一个本地.obj>", error: true);
            return;
        }
        if (_modal) return;
        if (CanShapeMesh) EndShapeGesture();
        _referenceLoad?.Cancel();
        _ = LoadReferenceAsync(_referencePath);
    }

    private async Task LoadReferenceAsync(string path)
    {
        using var request = new CancellationTokenSource();
        _referenceLoad = request;
        var token = request.Token;
        try
        {
            if (IsShapeMesh) UpdateShapeControls();
            ReferenceStatus("正在读取参考网格…");
            var result = await Task.Run(() => ObjMeshReader.ReadWithHash(path, token), token).ConfigureAwait(true);
            var mesh = result.Mesh;
            if (_closing || request != _referenceLoad || token.IsCancellationRequested) return;
            if (IsShapeMesh)
            {
                var restore = Editor.CaptureHistory();
                _scene.ShowReference(mesh, Actor, result.SourceSha256);
                _restoreShapeHistory = restore;
                if (!_shapeLoaded && _tab == 1) _scene.FocusFace(true);
                _shapeLoaded = true;
                string? savedSource = _shapePresetState.SourceSha256;
                if (savedSource is null || !string.Equals(savedSource, result.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    SetSavedShapeBaseline(Actor, result.SourceSha256);
                else
                    RefreshShapeDirtyIndicator();
            }
            else _scene.ShowReference(mesh, sourceSha256: result.SourceSha256);
            _workspace.Text = IsShapeMesh ? $"调参预览 · {mesh.Name}" : $"只读预览 · {mesh.Name}";
            ToolTip.SetTip(_workspace, mesh.Name);
            ReferenceStatus("");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 重读或关闭时，不覆盖新请求的提示。
        }
        catch (Exception ex)
        {
            if (_closing || request != _referenceLoad) return;
            // 文件路径只显示在本机，诊断日志不记录异常中的文件名。
            Trace.TraceError("Studio OBJ: {0}\n{1}", ex.GetType().Name, ex.StackTrace);
            ReferenceStatus($"参考网格加载失败：{ex.Message}", error: true);
        }
        finally
        {
            if (request == _referenceLoad)
            {
                _referenceLoad = null;
                if (IsShapeMesh && !_closing) UpdateShapeControls();
            }
        }
    }

    private void ReferenceStatus(string text, bool error = false)
    {
        _message.Foreground = error ? Error : Muted;
        _message.Text = text;
        _message.IsVisible = text.Length > 0;
        ToolTip.SetTip(_message, text);
    }
}

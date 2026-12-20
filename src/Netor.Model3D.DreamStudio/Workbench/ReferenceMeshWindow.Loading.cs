using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using Arc = TKCode.Arc;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class ReferenceMeshWindow
{
    private CancellationTokenSource? _load;
    // 保留上一份可用场景，避免视口挂接后才收到的 RendererError 让用户丢失旧图。
    private PreviewState? _current;
    private PreviewState? _previous;
    private ReferenceMeshScene? Scene => _current?.Scene;

    private void Reload() => RequestFile(_requested);

    private void RequestFile(int index)
    {
        if (_closed || index < 0 || index >= _paths.Length || (_load is not null && index == _requested)) return;
        _load?.Cancel();
        _requested = index;
        for (int i = 0; i < _files.Count; i++)
            _files[i].Variant = i == index ? Arc.ButtonVariant.Primary : Arc.ButtonVariant.Secondary;
        _reload.IsEnabled = false;
        Notice($"正在读取第 {index + 1} 个文件…");
        _ = LoadAsync(_paths[index]);
    }

    private async Task LoadAsync(string path)
    {
        using var request = new CancellationTokenSource();
        _load = request;
        var token = request.Token;
        try
        {
            var mesh = await Task.Run(() => ObjMeshReader.Read(path, token), token).ConfigureAwait(true);
            if (_closed || request != _load) return;
            ShowMesh(mesh);
            Notice("");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 切换文件或关闭窗口时，不覆盖新请求的提示。
        }
        catch (Exception ex)
        {
            if (!_closed && request == _load)
                ReportError($"第 {_requested + 1} 个文件加载失败，请检查后重载", ex);
        }
        finally
        {
            if (request == _load)
            {
                _load = null;
                if (!_closed) _reload.IsEnabled = true;
            }
        }
    }

    private void ShowMesh(ReferenceMesh mesh)
    {
        if (_previous is not null)
        {
            ReleaseScene(_previous.Scene);
            _previous = null;
        }
        var next = new ReferenceMeshScene();
        try
        {
            if (Scene is { } active) next.CopyCameraFrom(active);
            next.SetMesh(mesh);
            next.SetDisplayMode(_mode);
            next.View.IsHitTestVisible = false;
            next.View.PropertyChanged += RendererChanged;
            EndGesture();
            _viewport.Child = next.View;
            if (next.View.RendererError is { } error) throw new InvalidOperationException($"渲染失败：{error}");
        }
        catch
        {
            _viewport.Child = Scene?.View;
            ReleaseScene(next);
            throw;
        }
        if (_current is { } current) _previous = current with { Selection = _selection.Text ?? PickHint };
        _renderer.IsVisible = false;
        Display(new PreviewState(next, mesh, _requested, PickHint));
    }

    private void Display(PreviewState state)
    {
        _current = state;
        var mesh = state.Mesh;
        _selection.Text = state.Selection;
        _title.Text = $"{state.Index + 1}    {mesh.Name}";
        ToolTip.SetTip(_title, _paths[state.Index]);
        _stats.Text = $"顶点 {mesh.Positions.Count:N0}   面 {mesh.Triangles.Count:N0}   边 {state.Scene.EdgeCount:N0}\n" +
            $"最小  {Coordinates(mesh.Bounds.Min)}\n最大  {Coordinates(mesh.Bounds.Max)}";
    }

    private void RendererChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_closed || e.Property != Arc.Viewport3D.RendererErrorProperty || sender != Scene?.View) return;
        // 不在渲染或布局回调内切换可视树。排队期间窗口可能已关闭或用户已换图。
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_closed || _current is not { } failed || sender != failed.Scene.View) return;
            if (failed.Scene.View.RendererError is not { } error)
            {
                _renderer.IsVisible = false;
                return;
            }
            if (_previous is { } previous)
            {
                _previous = null;
                EndGesture();
                previous.Scene.SetDisplayMode(_mode);
                _viewport.Child = previous.Scene.View;
                Display(previous);
                ReleaseScene(failed.Scene);
            }
            _renderer.Text = $"第 {failed.Index + 1} 个文件渲染失败，请重载：{error}";
            _renderer.IsVisible = true;
        });
    }

    private void ReleaseScenes()
    {
        if (_current is not null) ReleaseScene(_current.Scene);
        if (_previous is not null) ReleaseScene(_previous.Scene);
        _current = _previous = null;
    }

    private void ReleaseScene(ReferenceMeshScene scene)
    {
        scene.View.PropertyChanged -= RendererChanged;
        scene.Dispose();
    }

    private void ReportError(string message, Exception ex)
    {
        // 异常消息可能含本机完整路径，仅在界面展示，不写入诊断输出。
        Trace.TraceError("{0}: {1}\n{2}", message, ex.GetType().Name, ex.StackTrace);
        Notice($"{message}：{ex.Message}", true);
    }

    private void Notice(string text, bool error = false)
    {
        _status.Foreground = error ? Error : Teal;
        _status.Text = text;
        _status.IsVisible = text.Length > 0;
    }

    private sealed record PreviewState(ReferenceMeshScene Scene, ReferenceMesh Mesh, int Index, string Selection);
}

using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class ReferenceMeshWindow
{
    private const double DragThresholdDip = 4;
    private IPointer? _pointer;
    private Point _last;
    private bool _panning;
    private bool _dragging;

    private void ConnectViewport()
    {
        // 固定容器接收输入，换图时不必重绑。容器无边距，坐标与视口同为 DIP。
        _viewport.PointerPressed += (_, e) =>
        {
            if (_pointer is not null || Scene is null) return;
            var point = e.GetCurrentPoint(_viewport);
            _panning = point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed;
            if (!_panning && !point.Properties.IsLeftButtonPressed) return;
            _pointer = e.Pointer;
            _last = point.Position;
            _dragging = false;
            e.Pointer.Capture(_viewport);
            e.Handled = true;
        };
        _viewport.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _pointer || Scene is not { } scene) return;
            var point = e.GetPosition(_viewport);
            var delta = new Avalonia.Vector(point.X - _last.X, point.Y - _last.Y);
            if (!_dragging && IsClick(delta)) return;
            _dragging = true;
            if (_panning) scene.Pan((float)delta.X, (float)delta.Y);
            else scene.Rotate((float)delta.X, (float)delta.Y);
            _last = point;
            e.Handled = true;
        };
        _viewport.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _pointer) return;
            var point = e.GetPosition(_viewport);
            EndGesture();
            if (!_panning && !_dragging && IsClick(new Avalonia.Vector(point.X - _last.X, point.Y - _last.Y))) Pick(point);
            e.Handled = true;
        };
        _viewport.PointerCaptureLost += (_, _) => _pointer = null;
        _viewport.PointerWheelChanged += (_, e) =>
        {
            Scene?.Zoom((float)e.Delta.Y);
            e.Handled = true;
        };
    }

    private static bool IsClick(Avalonia.Vector delta) =>
        delta.X * delta.X + delta.Y * delta.Y < DragThresholdDip * DragThresholdDip;

    private void EndGesture()
    {
        _pointer?.Capture(null);
        _pointer = null;
    }

    private void Pick(Point point)
    {
        if (_current is not { Scene: var scene, Mesh: var mesh }) return;
        if (scene.Pick((float)point.X, (float)point.Y) is not { } hit)
        {
            _selection.Text = PickHint;
            return;
        }
        // OBJ 编号从 1 开始，只有索引原始位置表时才减 1。
        string Vertex(MeshCorner corner) => $"{corner.VertexId}    {Coordinates(mesh.Positions[corner.VertexId - 1])}";
        var face = hit.Triangle;
        _selection.Text = $"面 {face.FaceId}\nA   {Vertex(face.A)}\nB   {Vertex(face.B)}\nC   {Vertex(face.C)}\n" +
            $"最近顶点 {hit.VertexId}\n{Coordinates(hit.Position)}";
    }

    private static string Coordinates(Vector3 p) => FormattableString.Invariant($"({p.X:R}, {p.Y:R}, {p.Z:R})");

    private void ResetCamera() => Scene?.Reset();

    private void Hotkey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.R) Reload();
        else if (e.KeyModifiers != KeyModifiers.None) return;
        else if (e.Key == Key.R) ResetCamera();
        else
        {
            int index = (int)e.Key switch
            {
                >= (int)Key.D1 and <= (int)Key.D8 => (int)e.Key - (int)Key.D1,
                >= (int)Key.NumPad1 and <= (int)Key.NumPad8 => (int)e.Key - (int)Key.NumPad1,
                _ => -1
            };
            if (index < 0 || index >= _paths.Length) return;
            RequestFile(index);
        }
        e.Handled = true;
    }
}

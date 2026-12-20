using System.Numerics;
using Avalonia.Media;
using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc;
using TKCode.Arc.Graphics3D;
using TKCode.Arc.Graphics3D.Rhi;

namespace Netor.Model3D.DreamStudio.Rendering;

internal enum MeshDisplayMode { Solid, Wireframe, Overlay }

internal sealed class ReferenceMeshScene : IDisposable
{
    private readonly Scene _scene = new() { Background = ColorF.FromHex(0x10161F) };
    private readonly WorkbenchCamera _camera = new();
    private readonly PhongMaterial _clay = new()
    {
        Color = ColorF.FromHex(0xBEC9D3), Side = Side.Double, Specular = new(.01f, .01f, .01f), Shininess = 12,
        PolygonOffsetFactor = 1, PolygonOffsetUnits = 1
    };
    private readonly LineMaterial _ink = new() { Color = ColorF.FromHex(0x243B50), DepthWrite = false };
    private readonly LineMaterial _accent = new() { Color = ColorF.FromHex(0xFF9E35), DepthWrite = false };
    private ReferenceMeshGeometry? _geometry;
    private Mesh? _surface;
    private LineSegments? _wire;
    private LineSegments? _highlight;
    private MeshDisplayMode _mode = MeshDisplayMode.Overlay;
    private Vector3 _center;
    private float _yaw, _pitch, _zoom = 1;
    private bool _disposed;

    public Viewport3D View { get; } = new()
    {
        RenderMode = Viewport3DRenderMode.OnDemand, ToneMapping = ToneMapping.None,
        Samples = 4, AutoAspect = false, StageBrush = Brushes.Black, Focusable = true
    };
    public int EdgeCount => _geometry?.EdgeCount ?? 0;

    public ReferenceMeshScene()
    {
        _scene.Add(new DirectionalLight(ColorF.White, 1.4f) { Position = new(-4, 6, 6) },
            new HemisphereLight(ColorF.White, ColorF.FromHex(0xC3D6DF), 1.22f),
            new DirectionalLight(ColorF.FromHex(0xD3E5FF), .85f) { Position = new(4, 2, -5) });
        View.Scene = _scene;
        View.Camera = _camera;
        View.SizeChanged += (_, _) => Project();
    }

    internal void CopyCameraFrom(ReferenceMeshScene previous)
    {
        _yaw = previous._yaw;
        _pitch = previous._pitch;
        _center = previous._center;
        _zoom = previous._zoom;
        Project();
    }

    public void SetMesh(ReferenceMesh mesh)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var geometry = new ReferenceMeshGeometry(mesh);
        var surface = new Mesh(geometry.Surface, _clay) { Name = "reference.surface" };
        var wire = new LineSegments(geometry.Lines, _ink) { Name = "reference.edges", RenderOrder = 1 };
        try
        {
            _scene.Add(surface, wire);
        }
        catch
        {
            surface.RemoveFromParent();
            wire.RemoveFromParent();
            geometry.Dispose();
            throw;
        }
        ClearMesh();
        _geometry = geometry;
        _surface = surface;
        _wire = wire;
        SetDisplayMode(_mode);
        Project();
    }

    public void SetDisplayMode(MeshDisplayMode mode)
    {
        _mode = mode;
        if (_surface is null || _wire is null) return;
        _surface.Visible = mode != MeshDisplayMode.Wireframe;
        _wire.Visible = mode != MeshDisplayMode.Solid;
        _ink.Color = ColorF.FromHex(mode == MeshDisplayMode.Wireframe ? 0x82C7EEu : 0x243B50u);
        View.RequestRender();
    }

    public void Rotate(float dx, float dy)
    {
        _yaw += dx * .011f;
        _pitch = Math.Clamp(_pitch + dy * .008f, -1.53f, 1.53f);
        Project();
    }

    public void Angle(float radians)
    {
        _yaw = radians;
        _pitch = 0;
        Project();
    }

    public void Pan(float dx, float dy)
    {
        float height = (float)View.Bounds.Height;
        if (height < 1) return;
        float span = 2 * WorkbenchCamera.Distance * MathF.Tan(_camera.Fov * MathF.PI / 360);
        var move = Vector3.Transform(new Vector3(-dx, dy, 0), _camera.WorldRotation) * (span / height);
        _center = Vector3.Clamp(_center + move, new Vector3(-5), new Vector3(5));
        Project();
    }

    public void Zoom(float wheelDelta)
    {
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.16f, wheelDelta), .4f, 20f);
        Project();
    }

    public void Reset()
    {
        _center = Vector3.Zero;
        _zoom = 1;
        Angle(0);
    }

    private void Project()
    {
        float width = (float)View.Bounds.Width, height = (float)View.Bounds.Height;
        if (_disposed || !WorkbenchCamera.ValidViewport(width, height)) return;
        _camera.FrameReference(width, height, _yaw, _pitch, _zoom, _center);
        View.RequestRender();
    }

    public MeshPick? Pick(float x, float y)
    {
        float width = (float)View.Bounds.Width, height = (float)View.Bounds.Height;
        if (_geometry is null || !WorkbenchCamera.ValidViewport(width, height)) return null;
        var target = _camera.Unproject(new Vector3(2 * x / width - 1, 1 - 2 * y / height, .5f));
        var hit = _geometry.Pick(_camera.Position, Vector3.Normalize(target - _camera.Position));
        ClearHighlight();
        if (hit is { } selected)
        {
            var t = selected.Triangle;
            var a = _geometry.Point(t.A.VertexId);
            var b = _geometry.Point(t.B.VertexId);
            var c = _geometry.Point(t.C.VertexId);
            var focus = _geometry.Point(selected.VertexId);
            var horizontal = Vector3.Transform(Vector3.UnitX, _camera.WorldRotation) * (.035f / _zoom);
            var vertical = Vector3.Transform(Vector3.UnitY, _camera.WorldRotation) * (.035f / _zoom);
            Vector3[] points = [a, b, b, c, c, a, focus - horizontal, focus + horizontal, focus - vertical, focus + vertical];
            var g = new BufferGeometry { Topology = PrimitiveTopology.Lines };
            g.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(points));
            _highlight = new LineSegments(g, _accent) { Name = "reference.pick", RenderOrder = 2 };
            _scene.Add(_highlight);
        }
        View.RequestRender();
        return hit;
    }

    private void ClearHighlight()
    {
        _highlight?.RemoveFromParent();
        _highlight?.Geometry.Dispose();
        _highlight = null;
    }

    private void ClearMesh()
    {
        ClearHighlight();
        _surface?.RemoveFromParent();
        _wire?.RemoveFromParent();
        _geometry?.Dispose();
        _geometry = null;
        _wire = null;
        _surface = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearMesh();
        _accent.Dispose();
        _ink.Dispose();
        _clay.Dispose();
    }
}

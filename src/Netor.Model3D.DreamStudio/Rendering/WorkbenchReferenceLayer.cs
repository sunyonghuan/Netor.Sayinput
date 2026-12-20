using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

// 只拥有工作台中的静态灰模和上一帧可恢复的几何与材质，不另建视口、相机或帧时钟。
internal sealed class WorkbenchReferenceLayer(Scene scene) : IDisposable
{
    private Frame? _active;
    private Frame? _previous;
    private bool _disposed;

    internal Mesh? Current => _active?.Surface;

    internal Character? CurrentShape => _active?.Geometry.Shape;
    internal string? SourceSha256 => _active?.SourceSha256;

    internal void ShowShape(Character actor)
    {
        if (_active is not { } active || active.Geometry.Shape is null)
            throw new InvalidOperationException("当前没有可调参的模型。");
        Show(active.Geometry.Source, actor, active.SourceSha256);
    }

    internal void Show(ReferenceMesh mesh, Character? shape = null, string? sourceSha256 = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var geometry = new ReferenceMeshGeometry(mesh, includeWire: false, shape: shape);
        PhongMaterial? material = null;
        Mesh? candidate = null;
        try
        {
            material = Figure.CreatePlaster();
            if (shape is not null) ReferenceAppearance.Apply(material, shape);
            candidate = new Mesh(geometry.Surface, material)
            {
                Name = "workbench.reference",
                Position = new(0, geometry.GroundOffset, 0)
            };
            scene.Add(candidate);
        }
        catch
        {
            candidate?.RemoveFromParent();
            material?.Dispose();
            geometry.Dispose();
            throw;
        }

        _previous?.Dispose();
        _previous = _active;
        _previous?.Surface.RemoveFromParent();
        _active = new Frame(candidate, geometry, material, sourceSha256);
    }

    internal bool Rollback(Mesh failed)
    {
        if (_active is not { } active || !ReferenceEquals(active.Surface, failed)) return false;
        if (_previous is { } previous) scene.Add(previous.Surface);
        active.Dispose();
        _active = _previous;
        _previous = null;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active?.Dispose();
        _previous?.Dispose();
        _active = _previous = null;
    }

    private sealed record Frame(Mesh Surface, ReferenceMeshGeometry Geometry, PhongMaterial Material,
        string? SourceSha256) : IDisposable
    {
        public void Dispose()
        {
            Surface.RemoveFromParent();
            Geometry.Dispose();
            Material.Dispose();
        }
    }
}

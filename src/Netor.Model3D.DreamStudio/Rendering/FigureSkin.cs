using System.Numerics;
using System.Runtime.InteropServices;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

// 只写动态顶点和法线。每次从原始绑定空间求值，反复定格、试穿不会累积变形。
internal sealed class FigureSkin
{
    private readonly BufferGeometry _geometry;
    private readonly VertexAttribute _position;
    private readonly Vector3[] _rest;
    private readonly FigureNormals _normals;
    private readonly List<Blend> _blends;

    public FigureSkin(BufferGeometry geometry, List<Blend> blends)
    {
        _geometry = geometry;
        _blends = blends;
        _position = geometry.GetAttribute(BufferGeometry.Position)!;
        _position.Dynamic = true;
        _normals = new FigureNormals(geometry);
        _rest = MemoryMarshal.Cast<float, Vector3>(_position.FloatData.AsSpan()).ToArray();
    }

    public void Update()
    {
        var vertices = MemoryMarshal.Cast<float, Vector3>(_position.FloatData.AsSpan());
        foreach (var (start, end, bone, weight) in _blends)
        {
            var transform = weight >= 1 ? bone.Skin : Matrix4x4.Lerp(bone.ParentSkin, bone.Skin, weight);
            for (int i = start; i < end; i++)
                vertices[i] = Vector3.Transform(_rest[i], transform);
        }
        _position.NeedsUpdate();
        _normals.Update(vertices);
        _geometry.InvalidateBounds();
    }

    internal readonly record struct Blend(int Start, int End, FigureBone Bone, float Weight);
}

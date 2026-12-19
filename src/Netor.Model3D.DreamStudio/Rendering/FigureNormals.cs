using System.Numerics;
using System.Runtime.InteropServices;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

// 腋窝、肘弯的变形不是纯旋转。按实际三角形面积加权，原地写入动态法线，不更换 GPU 缓冲区。
internal sealed class FigureNormals
{
    private readonly VertexAttribute _attribute;
    private readonly uint[] _indices;

    public FigureNormals(BufferGeometry geometry)
    {
        _attribute = geometry.GetAttribute(BufferGeometry.Normal)!;
        _attribute.Dynamic = true;
        _indices = (uint[])geometry.Index!;
    }

    public void Update(ReadOnlySpan<Vector3> points)
    {
        var normals = MemoryMarshal.Cast<float, Vector3>(_attribute.FloatData.AsSpan());
        normals.Clear();
        for (int i = 0; i < _indices.Length; i += 3)
        {
            int a = (int)_indices[i], b = (int)_indices[i + 1], c = (int)_indices[i + 2];
            var n = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
        for (int i = 0; i < normals.Length; i++)
            normals[i] = normals[i].LengthSquared() > 1e-24f ? Vector3.Normalize(normals[i]) : Vector3.UnitY;
        _attribute.NeedsUpdate();
    }
}

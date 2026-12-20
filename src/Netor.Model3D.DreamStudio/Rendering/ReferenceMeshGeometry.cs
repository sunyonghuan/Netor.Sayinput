using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc.Graphics3D;
using TKCode.Arc.Graphics3D.Rhi;

namespace Netor.Model3D.DreamStudio.Rendering;

internal readonly record struct MeshPick(MeshTriangle Triangle, int VertexId, Vector3 Position);

// 源网格保持不变。仅预览数据归一化：实体按角点展开以保留硬边，线框按源顶点对去重。
internal sealed class ReferenceMeshGeometry : IDisposable
{
    private readonly ReferenceMesh _mesh;
    internal ReferenceMesh Source => _mesh;
    internal Character? Shape { get; }
    private readonly Vector3[] _points;
    public BufferGeometry Surface { get; } = new();
    public BufferGeometry Lines { get; } = new() { Topology = PrimitiveTopology.Lines };
    public int EdgeCount => Lines.IndexCount / 2;
    public Vector3 Point(int id) => _points[id - 1];

    // 只以实际参与绘制的角点测量，孤立顶点不应把脚底推离地面。
    internal float GroundOffset { get; }

    public ReferenceMeshGeometry(ReferenceMesh mesh) : this(mesh, includeWire: true) { }

    internal ReferenceMeshGeometry(ReferenceMesh mesh, bool includeWire, Character? shape = null)
    {
        _mesh = mesh;
        Shape = shape;
        var (min, max) = mesh.Bounds;
        if (shape is not null)
        {
            if (mesh.Triangles.Count == 0) throw new InvalidDataException("模型没有可绘制的面。");
            min = new Vector3(float.PositiveInfinity);
            max = new Vector3(float.NegativeInfinity);
            foreach (var face in mesh.Triangles)
            {
                Include(face.A);
                Include(face.B);
                Include(face.C);
            }
            void Include(MeshCorner corner)
            {
                var point = mesh.Positions[corner.VertexId - 1];
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }
        var center = (min + max) * .5f;
        var size = max - min;
        float extent = Math.Max(Math.Max(size.X, size.Y), size.Z);
        if (!float.IsFinite(extent) || extent < 1e-12f) throw new InvalidDataException("Invalid mesh bounds.");
        if (shape is not null && size.Y < extent)
            throw new InvalidDataException("调参预览需要 Y 向上的直立人形，请使用只读模式检查该文件。");
        _points = new Vector3[mesh.Positions.Count];
        for (int i = 0; i < _points.Length; i++)
            _points[i] = (mesh.Positions[i] - center) * (CharacterRig.BaseHeight / extent);
        var faceShape = shape is null ? null : ReferenceFaceShape.Apply(shape, _points);
        var deformation = shape is null ? null : new ReferenceMeshShape(shape, _points);

        int count = 3 * mesh.Triangles.Count;
        Vector3[] corners = new Vector3[count], normals = new Vector3[count];
        HashSet<(int, int)>? visited = includeWire ? new(count / 2) : null;
        List<uint> indices = new(includeWire ? count : 0);
        float minY = float.PositiveInfinity;
        int cursor = 0;
        foreach (var t in mesh.Triangles)
        {
            Emit(t.A, t.B);
            Emit(t.B, t.C);
            Emit(t.C, t.A);
        }
        GroundOffset = -minY;
        try
        {
            Surface.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(corners));
            Surface.SetAttribute(BufferGeometry.Normal, VertexAttribute.Float(normals));
            if (includeWire)
            {
                Lines.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(_points));
                Lines.SetIndex(indices.ToArray());
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        void Emit(MeshCorner corner, MeshCorner next)
        {
            corners[cursor] = Point(corner.VertexId);
            minY = Math.Min(minY, corners[cursor].Y);
            var normal = mesh.Normals[corner.NormalId - 1];
            if (faceShape is not null) normal = faceShape.TransformNormal(corner.VertexId, normal);
            normals[cursor++] = Vector3.Normalize(deformation?.TransformNormal(corner.VertexId, normal) ?? normal);
            if (visited is null) return;
            int x = corner.VertexId, y = next.VertexId;
            if (!visited.Add(x < y ? (x, y) : (y, x))) return;
            indices.Add((uint)(x - 1));
            indices.Add((uint)(y - 1));
        }
    }

    // 双面拾取，以最前交点所属三角形为准；返回源文件的编号与坐标，而不是角点缓冲下标。
    internal MeshPick? Pick(Vector3 origin, Vector3 direction)
    {
        float closest = float.PositiveInfinity;
        MeshPick? pick = null;
        foreach (var triangle in _mesh.Triangles)
        {
            var a = Point(triangle.A.VertexId);
            var b = Point(triangle.B.VertexId);
            var c = Point(triangle.C.VertexId);
            var ab = b - a;
            var ac = c - a;
            var p = Vector3.Cross(direction, ac);
            float determinant = Vector3.Dot(ab, p);
            if (MathF.Abs(determinant) < 1e-12f) continue;
            var offset = origin - a;
            float u = Vector3.Dot(offset, p) / determinant;
            if (u is < 0 or > 1) continue;
            var q = Vector3.Cross(offset, ab);
            float v = Vector3.Dot(direction, q) / determinant;
            if (v < 0 || u + v > 1) continue;
            float distance = Vector3.Dot(ac, q) / determinant;
            if (!(distance > 0 && distance < closest)) continue;
            closest = distance;
            var hit = origin + direction * distance;
            float da = Vector3.DistanceSquared(hit, a), db = Vector3.DistanceSquared(hit, b), dc = Vector3.DistanceSquared(hit, c);
            int id = da <= db && da <= dc ? triangle.A.VertexId : db <= dc ? triangle.B.VertexId : triangle.C.VertexId;
            pick = new MeshPick(triangle, id, _mesh.Positions[id - 1]);
        }
        return pick;
    }

    public void Dispose()
    {
        Surface.Dispose();
        Lines.Dispose();
    }
}

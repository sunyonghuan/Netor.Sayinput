using System.Numerics;

namespace Netor.Model3D.DreamStudio.Model;

// 保留 OBJ 的一基编号。法线属于面角；共用位置的两个角不一定共用法线。
internal readonly record struct MeshCorner(int VertexId, int NormalId);
internal readonly record struct MeshTriangle(int FaceId, MeshCorner A, MeshCorner B, MeshCorner C);
internal readonly record struct MeshBounds(Vector3 Min, Vector3 Max);

internal sealed class ReferenceMesh
{
    public string Name { get; }
    public IReadOnlyList<Vector3> Positions { get; }
    public IReadOnlyList<Vector3> Normals { get; }
    public IReadOnlyList<MeshTriangle> Triangles { get; }
    public MeshBounds Bounds { get; }

    internal ReferenceMesh(string name, List<Vector3> positions, List<Vector3> normals,
        List<MeshTriangle> triangles, MeshBounds bounds)
    {
        Name = name;
        Positions = positions.AsReadOnly();
        Normals = normals.AsReadOnly();
        Triangles = triangles.AsReadOnly();
        Bounds = bounds;
    }
}

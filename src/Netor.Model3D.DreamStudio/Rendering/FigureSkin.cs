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
    private readonly Blend[] _blends;
    private readonly FigureBone[] _bones;
    private readonly VertexInfluence[] _influences;

    public FigureSkin(BufferGeometry geometry, List<Blend> blends)
        : this(geometry, [.. blends], [], [])
    {
    }

    internal FigureSkin(BufferGeometry geometry, Blend[] blends, FigureBone[] bones, VertexInfluence[] influences)
    {
        _geometry = geometry;
        _blends = blends;
        _bones = bones;
        _influences = influences;
        _position = geometry.GetAttribute(BufferGeometry.Position)!;
        _position.Dynamic = true;
        _normals = new FigureNormals(geometry);
        _rest = MemoryMarshal.Cast<float, Vector3>(_position.FloatData.AsSpan()).ToArray();
    }

    public void Update()
    {
        var vertices = MemoryMarshal.Cast<float, Vector3>(_position.FloatData.AsSpan());
        for (int b = 0; b < _blends.Length; b++)
        {
            var (start, end, bone, weight) = _blends[b];
            var transform = weight >= 1 ? bone.Skin : Matrix4x4.Lerp(bone.ParentSkin, bone.Skin, weight);
            for (int i = start; i < end; i++)
                vertices[i] = Vector3.Transform(_rest[i], transform);
        }

        for (int k = 0; k < _influences.Length; k++)
        {
            ref readonly var inf = ref _influences[k];
            var rest = _rest[inf.VertexIndex];
            var result = Vector3.Transform(rest, _bones[inf.Bone0].Skin) * inf.Weight0;
            if (inf.Count >= 2)
                result += Vector3.Transform(rest, _bones[inf.Bone1].Skin) * inf.Weight1;
            if (inf.Count >= 3)
                result += Vector3.Transform(rest, _bones[inf.Bone2].Skin) * inf.Weight2;
            if (inf.Count >= 4)
                result += Vector3.Transform(rest, _bones[inf.Bone3].Skin) * inf.Weight3;
            vertices[inf.VertexIndex] = result;
        }

        _position.NeedsUpdate();
        _normals.Update(vertices);
        _geometry.InvalidateBounds();
    }

    internal readonly record struct Blend(int Start, int End, FigureBone Bone, float Weight);

    internal readonly struct VertexInfluence(
        int vertexIndex,
        byte count,
        int bone0, int bone1, int bone2, int bone3,
        float weight0, float weight1, float weight2, float weight3)
    {
        public readonly int VertexIndex = vertexIndex;
        public readonly byte Count = count;
        public readonly int Bone0 = bone0;
        public readonly int Bone1 = bone1;
        public readonly int Bone2 = bone2;
        public readonly int Bone3 = bone3;
        public readonly float Weight0 = weight0;
        public readonly float Weight1 = weight1;
        public readonly float Weight2 = weight2;
        public readonly float Weight3 = weight3;
    }
}

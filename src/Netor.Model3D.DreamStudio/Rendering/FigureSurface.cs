using System.Numerics;
using System.Runtime.InteropServices;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

// 由下向上绕 Y 排列。前后正反弧可拆开缝肩孔，骨盆底与双腿共用分岔边。
internal sealed class FigureSurface
{
    private const int MaxInfluencesPerVertex = 4;
    private const float WeightSumTolerance = 1e-5f;

    private readonly List<Vector3> _points = [];
    private readonly List<Vector3> _colors = [];
    private readonly List<uint> _indices = [];
    private readonly List<FigureSkin.Blend> _blends = [];
    private readonly List<(int Index, FigureBone Bone, float Weight)> _rawInfluences = [];

    public int Count => _points.Count;

    public int Point(Vector3 at, uint tint = uint.MaxValue)
    {
        int index = Count;
        _points.Add(at);
        if (tint != uint.MaxValue) _colors.Add(ColorF.FromHex(tint).ToVector3());
        return index;
    }

    public void Bind(int start, FigureBone bone, float weight = 1) => _blends.Add(new(start, Count, bone, weight));

    public void Influence(int index, FigureBone bone, float weight)
    {
        ArgumentNullException.ThrowIfNull(bone);
        _rawInfluences.Add((index, bone, weight));
    }

    public int[] Loop(int count, Func<float, Vector3> sample, uint tint = uint.MaxValue)
    {
        int[] row = new int[count];
        for (int i = 0; i < count; i++) row[i] = Point(sample(Tau * i / count), tint);
        return row;
    }

    public void Join(int[] below, int[] above, bool reverse = false, bool closed = true)
    {
        if (above.Length != below.Length) throw new ArgumentException(nameof(above));
        if (reverse) (below, above) = (above, below);
        int n = below.Length;
        for (int i = 0; i < (closed ? n : n - 1); i++)
        {
            int j = (i + 1) % n;
            Triangle(below[i], below[j], above[i]);
            Triangle(below[j], above[j], above[i]);
        }
    }

    public void Cap(int[] row, Vector3 at, bool top, uint tint = uint.MaxValue)
    {
        int center = Point(at, tint);
        for (int i = 0; i < row.Length; i++)
        {
            int next = (i + 1) % row.Length;
            if (top) Triangle(row[i], row[next], center);
            else Triangle(row[next], row[i], center);
        }
    }

    private void Triangle(int a, int b, int c)
    {
        _indices.Add((uint)a);
        _indices.Add((uint)b);
        _indices.Add((uint)c);
    }

    public BufferGeometry Build(out FigureSkin? skin)
    {
        if (_colors.Count != 0 && _colors.Count != Count) throw new InvalidOperationException(nameof(_colors));

        FigureSkin.VertexInfluence[] influences = CompileInfluences(out FigureBone[] bones);
        FigureSkin.Blend[] blends = _blends.Count == 0 ? [] : [.. _blends];

        var geometry = new BufferGeometry();
        geometry.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(CollectionsMarshal.AsSpan(_points)));
        if (_colors.Count != 0)
            geometry.SetAttribute(BufferGeometry.Color, VertexAttribute.Float(CollectionsMarshal.AsSpan(_colors)));
        geometry.SetIndex(_indices.ToArray());
        geometry.ComputeVertexNormals();
        skin = blends.Length == 0 && influences.Length == 0
            ? null
            : new FigureSkin(geometry, blends, bones, influences);
        return geometry;
    }

    private FigureSkin.VertexInfluence[] CompileInfluences(out FigureBone[] bones)
    {
        if (_rawInfluences.Count == 0)
        {
            bones = [];
            return [];
        }

        bool[]? boundMask = null;
        if (_blends.Count != 0)
        {
            boundMask = new bool[Count];
            foreach (var blend in _blends)
            {
                int from = Math.Max(0, blend.Start);
                int to = Math.Min(Count, blend.End);
                for (int i = from; i < to; i++) boundMask[i] = true;
            }
        }

        var grouped = new Dictionary<int, List<(FigureBone Bone, float Weight)>>();
        foreach (var (index, bone, weight) in _rawInfluences)
        {
            if (index < 0 || index >= Count)
                throw new InvalidOperationException($"Vertex influence index {index} is out of range [0, {Count}).");
            if (boundMask is not null && boundMask[index])
                throw new InvalidOperationException($"Vertex {index} cannot be covered by both Bind and Influence.");
            if (!float.IsFinite(weight) || weight < 0f)
                throw new InvalidOperationException($"Vertex {index} has invalid influence weight {weight}.");

            if (!grouped.TryGetValue(index, out var list))
            {
                list = [];
                grouped[index] = list;
            }

            int existing = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i].Bone, bone))
                {
                    existing = i;
                    break;
                }
            }

            if (existing >= 0)
            {
                float merged = list[existing].Weight + weight;
                if (!float.IsFinite(merged))
                    throw new InvalidOperationException($"Vertex {index} merged influence weight overflowed.");
                list[existing] = (bone, merged);
            }
            else
            {
                list.Add((bone, weight));
            }
        }

        var boneIndices = new Dictionary<FigureBone, int>(ReferenceEqualityComparer.Instance);
        var boneList = new List<FigureBone>();
        var compiled = new FigureSkin.VertexInfluence[grouped.Count];

        int[] sortedVertices = [.. grouped.Keys];
        Array.Sort(sortedVertices);

        Span<int> bIdx = stackalloc int[MaxInfluencesPerVertex];
        Span<float> wVal = stackalloc float[MaxInfluencesPerVertex];

        int slot = 0;
        foreach (int vertexIndex in sortedVertices)
        {
            bIdx.Clear();
            wVal.Clear();
            var rawList = grouped[vertexIndex];
            int count = 0;
            float sum = 0f;

            for (int i = 0; i < rawList.Count; i++)
            {
                float w = rawList[i].Weight;
                if (w == 0f) continue;

                if (count >= MaxInfluencesPerVertex)
                    throw new InvalidOperationException($"Vertex {vertexIndex} has more than {MaxInfluencesPerVertex} bone influences.");

                var bone = rawList[i].Bone;
                if (!boneIndices.TryGetValue(bone, out int boneId))
                {
                    boneId = boneList.Count;
                    boneIndices[bone] = boneId;
                    boneList.Add(bone);
                }

                bIdx[count] = boneId;
                wVal[count] = w;
                sum += w;
                count++;
            }

            if (count == 0 || !float.IsFinite(sum) || sum <= 0f)
                throw new InvalidOperationException($"Vertex {vertexIndex} has non-positive total influence weight ({sum}).");

            float invSum = 1f / sum;
            float normalizedSum = 0f;
            for (int i = 0; i < count; i++)
            {
                wVal[i] *= invSum;
                normalizedSum += wVal[i];
            }

            if (!float.IsFinite(normalizedSum) || Abs(normalizedSum - 1f) > WeightSumTolerance)
                throw new InvalidOperationException($"Vertex {vertexIndex} normalized weight sum {normalizedSum} exceeds tolerance {WeightSumTolerance}.");

            compiled[slot++] = new FigureSkin.VertexInfluence(
                vertexIndex,
                (byte)count,
                bIdx[0], bIdx[1], bIdx[2], bIdx[3],
                wVal[0], wVal[1], wVal[2], wVal[3]);
        }

        bones = [.. boneList];
        return compiled;
    }
}

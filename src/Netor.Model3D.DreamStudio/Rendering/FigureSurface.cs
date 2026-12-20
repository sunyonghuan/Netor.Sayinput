using System.Numerics;
using System.Runtime.InteropServices;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

// ���������� Y ���С�ǰ���������ɲ𿪷��ף��������˫�ȹ��÷ֲ�ߡ�
internal sealed class FigureSurface
{
    private const int MaxInfluencesPerVertex = 4;
    private const float WeightSumTolerance = 1e-5f;

    private readonly List<Vector3> _points = [];
    private readonly List<Vector3> _colors = [];
    private readonly List<uint> _indices = [];
    private readonly List<FigureSkin.Blend> _blends = [];
    private readonly List<(int Start, int End)> _uvSegments = [];
    private readonly List<(int Index, FigureBone Bone, float Weight)> _rawInfluences = [];

    public int Count => _points.Count;

    public void BeginUvSegment() => _uvSegments.Add((_points.Count, -1));

    public void EndUvSegment()
    {
        if (_uvSegments.Count == 0 || _uvSegments[^1].End >= 0) throw new InvalidOperationException("UV segment is not open.");
        var segment = _uvSegments[^1];
        _uvSegments[^1] = (segment.Start, _points.Count);
    }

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

    // 允许每个顶点自带颜色（如眼球的虹膜与眼白），tint 为 uint.MaxValue 时沿用统一色。
    public int[] Loop(int count, Func<float, (Vector3 Position, uint Tint)> sample)
    {
        int[] row = new int[count];
        for (int i = 0; i < count; i++)
        {
            var (position, tint) = sample(Tau * i / count);
            row[i] = Point(position, tint);
        }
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

    // 按相邻环实际高度插值，固定首尾环与 Y。每列只使用本轮开始时的值，避免遍历方向造成偏移。
    public void FairRings(int start, int sides, int rings, float strength, bool depthOnly = false, int passes = 1)
    {
        if (rings < 3) return;
        for (int pass = 0; pass < passes; pass++)
        for (int column = 0; column < sides; column++)
            FairColumn(start + column, sides, rings, strength, depthOnly);
    }

    internal void FairColumn(int index, int sides, int rings, float strength, bool depthOnly)
    {
        var previous = _points[index];
        for (int row = 1; row < rings - 1; row++)
        {
            index += sides;
            var current = _points[index];
            var next = _points[index + sides];
            float span = next.Y - previous.Y;
            float t = Abs(span) > 1e-6f ? (current.Y - previous.Y) / span : 0f;
            if (t is > 0 and < 1)
            {
                var adjusted = Vector3.Lerp(current, Vector3.Lerp(previous, next, t), strength);
                adjusted.Y = current.Y;
                if (depthOnly) adjusted.X = current.X;
                _points[index] = adjusted;
            }
            previous = current;
        }
    }

    internal readonly record struct Stencil(int Index, float Weight, int A, int B, int C, int D, int Extra = -1);

    // 先算整片，再统一写回，左右侧和遍历次序不应改变松弛结果。
    internal void Relax(ReadOnlySpan<Stencil> patch, float strength, float limit, int passes)
    {
        var next = new Vector3[patch.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            for (int i = 0; i < patch.Length; i++)
            {
                var s = patch[i];
                var sum = _points[s.A] + _points[s.B] + _points[s.C] + _points[s.D];
                var center = s.Extra < 0 ? sum * .25f : (sum + _points[s.Extra]) * .2f;
                var current = _points[s.Index];
                var delta = (center - current) * (strength * s.Weight);
                float length = delta.Length();
                if (length > limit) delta *= limit / length;
                next[i] = current + delta;
            }
            for (int i = 0; i < patch.Length; i++) _points[patch[i].Index] = next[i];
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
        geometry.SetAttribute(BufferGeometry.Uv, VertexAttribute.Float(CreateUv(), 2));
        if (_colors.Count != 0)
            geometry.SetAttribute(BufferGeometry.Color, VertexAttribute.Float(CollectionsMarshal.AsSpan(_colors)));
        geometry.SetIndex(_indices.ToArray());
        geometry.ComputeVertexNormals();
        skin = blends.Length == 0 && influences.Length == 0
            ? null
            : new FigureSkin(geometry, blends, bones, influences);
        return geometry;
    }

    private float[] CreateUv()
    {
        if (_points.Count == 0) return [];
        if (_uvSegments.Any(s => s.End < 0)) throw new InvalidOperationException("UV segment was not closed.");
        var uv = new float[Count * 2];
        var ranges = _uvSegments.Count == 0 ? new[] { (Start: 0, End: Count) } : _uvSegments.ToArray();
        foreach (var (start, end) in ranges)
        {
            if (start >= end) continue;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            for (int i = start; i < end; i++) { minY = MathF.Min(minY, _points[i].Y); maxY = MathF.Max(maxY, _points[i].Y); }
            float span = MathF.Max(maxY - minY, 1e-6f);
            for (int i = start; i < end; i++)
            {
                Vector3 p = _points[i]; float phase = MathF.Atan2(p.X, p.Z);
                float u = (phase / MathF.Tau + .5f) % 1f; if (u < 0) u += 1f;
                uv[i * 2] = u;
                uv[i * 2 + 1] = Math.Clamp((p.Y - minY) / span, 0, 1);
            }
        }
        return uv;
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

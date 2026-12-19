using System.Numerics;
using System.Runtime.InteropServices;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

// 由下向上绕 Y 排列。前后正反弧可拆开缝肩孔，骨盆底与双腿共用分岔边。
internal sealed class FigureSurface
{
    private readonly List<Vector3> _points = [];
    private readonly List<Vector3> _colors = [];
    private readonly List<uint> _indices = [];
    private readonly List<FigureSkin.Blend> _blends = [];

    public int Count => _points.Count;

    public int Point(Vector3 at, uint tint = uint.MaxValue)
    {
        int index = Count;
        _points.Add(at);
        if (tint != uint.MaxValue) _colors.Add(ColorF.FromHex(tint).ToVector3());
        return index;
    }

    public void Bind(int start, FigureBone bone, float weight = 1) => _blends.Add(new(start, Count, bone, weight));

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
        var geometry = new BufferGeometry();
        geometry.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(CollectionsMarshal.AsSpan(_points)));
        if (_colors.Count != 0)
            geometry.SetAttribute(BufferGeometry.Color, VertexAttribute.Float(CollectionsMarshal.AsSpan(_colors)));
        geometry.SetIndex(_indices.ToArray());
        geometry.ComputeVertexNormals();
        skin = _blends.Count == 0 ? null : new FigureSkin(geometry, _blends);
        return geometry;
    }
}

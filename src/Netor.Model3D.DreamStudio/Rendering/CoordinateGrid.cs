using System.Numerics;
using TKCode.Arc.Graphics3D;
using TKCode.Arc.Graphics3D.Rhi;

namespace Netor.Model3D.DreamStudio.Rendering;

// 两批静态线段独立开关。与人台共用世界坐标和深度缓冲，不随换装重建。
internal sealed class CoordinateGrid : IDisposable
{
    public const uint XColor = 0xFF666B, YColor = 0x55DE92, ZColor = 0x599FFF;
    private const int Radius = 14;
    private const int Divisions = 4;
    private readonly LineMaterial _material = new() { VertexColors = true };
    public LineSegments Grid { get; }
    public LineSegments Axes { get; }

    public CoordinateGrid()
    {
        Grid = Ground().Build(_material, "XZ");
        var axes = new Lines();
        Axis(axes, Vector3.UnitX, Vector3.UnitZ, 4, XColor);
        Axis(axes, Vector3.UnitY, Vector3.UnitX, 6.5f, YColor);
        Axis(axes, Vector3.UnitZ, Vector3.UnitX, 4, ZColor);
        Axes = axes.Build(_material, "XYZ");
    }

    private static Lines Ground()
    {
        var lines = new Lines();
        var major = ColorF.FromHex(0x364551).ToVector3();
        var minor = ColorF.FromHex(0x1C252D).ToVector3();
        // 远端按顶点衰减，避免透视压缩后形成亮条；主次线不重叠。
        for (int i = -Radius * Divisions; i <= Radius * Divisions; i++)
        {
            float x = (float)i / Divisions;
            var tint = i % Divisions == 0 ? major : minor;
            for (int z = -Radius; z < Radius; z++)
            {
                var a = Fade(x, z) * tint;
                var b = Fade(x, z + 1) * tint;
                lines.Add(new(x, 0, z), new(x, 0, z + 1), a, b);
                lines.Add(new(z, 0, x), new(z + 1, 0, x), a, b);
            }
        }
        return lines;
    }

    private static float Fade(float x, float z) => Math.Clamp((Radius - MathF.Sqrt(x * x + z * z)) / 9, 0, 1);

    private static void Axis(Lines lines, Vector3 direction, Vector3 across, float length, uint rgb)
    {
        var color = ColorF.FromHex(rgb).ToVector3() * .65f;
        var start = new Vector3(0, .008f, 0);
        var tip = start + length * direction;
        lines.Add(start, tip, color, color);
        for (int i = 1; i < length; i++)
        {
            var at = start + i * direction;
            lines.Add(at - .06f * across, at + .06f * across, color, color);
        }
        foreach (int sign in new[] { -1, 1 })
            lines.Add(tip, tip - .16f * direction + sign * .08f * across, color, color);
    }

    public void Dispose()
    {
        Grid.Geometry.Dispose();
        Axes.Geometry.Dispose();
        _material.Dispose();
    }

    private sealed class Lines
    {
        private readonly List<Vector3> _vertices = [], _colors = [];

        public void Add(Vector3 from, Vector3 to, Vector3 start, Vector3 end)
        {
            _vertices.Add(from);
            _vertices.Add(to);
            _colors.Add(start);
            _colors.Add(end);
        }

        public LineSegments Build(LineMaterial material, string name)
        {
            var geometry = new BufferGeometry { Topology = PrimitiveTopology.Lines };
            geometry.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(_vertices.ToArray()));
            geometry.SetAttribute(BufferGeometry.Color, VertexAttribute.Float(_colors.ToArray()));
            return new LineSegments(geometry, material) { Name = name };
        }
    }
}

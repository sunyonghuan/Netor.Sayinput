using System.Numerics;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal readonly record struct Ring(float Y, float Width, float Depth, uint Color, float Flute = 0);

internal static class Silhouette
{
    // 环从下往上排；裙身与金边沿同一角相位起褶，共用接缝处法线。
    public static BufferGeometry Lathe(Ring[] profile, int pleats = 0)
    {
        int sides = Math.Max(48, pleats * 6);
        var positions = new Vector3[profile.Length * sides];
        var colors = new Vector3[positions.Length];
        var indices = new uint[(profile.Length - 1) * sides * 6];
        int offset = 0;
        for (int j = 0; j < profile.Length; j++)
        {
            var row = profile[j];
            var color = ColorF.FromHex(row.Color).ToVector3();
            for (int i = 0; i < sides; i++)
            {
                float a = Tau * i / sides;
                int index = j * sides + i;
                float r = 1 + row.Flute * Cos(a * pleats);
                positions[index] = new(row.Width * r * Sin(a), row.Y, row.Depth * r * Cos(a));
                colors[index] = color;
                if (j == 0) continue;
                uint b = (uint)index, c = (uint)(j * sides + (i + 1) % sides);
                uint n = (uint)sides;
                indices[offset++] = b - n;
                indices[offset++] = c - n;
                indices[offset++] = b;
                indices[offset++] = c - n;
                indices[offset++] = c;
                indices[offset++] = b;
            }
        }
        var mesh = new BufferGeometry();
        mesh.SetAttribute(BufferGeometry.Position, VertexAttribute.Float(positions));
        mesh.SetAttribute(BufferGeometry.Color, VertexAttribute.Float(colors));
        mesh.SetIndex(indices);
        mesh.ComputeVertexNormals();
        return mesh;
    }
}

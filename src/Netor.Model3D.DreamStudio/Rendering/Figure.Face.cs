using System.Numerics;
using System.Runtime.InteropServices;
using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    // 下颌、颧弓、额骨和枕骨不共用一个球心。密集采样正脸，背面只延续颅骨轮廓。
    private const float Pole = CharacterRig.HeadHeight / 2;
    private static readonly Section[] Skull =
    [
        new(-Pole, 0, 0, .148f), new(-.362f, .061f, .066f, .145f),
        new(-.339f, .098f, .125f, .106f), new(-.302f, .142f, .173f, .062f),
        new(-.251f, .179f, .204f, .028f), new(-.19f, .204f, .24f, -.004f),
        new(-.125f, .22f, .281f, -.034f), new(-.069f, .228f, .295f, -.042f),
        new(.005f, .231f, .301f, -.049f), new(.079f, .236f, .31f, -.047f),
        new(.143f, .24f, .301f, -.048f), new(.214f, .231f, .275f, -.054f),
        new(.277f, .203f, .233f, -.057f), new(.327f, .152f, .171f, -.055f),
        new(.359f, .092f, .103f, -.052f), new(Pole, 0, 0, -.05f)
    ];

    private static float Soft(float t) => Exp(-t * t);

    private Vector3 SkullPoint(float y, float a)
    {
        int upper = 1;
        while (upper < Skull.Length - 1 && Skull[upper].Y < y) upper++;
        Section low = Skull[upper - 1], high = Skull[upper];
        float t = (y - low.Y) / (high.Y - low.Y);
        // 极点的半径按圆弧收束，避免头顶和下颌出现锥尖。
        if (upper == 1) t = Sqrt(t);
        else if (upper == Skull.Length - 1) t = 1 - Sqrt(1 - t);
        var p = Vector3.Lerp(low.At(a), high.At(a), t) with { Y = y };
        p.X *= 1 + (Size("faceWidth") - 1) * Math.Clamp((.17f - y) / .245f, 0, 1);
        return p;
    }

    private void Face()
    {
        const int columns = 128, rows = 106;
        var surface = new FigureSurface();
        var features = new List<Relief>();
        int[]? previous = null;
        for (int j = 1; j < rows; j++)
        {
            float y = -Pole * Cos(PI * j / rows);
            var loop = surface.Loop(columns, phase =>
            {
                float a = phase - .57f * Sin(phase);
                var p = SkullPoint(y, a);
                if (Cos(a) > .44f && y is > -.352f and < .17f)
                {
                    p.Z += Profile(p.X, y);
                    features.Add(new(surface.Count, p));
                }
                return p;
            });
            if (previous is null) surface.Cap(loop, new(0, -Pole, Skull[0].Z), false);
            else surface.Join(previous, loop);
            previous = loop;
        }
        surface.Cap(previous!, new(0, Pole, Skull[^1].Z), true);
        var head = Mount(_head, surface, "face");
        AnimateFace(head.Geometry, features);
        foreach (int side in Sides)
        {
            var ear = Joint(_head, Ear(side), "ear" + SideKey(side));
            ear.EulerAngles = new(-.22f, side * .3f, 0);
            Bead(ear, default, new(.034f, .088f, .049f));
            Bead(ear, new(side * .015f, -.045f, .01f), new(.024f, .041f, .032f));
        }
    }

    private Vector3 Ear(int side) => new(side * .224f * (.36f + .64f * Size("faceWidth")), -.068f, -.027f);

    private float Profile(float x, float y)
    {
        float u = Abs(x);
        // 颧面、鼻根、鼻尖、鼻翼和下巴都是连续的同色浮雕，侧面也保留轮廓。
        float cheek = .026f * Soft((u - .126f) / .064f) * Soft((y + .096f) / .081f);
        float bridge = .037f * Soft(u / .035f) * Soft((y + .064f) / .094f);
        float tip = .051f * Soft(u / .032f) * Soft((y + .129f) / .029f);
        float wing = .025f * Soft((u - .034f) / .018f) * Soft((y + .143f) / .021f);
        float chin = .016f * Soft(u / .074f) * Soft((y + .313f) / .033f);
        return cheek + (bridge + tip + wing) * Size("noseHeight") + chin;
    }

    private readonly record struct Relief(int Index, Vector3 Point);
    private readonly record struct Expression(float Blink, float Brow, float Smile, float Jaw, float Width, float Press);

    private void AnimateFace(BufferGeometry geometry, List<Relief> relief)
    {
        float spacing = .101f * Size("eyeSpacing"), eyeSize = Size("eyeSize");
        var positions = geometry.GetAttribute(BufferGeometry.Position)!;
        positions.Dynamic = true;
        var normals = new FigureNormals(geometry);
        Expression? last = null;
        _pose.Add(p =>
        {
            float smile = p.Weight("smile"), press = p.Weight("press");
            float width = Size("mouthWidth") * (.079f + smile * .013f + p.Weight("spread") * .018f - p.Weight("round") * .032f);
            var current = new Expression(p.Weight("blink"), p.Weight("brow"), smile, p.Weight("jaw") * (1 - press), width, press);
            if (current == last) return;
            last = current;
            var points = MemoryMarshal.Cast<float, Vector3>(positions.FloatData.AsSpan());
            foreach (var (index, point) in relief)
            {
                float offset = point.Y > -.12f ? Eye(point, current, spacing, eyeSize) : Mouth(point, current);
                points[index] = point with { Z = point.Z + offset };
            }
            positions.NeedsUpdate();
            normals.Update(points);
            geometry.InvalidateBounds();
        });
    }

    private static float Eye(Vector3 p, Expression expression, float spacing, float eyeSize)
    {
        float u = (Abs(p.X) - spacing) / eyeSize;
        float y = p.Y + .024f - u * .074f;
        float brow = .019f * Soft(u / .082f) * Soft((y - .064f - expression.Brow * .024f + 4 * u * u) / .029f);
        float orbit = -.019f * Soft(u / .062f) * Soft(y / .047f);
        float open = 1 - expression.Blink;
        float arc = .021f * open * (1 - Pow(u / .052f, 2));
        float lid = .021f * Soft(y / .024f) - .011f * Soft((y - arc + .006f) / .007f);
        return brow + orbit + lid * Soft(u / .044f);
    }

    private static float Mouth(Vector3 p, Expression expression)
    {
        float u = Abs(p.X) / expression.Width;
        float y = p.Y + .225f - expression.Smile * .027f * u * u;
        float open = .024f * expression.Jaw * Max(0, 1 - u * u);
        float lips = .012f * (Soft((y - .011f) / .01f) + Soft((y + .013f + open) / .012f));
        float crease = .015f * Soft((y + open * .5f) / (.006f + open * .52f));
        return (lips * (1 - .6f * expression.Press) - crease) * Soft(u * u);
    }
}

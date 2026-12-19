using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private const int TrunkSides = 64, ArmSides = 32;
    private const uint Plain = uint.MaxValue;
    private const int SocketHalf = ArmSides / 8;

    // 半径、截面前后偏心、上下位置均用绑定空间单位。相邻层复用同一组控制截面。
    private readonly record struct Section(float Y, float Width, float Depth, float Z = 0, float X = 0)
    {
        // Only scale the radii; keep the section center and garment ease independent.
        public Section Widen(float factor, float weight)
        {
            float scale = 1 + (factor - 1) * weight;
            return this with { Width = Width * scale, Depth = Depth * scale };
        }

        public Vector3 At(float angle, float ease = 0) =>
            new(X + (Width + ease) * Sin(angle), Y, Z + (Depth + ease) * Cos(angle));
    }

    private void Body()
    {
        var body = new FigureSurface();
        int[] atHip = Pelvis(body, out var waist);
        int[] bridge = Bridge(body, atHip, Plain, 0);
        foreach (int side in Sides)
        {
            Leg(body, atHip, bridge, side);
            Joint(Root, _rig.HipPoint(side), "hip" + SideKey(side));
            Joint(Root, _rig.KneePoint(side), "knee" + SideKey(side));
            Joint(Root, _rig.AnklePoint(side), "ankle" + SideKey(side));
            Joint(Root, new(side * _rig.LegX, 0, 0), "sole" + SideKey(side));
        }
        UpperBody(body, waist);
        Mount(Root, body, "body");
    }

    private Section[] HipSections()
    {
        float w = _rig.WaistWidth, h = _rig.HipWidth, y = _rig.Waist;
        float hip = Size("hipDepth"), waist = Size("waistDepth");
        return [new(_rig.Hip - .055f, h - .006f, .348f, -.042f),
            new(_rig.Hip + .022f, h, .365f * hip, -.043f), new(y - .36f, h - .015f, .362f * hip, -.036f),
            new(y - .28f, h - .05f, .344f * float.Lerp(hip, waist, .16f), -.014f), new(y - .20f, float.Lerp(h, w, .46f), .32f * float.Lerp(hip, waist, .46f), .008f),
            new(y - .13f, float.Lerp(h, w, .75f), .297f * float.Lerp(hip, waist, .75f), .023f),
            new(y - .065f, w + .016f, .28f * float.Lerp(hip, waist, .94f), .025f), new(y, w, .27f * waist, .018f)];
    }

    private Section[] ChestSections()
    {
        float w = _rig.WaistWidth, c = Min(_rig.Chest, _rig.Shoulder + .036f);
        float s = _rig.Shoulder, h = _rig.Torso, y = _rig.Waist;
        float socket = s - .105f;
        float seam = Min(c, socket + .027f);
        float waist = Size("waistDepth"), chest = Size("chestDepth");
        return [new(y, w, .27f * waist, .018f), new(y + h * .064f, w + .003f, .266f * waist, .002f),
            new(y + h * .17f, float.Lerp(w, c, .22f), .276f * float.Lerp(waist, chest, .22f), -.017f),
            new(y + h * .30f, float.Lerp(w, c, .55f), .304f * float.Lerp(waist, chest, .55f), -.029f),
            new(y + h * .43f, float.Lerp(w, c, .84f), .338f * float.Lerp(waist, chest, .84f), -.019f),
            new(y + h * .54f, c, .359f * chest, .001f), new(y + h * .61f, float.Lerp(c, seam, .32f), .358f * chest, .008f),
            new(y + h - .302f, socket - .016f, .339f * float.Lerp(chest, 1, .45f), .001f),
            new(y + h - .25f, socket - .01f, .32f * float.Lerp(chest, 1, .8f), -.012f), new(y + h - .20f, socket, .303f, -.019f),
            new(y + h - .15f, socket - .005f, .29f, -.025f), new(y + h - .10f, socket, .281f, -.029f),
            new(y + h - .05f, socket + .006f, .272f, -.033f), new(y + h, socket + .011f, .258f, -.036f),
            new(y + h + .043f, socket + .003f, .237f, -.039f), new(y + h + .079f, socket - .026f, .213f, -.04f),
            new(y + h + .104f, float.Lerp(socket, .282f, .46f), .195f, -.038f), new(y + h + .13f, .282f, .18f, -.032f),
            new(y + h + .164f, .217f, .162f, -.023f), new(y + h + .197f, .17f, .151f, -.016f)];
    }

    private int[] Pelvis(FigureSurface body, out int[] waist, uint tint = Plain, float ease = 0)
    {
        int[]? first = null, previous = null;
        foreach (var row in HipSections())
        {
            var loop = TrunkRing(body, row, tint, ease);
            if (previous is not null) body.Join(previous, loop);
            previous = loop;
            first ??= loop;
        }
        waist = previous!;
        return first!;
    }

    private float WaistWeight(float y)
    {
        float t = Math.Clamp((y - _rig.Hip - .05f) / .41f, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private int[] TrunkRing(FigureSurface surface, Section row, uint tint, float ease, bool opening = false)
    {
        int start = surface.Count;
        int[] indices = new int[TrunkSides];
        for (int i = 0; i < indices.Length; i++)
        {
            int distance = Math.Abs(i % (TrunkSides / 2) - TrunkSides / 4);
            float angle = Tau * i / TrunkSides;
            var point = row.At(angle, ease);
            if (ease > 0 && distance <= SocketHalf)
            {
                float underarm = Max(0, 1 - Abs(row.Y - _rig.Waist - _rig.Torso + .302f) / .128f);
                point.X -= ease * .82f * underarm * Sin(angle) * (1 - distance / (float)SocketHalf);
                point.Y -= ease * .72f * underarm;
            }
            indices[i] = opening && distance < SocketHalf ? -1 : surface.Point(point, tint);
        }
        float weight = WaistWeight(row.Y);
        if (weight > 0) surface.Bind(start, _waist, weight);
        return indices;
    }

    private void UpperBody(FigureSurface surface, int[]? waist, uint tint = Plain, float ease = 0, int hem = 0)
    {
        var chest = ChestSections();
        const int opening = 7, end = opening + SocketHalf * 2;
        int[][] rows = new int[chest.Length][];
        rows[hem] = waist ?? TrunkRing(surface, chest[hem], hem == 0 ? tint : Gold, ease);
        for (int i = hem + 1; i < chest.Length; i++)
        {
            rows[i] = TrunkRing(surface, chest[i], tint, ease, i > opening && i < end);
            if (i <= opening || i > end) surface.Join(rows[i - 1], rows[i]);
            else
            {
                foreach (int side in Sides)
                {
                    int center = side > 0 ? 0 : TrunkSides / 2;
                    surface.Join(Arc(rows[i - 1], center), Arc(rows[i], center), closed: false);
                }
            }
        }
        foreach (int side in Sides) UpperArm(surface, side, Socket(rows, opening, side), tint, ease);
        if (tint != Plain) return;

        int[] neck = rows[^1];
        float shoulderY = _rig.Waist + _rig.Torso;
        foreach (var row in new Section[]
        {
            new(shoulderY + .234f, CharacterRig.NeckBase, .143f, -.012f),
            new(shoulderY + _rig.Neck + .035f, .14f, .15f, -.008f),
            new(shoulderY + _rig.Neck + .123f, .155f, .169f, -.01f),
            new(shoulderY + _rig.Neck + .21f, .151f, .159f, -.012f)
        })
        {
            var next = TrunkRing(surface, row, Plain, 0);
            surface.Join(neck, next);
            neck = next;
        }
        int start = surface.Count;
        surface.Cap(neck, new(0, shoulderY + _rig.Neck + .215f, 0), true);
        surface.Bind(start, _waist);
    }

    private static int[] Arc(int[] row, int center)
    {
        const int half = TrunkSides / 4 - SocketHalf;
        int[] arc = new int[2 * half + 1];
        for (int i = 0; i < arc.Length; i++) arc[i] = row[(center - half + i + TrunkSides) % TrunkSides];
        return arc;
    }

    // 肩孔前中点起，向上绕过肩峰和腋下，和上臂环逐点缝合；左右镜像时同时翻转绕序。
    private static int[] Socket(int[][] rows, int start, int side)
    {
        int[] loop = new int[ArmSides];
        int x = -SocketHalf, y = 0;
        for (int i = 0; i < loop.Length; i++)
        {
            int column = side * (TrunkSides / 4 + x);
            loop[i] = rows[start + SocketHalf + y][(column + TrunkSides) % TrunkSides];
            if (y < SocketHalf && x == -SocketHalf) y++;
            else if (x < SocketHalf && y == SocketHalf) x++;
            else if (y > -SocketHalf && x == SocketHalf) y--;
            else x--;
        }
        return loop;
    }
}

using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private const int LegSides = 48;

    // 盆底内弧由双腿共用。一圈 32 条外弧边 + 16 条内弧边，各自收至大腿截面。
    private int[] Bridge(FigureSurface surface, int[] hip, uint tint, float ease)
    {
        const int count = LegSides - TrunkSides / 2;
        int[] bridge = new int[count + 1];
        bridge[0] = hip[TrunkSides / 2];
        bridge[count] = hip[0];
        for (int i = 1; i < count; i++)
        {
            float a = PI * i / count;
            bridge[i] = surface.Point(new(0, _rig.Hip - .055f - (.185f + ease) * Sin(a),
                -.042f - (.348f + ease) * Cos(a)), tint);
        }
        return bridge;
    }

    private void Leg(FigureSurface surface, int[] hip, int[] bridge, int side, uint tint = Plain, float ease = 0)
    {
        int[] above = new int[LegSides];
        for (int i = 0; i < LegSides; i++)
        {
            int half = TrunkSides / 2;
            above[i] = i < half ? hip[(TrunkSides + i * side) % TrunkSides] : bridge[i - half];
        }
        float x = Abs(_rig.HipPoint(side).X), kneeX = Abs(_rig.KneePoint(side).X);
        float knee = _rig.Knee, h = _rig.Thigh, widthScale = Size("thighWidth");
        var rows = new Section[]
        {
            new(_rig.Hip - .173f, x - .003f, .318f, -.037f, x),
            new(_rig.Hip - .29f, x - .007f, .30f, -.015f, x),
            new(knee + h * .68f, x - .022f, .286f, .004f, x),
            new(knee + h * .55f, .242f, .265f, .023f, float.Lerp(x, kneeX, .25f)),
            new(knee + h * .41f, .214f, .238f, .038f, float.Lerp(x, kneeX, .55f)),
            new(knee + h * .27f, .182f, .203f, .048f, float.Lerp(x, kneeX, .82f)),
            new(knee + h * .15f, .161f, .174f, .055f, kneeX),
            new(knee + h * .086f, .158f, .159f, .054f, kneeX - .005f),
            new(knee + .041f, .161f, .156f, .047f, kneeX - .004f),
            new(knee, .157f, .157f, .039f, kneeX)
        };
        for (int j = 0; j < rows.Length; j++)
        {
            float t = (rows[j].Y - knee) / h;
            var row = rows[j].Widen(widthScale, Math.Clamp(Min(t, 1 - t) * 3, 0, 1));
            var loop = surface.Loop(LegSides, a =>
            {
                float angle = a - PI / 6;
                var p = row.At(angle, ease);
                // 内侧略收，保留腿间负空间，避免腿距变小时两管相交。
                if (j < 3) p.X = Max(.004f, p.X + ease * Max(0, -Sin(angle)));
                if (j == 0) p.Y -= (.10f + ease) * Pow(Max(0, -Sin(angle)), 4);
                if (j == 1) p.Y -= ease * Max(0, -Sin(angle));
                p.X *= side;
                return p;
            }, tint);
            surface.Join(loop, above, side < 0);
            above = loop;
        }
        LowerLeg(surface, side, above, tint, ease);
    }

    private Section[] CalfSections()
    {
        float x = _rig.LegX, k = Abs(_rig.KneePoint(1).X), y = CharacterRig.Ankle, h = _rig.Calf;
        return [new(y + h * .95f, .15f, .148f, .023f, k),
            new(y + h * .885f, .148f, .147f, .012f, k + .002f),
            new(y + h * .81f, .162f, .165f, -.008f, k + .008f),
            new(y + h * .71f, .181f, .191f, -.037f, k + .016f),
            new(y + h * .62f, .183f, .196f, -.05f, x - .013f),
            new(y + h * .52f, .17f, .18f, -.052f, x - .004f),
            new(y + h * .43f, .148f, .158f, -.047f, x + .001f),
            new(y + h * .30f, .119f, .131f, -.033f, x + .003f),
            new(y + h * .18f, .1f, .118f, -.024f, x + .002f),
            new(y + h * .09f, .092f, .113f, -.013f, x),
            new(y + h * .042f, .097f, .12f, -.007f, x), new(y, .109f, .137f, .002f, x)];
    }

    private void LowerLeg(FigureSurface surface, int side, int[]? above, uint tint, float ease, int start = 0)
    {
        var rows = CalfSections();
        float widthScale = Size("calfWidth");
        for (int i = start; i < rows.Length; i++)
        {
            float t = (rows[i].Y - CharacterRig.Ankle) / _rig.Calf;
            var row = rows[i].Widen(widthScale, Math.Clamp(Min(t, 1 - t) * 3, 0, 1));
            bool hem = tint != Plain && i == start && above is null;
            int[] loop = surface.Loop(LegSides, a =>
            {
                var p = row.At(a - PI / 6, ease + (hem ? .007f : 0));
                p.X *= side;
                return p;
            }, hem ? Gold : tint);
            if (above is not null) surface.Join(loop, above, side < 0);
            above = loop;
            if (start == 0 && tint != Plain && i == 8) return;
        }
        Foot(surface, side, above!, tint, ease);
    }

    // 踵、脚背、跖骨至趾端：绕踝向下放大前弧。足弓只抬内侧中段，脚跟与前掌同在 Y=0。
    private void Foot(FigureSurface surface, int side, int[] above, uint tint, float ease)
    {
        float length = _rig.FootLength, width = _rig.FootWidth;
        var rows = new Section[]
        {
            new(.207f, .107f, .217f, .036f), new(.177f, .107f, .276f, .081f),
            new(.145f, width * .845f, .356f, .153f), new(.117f, width * .99f, .429f, .226f),
            new(.099f, width * 1.06f, .471f, .268f), new(.076f, width * 1.085f, .493f, .29f),
            new(.045f, width * 1.079f, .5f, .297f), new(.019f, width * 1.047f, .493f, .29f),
            new(.005f, width * .99f, .47f, .272f), new(0, width * .88f, .446f, .253f)
        };
        foreach (var row in rows)
        {
            var loop = surface.Loop(LegSides, a =>
            {
                float angle = a - PI / 6, u = Sin(angle), v = Cos(angle);
                float fullness = Math.Clamp((.195f - row.Y) / .095f, 0, 1);
                float taper = 1 + fullness * (.28f * v - .076f * Cos(4 * angle));
                float z = (row.Z + row.Depth * v) * length + v * ease;
                float x = u * (row.Width * taper + ease) + .104f * Max(0, z) - .05f * Pow(Max(0, v), 5) * fullness;
                float arch = tint == Plain ? .027f * Max(-u, 0) * Math.Clamp(1 - row.Y / .1f, 0, 1) : 0;
                return new(side * (_rig.LegX + x), row.Y + arch + ease * Sin(PI * row.Y / CharacterRig.Ankle), z);
            }, tint);
            surface.Join(loop, above, side < 0);
            above = loop;
        }
        surface.Cap(above, new(side * _rig.LegX, 0, length * .22f), side < 0, tint);
    }
}

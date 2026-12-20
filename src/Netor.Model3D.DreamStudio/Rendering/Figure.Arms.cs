using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private const int FingerSides = 16;
    private sealed record ArmChain(FigureBone Shoulder, FigureBone Elbow, FigureBone Wrist);

    private ArmChain Arm(int side)
    {
        string suffix = SideKey(side);
        var shoulder = Bone(_waist, _rig.ShoulderOffset(side), "shoulder" + suffix);
        var elbow = Bone(shoulder, _rig.ElbowOffset, "elbow" + suffix);
        var wrist = Bone(elbow, _rig.WristOffset, "wrist" + suffix);
        Joint(wrist.Joint, new(0, -_rig.PalmLengthUnits * .55f, 0), "palm" + suffix);
        float elbowRelax = _body.Sculpt.ElbowRelax;
        float reach = _rig.RestAngle;
        // 收回前臂，宽胯或短臂时仍为指尖预留空间。挥手终点不受站姿调整影响。
        float elbowX = _rig.Shoulder + _rig.UpperArm * Sin(reach);
        float forearmAngle = Asin(Math.Clamp((_rig.HipWidth + .135f - elbowX) / _rig.Forearm, .053f, .115f));
        _pose.Add(p =>
        {
            float wave = side > 0 ? p.Weight("wave") : 0;
            float bow = p.Weight("bow"), hop = p.Weight("hop");
            // 掌心朝向腿侧，手肘自然微屈（由 ElbowRelax 驱动），垂腕略向前。挥袖只抬角色的左侧。
            shoulder.Joint.EulerAngles = new(.085f - .27f * wave - .55f * bow, 0,
                side * (float.Lerp(reach, 1.33f, wave) + .32f * hop));
            elbow.Joint.EulerAngles = new(-elbowRelax + .13f * wave - .25f * bow, 0,
                side * (float.Lerp(forearmAngle - reach, 1.14f, wave) - .46f * bow));
            wrist.Joint.EulerAngles = new(.10f, side * .19f, side * (-.071f + .36f * wave));
        });
        return new(shoulder, elbow, wrist);
    }

    private void UpperArm(FigureSurface surface, int side, int[][] rows, uint tint, float ease)
    {
        var arm = _arms[side];
        var origin = arm.Shoulder.Rest;
        int[] socket = Socket(rows, ChestOpening, side);
        int[] above = socket;
        int capStart = surface.Count;
        float round = Math.Clamp(_body.Sculpt.ShoulderRoundness, 0f, 2f);
        // 上臂外侧的收宽和下落量逐环变化，内侧仍贴合腋窝。袖山与皮肤使用相同基面。
        ReadOnlySpan<(float X, float Y, float Radius, float Slope, float Depth, float Weight, float Round,
            float Taper, float Drop, float Allowance)> cap =
        [
            (-.064f, -.100f, .052f, .162f, .160f, .09f, .92f, .026f, .020f, .75f),
            (-.025f, -.114f, .080f, .165f, .172f, .21f, 1.00f, .026f, .035f, .40f),
            ( .009f, -.141f, .108f, .154f, .175f, .39f, .88f, .036f, .049f, .15f),
            ( .019f, -.182f, .130f, .134f, .163f, .60f, .62f, .038f, .054f, 0f),
            ( .013f, -.239f, .139f, .104f, .152f, .81f, .32f, .029f, .042f, 0f),
            ( .004f, -.301f, .141f, .062f, .147f, .95f, .10f, .016f, .021f, 0f)
        ];
        foreach (var (dx, dy, width, slope, depth, weight, capRound, taper, drop, allowance) in cap)
        {
            int start = surface.Count;
            var loop = surface.Loop(ArmSides, a =>
            {
                float u = Sin(a), v = Cos(a);
                // 腋下的外法线从躯干侧方转向手臂内侧，不能在肩孔两侧同时扩大半径。
                float inner = Max(0, -u);
                float outer = Max(0, u);
                float offset = u + inner * Max(0, 1.52f - 2.5f * weight);
                // 三角肌圆润外弧（ShoulderRoundness）：肩头上弧呈圆润下垂过渡，不再水平直切。
                float deltoidX = -taper * outer + .010f * round * capRound * Sin(PI * outer) * (1f - .35f * v * v);
                float deltoidDrop = -(.025f * round * capRound + drop) * Pow(outer, 1.45f)
                    + ease * .30f * outer * outer * (1 - weight);
                // 肩孔前后腋窝交界处柔化 Z/X 过渡差值，显著弱化腋下竖向硬折痕。
                float seamBlend = 1f - weight;
                float axillaFront = Max(0f, v);
                float axillaBack = Max(0f, -v);
                float axillaSmoothZ = round * seamBlend * (.45f + .55f * inner) * (-.011f * axillaFront + .007f * axillaBack);
                float axillaSmoothX = -.004f * round * seamBlend * inner * (axillaFront + axillaBack);
                return origin + new Vector3(
                    side * (dx + width * u + deltoidX + axillaSmoothX + ease * offset),
                    dy + slope * u + deltoidDrop + ease * u * (1 - weight),
                    (depth + ease * (1 + allowance)) * v + axillaSmoothZ);
            }, tint);
            surface.Bind(start, arm.Shoulder, weight);
            surface.Join(loop, above, side < 0);
            above = loop;
        }
        FairShoulder(surface, rows, socket, capStart, side);
        float length = _rig.UpperArm, widthScale = Size("upperArmWidth");
        foreach (var row in new Section[]
        {
            new(-.38f, .137f, .146f, -.005f),
            new(-.38f - (length - .38f) * .3f, .132f, .144f, -.009f),
            new(-length * .72f, .12f, .132f, -.014f),
            new(-length + .115f, .103f, .112f, -.015f),
            new(-length + .082f, .101f, .107f, -.013f),
            new(-length + .05f, .101f, .104f, -.011f),
            new(-length + .025f, .103f, .105f, -.008f),
            new(-length, .106f, .107f, -.006f)
        })
        {
            int start = surface.Count;
            float t = -row.Y / length;
            var section = row.Widen(widthScale, Math.Clamp(Min(t - .25f, 1 - t) * 4, 0, 1));
            float taper = .016f * Math.Clamp((.96f - t) / .58f, 0, 1);
            var loop = surface.Loop(ArmSides, a =>
            {
                var p = section.At(side * a, ease);
                p.X -= side * taper * Max(0, Sin(a));
                return origin + p;
            }, tint);
            surface.Bind(start, arm.Elbow, ElbowWeight(row.Y + length));
            surface.Join(loop, above, side < 0);
            above = loop;
            if (tint != Plain && (ease >= CapeEase || row.Y <= -length * .72f)) return;
        }
        Forearm(surface, side, above);
    }

    private static float ElbowWeight(float y) => Math.Clamp(.5f - y / .37f, 0, 1);

    // 袖笼与前臂使用相同的肘部权重，绕腕的开口给腕饰留出位置。
    private void Forearm(FigureSurface surface, int side, int[]? above, Part? sleeve = null)
    {
        var arm = _arms[side];
        float length = _rig.Forearm, widthScale = Size("forearmWidth");
        float flare = (float)(sleeve?.Width ?? .44) - .20f;
        uint cloth = sleeve is null ? Plain : Dye(sleeve);
        foreach (var row in new Section[]
        {
            new(.32f * _rig.UpperArm, .128f, .14f, -.014f),
            new(.115f, .103f, .112f, -.015f),
            new(.05f, .101f, .104f, -.011f),
            new(0, .106f, .107f, -.006f),
            new(-.035f, .110f, .111f, -.003f),
            new(-.07f, .113f, .115f),
            new(-length * .21f, .12f, .129f, .006f),
            new(-length * .33f, .115f, .13f, .012f),
            new(-length * .48f, .1f, .116f, .014f),
            new(-length * .65f, .081f, .097f, .012f),
            new(-length * .79f, .068f, .085f, .008f),
            new(-length * .846f, .065f, .082f, .005f),
            new(-length * .90f, .062f, .081f, .004f),
            new(-length * .92f, .061f, .081f, .003f),
            new(-length * .95f, .061f, .082f, .001f),
            new(-length * .975f, .061f, .084f),
            new(-length, .062f, .085f)
        })
        {
            float fraction = -row.Y / length;
            if (sleeve is null ? fraction <= 0 : fraction > .93f) continue;
            int start = surface.Count;
            var section = row.Widen(widthScale, Math.Clamp(Min(fraction, 1 - fraction) * 4, 0, 1));
            uint tint = sleeve is not null && (above is null || fraction is > .84f and < .88f or > .91f) ? Gold : cloth;
            var loop = surface.Loop(ArmSides, a =>
            {
                var p = section.At(a);
                if (sleeve is not null)
                {
                    float t = Max(0, fraction);
                    float fold = (.04f + flare * .49f) * t * t * (1 + .09f * Cos(a * 8));
                    p.X += (.027f + fold * .53f) * Sin(a) + fold * .32f;
                    p.Z += (.027f + fold) * Cos(a);
                }
                p.X *= side;
                return p + arm.Elbow.Rest;
            }, tint);
            if (fraction > .79f) surface.Bind(start, arm.Wrist, WristWeight(length + row.Y));
            else surface.Bind(start, arm.Elbow, ElbowWeight(row.Y));
            if (above is not null) surface.Join(loop, above, side < 0);
            above = loop;
        }
        if (sleeve is null) Hand(surface, side, above!);
    }

    private static float WristWeight(float y) => Math.Clamp(.5f - y / .26f, 0, 1);

    private void Hand(FigureSurface body, int side, int[] above)
    {
        var wrist = _arms[side].Wrist;
        float width = _rig.PalmWidth;
        float curl = _body.Sculpt.FingerCurl;
        foreach (var row in new Section[]
        {
            new(-.026f, .063f, float.Lerp(.085f, width, .16f)),
            new(-.053f, .064f, float.Lerp(.085f, width, .32f)),
            new(-.107f, .069f, width * .97f, .01f),
            new(-.17f, .07f, width * 1.06f, .009f),
            new(-.23f, .063f, width * 1.045f, .003f),
            new(-.285f, .052f, width),
            new(-_rig.PalmLengthUnits, .04f, width * .94f)
        })
        {
            int start = body.Count;
            float palmT = Math.Clamp(-row.Y / _rig.PalmLengthUnits, 0f, 1f);
            float palmCup = -side * .020f * curl * palmT * palmT;
            var loop = body.Loop(ArmSides, a => wrist.Rest + row.At(side * a) + new Vector3(palmCup, 0, 0));
            body.Bind(start, wrist, WristWeight(row.Y));
            body.Join(loop, above, side < 0);
            above = loop;
        }
        int cap = body.Count;
        body.Cap(above, wrist.Rest + new Vector3(-side * .020f * curl, -.34f, 0), side < 0);
        body.Bind(cap, wrist);
        for (int i = 0; i < 4; i++)
        {
            float length = _rig.FingerLength * (i switch { 0 => .94f, 1 => 1, 2 => .955f, _ => .78f });
            Finger(body, side, wrist, i, length);
        }
        Finger(body, side, wrist, -1, _rig.FingerLength * .9f);
    }

    private void Finger(FigureSurface body, int side, FigureBone wrist, int index, float length)
    {
        bool thumb = index < 0;
        float width = _rig.PalmWidth, z = thumb ? .63f : (1.5f - index) * .49f;
        float radius = width * (thumb ? .31f : index == 3 ? .205f : .234f);
        float curl = _body.Sculpt.FingerCurl;
        // 放松态五指自然微弯：食指微伸，中指/无名指/小指依次增弯，大拇指微内扣，彻底告别笔直木棍手。
        float fingerCurl = thumb
            ? curl * .65f
            : curl * (.75f + .28f * index);
        float palmCup = -side * .020f * curl;
        var at = wrist.Rest + new Vector3(thumb ? palmCup * .4f : palmCup, thumb ? -.133f : -.289f, width * z);

        Vector3 Center(float t)
        {
            if (thumb)
            {
                float bend = (.082f + .16f * fingerCurl * t) * t;
                float thumbDrop = length * (t - .12f * fingerCurl * t * t);
                return at + new Vector3(-side * bend, -thumbDrop, width * (.78f - .15f * fingerCurl * t) * t);
            }
            // 三节指骨沿弧线自然向掌心（-side * X）弯曲，同时纵向略微收短保持骨长守恒。
            float angle = fingerCurl * 2.2f * t;
            float inward = (.055f + .38f * fingerCurl) * length * t * t;
            float drop = length * (t - .16f * fingerCurl * fingerCurl * t * t * t);
            float splay = width * .14f * z * t * (1f - .25f * Min(1f, angle));
            return at + new Vector3(-side * inward, -drop, splay);
        }

        int start = body.Count;
        int[]? above = null;
        foreach (float t in new[] { 0, .18f, .34f, .50f, .66f, .78f, .88f, .94f, .975f })
        {
            float r = radius * (t < .24f ? 1.18f : t > .95f ? .54f : .994f - .19f * t);
            // 截面随指节微弯倾斜，使关节处圆柱平滑过渡无挤压。
            Vector3 c = Center(t);
            Vector3 tangent = Vector3.Normalize(Center(Min(1f, t + .04f)) - Center(Max(0f, t - .04f)));
            Vector3 axisZ = Vector3.UnitZ;
            Vector3 axisX = Vector3.Normalize(Vector3.Cross(axisZ, -tangent));
            var loop = body.Loop(FingerSides, a => c + axisX * (r * Sin(a)) + axisZ * (r * Cos(a)));
            if (above is null) body.Cap(loop, at, true);
            else body.Join(loop, above);
            above = loop;
        }
        body.Cap(above!, Center(1), false);
        body.Bind(start, wrist);
    }
}

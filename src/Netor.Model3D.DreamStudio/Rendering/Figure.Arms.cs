using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private sealed record ArmChain(FigureBone Shoulder, FigureBone Elbow, FigureBone Wrist);

    private ArmChain Arm(int side)
    {
        string suffix = SideKey(side);
        var shoulder = Bone(_waist, _rig.ShoulderOffset(side), "shoulder" + suffix);
        var elbow = Bone(shoulder, _rig.ElbowOffset, "elbow" + suffix);
        var wrist = Bone(elbow, _rig.WristOffset, "wrist" + suffix);
        Joint(wrist.Joint, new(0, -CharacterRig.PalmLength * .55f, 0), "palm" + suffix);
        _pose.Add(p =>
        {
            float wave = side > 0 ? p.Weight("wave") : 0;
            float bow = p.Weight("bow"), hop = p.Weight("hop");
            float reach = _rig.RestAngle;
            // 掌心朝向腿侧，手肘略向后，垂腕略向前。挥袖只抬角色的左侧。
            shoulder.Joint.EulerAngles = new(.085f - .27f * wave - .55f * bow, 0,
                side * (float.Lerp(reach, 1.33f, wave) + .32f * hop));
            elbow.Joint.EulerAngles = new(-.236f + .13f * wave - .25f * bow, 0,
                side * (float.Lerp(.115f - reach, 1.14f, wave) - .46f * bow));
            wrist.Joint.EulerAngles = new(.10f, side * .19f, side * (-.071f + .36f * wave));
        });
        return new(shoulder, elbow, wrist);
    }

    private void UpperArm(FigureSurface surface, int side, int[] socket, uint tint, float ease)
    {
        var arm = _arms[side];
        var origin = arm.Shoulder.Rest;
        int[] above = socket;
        // 肩峰外侧向上拱起，内侧贴腋下；截面由肩孔的竖直平面逐渐转到肱骨的横断面。
        foreach (var (dx, dy, width, slope, depth, weight) in new (float, float, float, float, float, float)[]
        {
            (-.061f, -.097f, .049f, .19f, .145f, .09f), (-.018f, -.105f, .076f, .194f, .161f, .21f),
            (.015f, -.13f, .107f, .181f, .17f, .39f), (.023f, -.174f, .132f, .156f, .163f, .60f),
            (.016f, -.234f, .141f, .119f, .152f, .81f), (.005f, -.30f, .143f, .069f, .148f, .95f)
        })
        {
            int start = surface.Count;
            var loop = surface.Loop(ArmSides, a =>
            {
                float u = Sin(a), v = Cos(a);
                // 腋下的外法线从躯干侧方转向手臂内侧，不能在肩孔两侧同时扩大半径。
                float inner = Max(0, -u);
                float offset = u + inner * Max(0, 1.52f - 2.5f * weight);
                return origin + new Vector3(side * (dx + width * u + ease * offset),
                    dy + slope * u + ease * u * (1 - weight), (depth + ease) * v);
            }, tint);
            surface.Bind(start, arm.Shoulder, weight);
            surface.Join(loop, above, side < 0);
            above = loop;
        }
        float length = _rig.UpperArm, widthScale = Size("upperArmWidth");
        foreach (var row in new Section[]
        {
            new(-.38f, .137f, .146f, -.005f), new(-.38f - (length - .38f) * .3f, .132f, .144f, -.009f),
            new(-length * .72f, .12f, .132f, -.014f), new(-length + .115f, .103f, .112f, -.015f),
            new(-length + .05f, .101f, .104f, -.011f), new(-length, .106f, .107f, -.006f)
        })
        {
            int start = surface.Count;
            float t = -row.Y / length;
            var section = row.Widen(widthScale, Math.Clamp(Min(t - .25f, 1 - t) * 4, 0, 1));
            var loop = surface.Loop(ArmSides, a => origin + section.At(side * a, ease), tint);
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
            new(.32f * _rig.UpperArm, .128f, .14f, -.014f), new(.115f, .103f, .112f, -.015f),
            new(.05f, .101f, .104f, -.011f), new(0, .106f, .107f, -.006f),
            new(-.07f, .113f, .115f), new(-length * .21f, .12f, .129f, .006f),
            new(-length * .33f, .115f, .13f, .012f), new(-length * .48f, .1f, .116f, .014f),
            new(-length * .65f, .081f, .097f, .012f), new(-length * .79f, .068f, .085f, .008f),
            new(-length * .846f, .065f, .082f, .005f), new(-length * .90f, .062f, .081f, .004f),
            new(-length * .92f, .061f, .081f, .003f), new(-length * .975f, .061f, .084f),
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
        foreach (var row in new Section[]
        {
            new(-.053f, .064f, float.Lerp(.085f, width, .32f)), new(-.107f, .069f, width * .97f, .01f),
            new(-.17f, .07f, width * 1.06f, .009f), new(-.23f, .063f, width * 1.045f, .003f),
            new(-.285f, .052f, width), new(-CharacterRig.PalmLength, .04f, width * .94f)
        })
        {
            int start = body.Count;
            var loop = body.Loop(ArmSides, a => wrist.Rest + row.At(side * a));
            body.Bind(start, wrist, WristWeight(row.Y));
            body.Join(loop, above, side < 0);
            above = loop;
        }
        int cap = body.Count;
        body.Cap(above, wrist.Rest + new Vector3(0, -.34f, 0), side < 0);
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
        var at = wrist.Rest + new Vector3(0, thumb ? -.133f : -.289f, width * z);
        Vector3 Center(float t) => at + new Vector3(-side * (thumb ? .082f * t : .063f * t * t),
            -length * t, thumb ? width * .78f * t : width * .14f * z * t);
        int start = body.Count;
        int[]? above = null;
        foreach (float t in new[] { 0, .23f, .43f, .63f, .78f, .9f, .965f })
        {
            float r = radius * (t < .24f ? 1.18f : t > .95f ? .54f : .994f - .19f * t);
            var loop = body.Loop(12, a => Center(t) + new Vector3(r * Sin(a), 0, r * Cos(a)));
            if (above is null) body.Cap(loop, at, true);
            else body.Join(loop, above);
            above = loop;
        }
        body.Cap(above!, Center(1), false);
        body.Bind(start, wrist);
    }
}

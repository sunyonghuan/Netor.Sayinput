using System.Numerics;
using System.Runtime.InteropServices;
using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    // 下颌、颧弓、额骨和枕骨不共用一个球心。密集采样正脸，背面只延续颅骨轮廓。
    private float Pole => _rig.HeadHeightUnits / 2;

    private static float Soft(float t) => Exp(-t * t);

    // PCHIP（单调分段三次 Hermite）插值，保证对任意非均匀 Y 节点 C¹ 连续、无过冲、彻底消除头颅水平梯田环纹。
    private static float EvalPchip(BodyContourSection[] skull, int upper, float y, int channel)
    {
        int n = skull.Length;
        int i = upper - 1;
        float x0 = skull[i].Y, x1 = skull[i + 1].Y;
        float h = x1 - x0;
        float t = Math.Clamp((y - x0) / h, 0f, 1f);

        static float Value(BodyContourSection s, int ch) => ch switch
        {
            0 => s.Width,
            1 => s.Depth,
            _ => s.Z
        };

        static float Secant(BodyContourSection[] arr, int idx, int ch) =>
            (Value(arr[idx + 1], ch) - Value(arr[idx], ch)) / (arr[idx + 1].Y - arr[idx].Y);

        static float Tangent(BodyContourSection[] arr, int idx, int ch)
        {
            int last = arr.Length - 1;
            if (idx == 0)
            {
                float d0 = Secant(arr, 0, ch);
                float d1 = Secant(arr, 1, ch);
                float h0 = arr[1].Y - arr[0].Y;
                float h1 = arr[2].Y - arr[1].Y;
                float m = ((2 * h0 + h1) * d0 - h0 * d1) / (h0 + h1);
                if (Sign(m) != Sign(d0)) return 0f;
                if (Sign(d0) != Sign(d1) && Abs(m) > Abs(3 * d0)) return 3 * d0;
                return m;
            }
            if (idx == last)
            {
                float dn = Secant(arr, last - 1, ch);
                float dPrev = Secant(arr, last - 2, ch);
                float hn = arr[last].Y - arr[last - 1].Y;
                float hPrev = arr[last - 1].Y - arr[last - 2].Y;
                float m = ((2 * hn + hPrev) * dn - hn * dPrev) / (hn + hPrev);
                if (Sign(m) != Sign(dn)) return 0f;
                if (Sign(dn) != Sign(dPrev) && Abs(m) > Abs(3 * dn)) return 3 * dn;
                return m;
            }
            float dl = Secant(arr, idx - 1, ch);
            float dr = Secant(arr, idx, ch);
            if (dl * dr <= 0f) return 0f;
            float hl = arr[idx].Y - arr[idx - 1].Y;
            float hr = arr[idx + 1].Y - arr[idx].Y;
            float w1 = 2 * hr + hl;
            float w2 = hr + 2 * hl;
            return (w1 + w2) / (w1 / dl + w2 / dr);
        }

        float y0 = Value(skull[i], channel);
        float y1 = Value(skull[i + 1], channel);
        float m0 = Tangent(skull, i, channel);
        float m1 = Tangent(skull, i + 1, channel);
        float t2 = t * t, t3 = t2 * t;
        float h00 = 2 * t3 - 3 * t2 + 1;
        float h10 = t3 - 2 * t2 + t;
        float h01 = -2 * t3 + 3 * t2;
        float h11 = t3 - t2;
        return h00 * y0 + h10 * h * m0 + h01 * y1 + h11 * h * m1;
    }

    private Vector3 SkullPoint(float y, float a)
    {
        var skull = _body.Skull;
        int upper = 1;
        while (upper < skull.Length - 1 && skull[upper].Y < y) upper++;

        float width, depth, z;
        if (upper == 1)
        {
            // 下极点（下巴尖）保持圆弧收束，避免锥尖；用平滑过渡对接内部 PCHIP 段。
            BodyContourSection low = skull[0], high = skull[1];
            float t = Math.Clamp((y - low.Y) / (high.Y - low.Y), 0f, 1f);
            float arc = Sqrt(t);
            width = float.Lerp(low.Width, high.Width, arc);
            depth = float.Lerp(low.Depth, high.Depth, arc);
            z = EvalPchip(skull, upper, y, 2);
        }
        else if (upper == skull.Length - 1)
        {
            // 上极点（头顶）按圆弧收束，消除顶环折痕。
            BodyContourSection low = skull[^2], high = skull[^1];
            float t = Math.Clamp((y - low.Y) / (high.Y - low.Y), 0f, 1f);
            float arc = 1f - Sqrt(1f - t);
            width = float.Lerp(low.Width, high.Width, arc);
            depth = float.Lerp(low.Depth, high.Depth, arc);
            z = EvalPchip(skull, upper, y, 2);
        }
        else
        {
            width = Max(0f, EvalPchip(skull, upper, y, 0));
            depth = Max(0f, EvalPchip(skull, upper, y, 1));
            z = EvalPchip(skull, upper, y, 2);
        }

        var p = new Section(y, width, depth, z).At(a);
        p.X *= 1 + (Size("faceWidth") - 1) * Math.Clamp((.17f - y) / .245f, 0, 1);
        return p;
    }

    private void Face()
    {
        const int columns = 192, rows = 160;
        var skull = _body.Skull;
        float pole = Pole;
        var surface = new FigureSurface();
        var features = new List<Relief>();
        int[]? previous = null;
        for (int j = 1; j < rows; j++)
        {
            float y = -pole * Cos(PI * j / rows);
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
            if (previous is null) surface.Cap(loop, new(0, -pole, skull[0].Z), false);
            else surface.Join(previous, loop);
            previous = loop;
        }
        surface.Cap(previous!, new(0, pole, skull[^1].Z), true);
        var head = Mount(_head, surface, "face");
        AnimateFace(head.Geometry, features);

        if (_body.Sculpt.DetailedEyes)
        {
            foreach (int side in Sides) BuildEyeball(side);
        }

        foreach (int side in Sides)
        {
            var ear = Joint(_head, Ear(side), "ear" + SideKey(side));
            if (_body.Sculpt.DetailedEars)
            {
                // 柔和后倾（-.16 rad）与轻度外张（.11 rad），使耳廓自然贴合侧颅无外翘尖角。
                // 后倾约 14 度，外张收到约 4 度，避免耳廓像薄片一样向外翘。
                ear.EulerAngles = new(-.25f, side * .07f, side * .01f);
                BuildDetailedEar(ear, side);
            }
            else
            {
                ear.EulerAngles = new(-.22f, side * .3f, 0);
                Bead(ear, default, new(.034f, .088f, .049f));
                Bead(ear, new(side * .015f, -.045f, .01f), new(.024f, .041f, .032f));
            }
        }
    }

    // 独立 3D 眼球（带微凸角膜/虹膜），挂在 _head 下随 eyeSpacing 与 eyeSize 精确定位。
    private void BuildEyeball(int side)
    {
        float spacing = .101f * Size("eyeSpacing");
        float eyeSize = Size("eyeSize");
        float radius = _body.Sculpt.EyeRadius * (.65f + .35f * eyeSize);
        float eyeY = -.024f;
        float eyeX = side * spacing;

        // 从颅骨正面采样基准 Z，使眼球自然镶嵌在眼窝内，角膜微露于眼裂，眨眼时由上眼睑完整覆盖不穿模。
        float baseZ = SampleFaceFrontZ(eyeX, eyeY);
        float eyeZ = baseZ - radius * .86f - _body.Sculpt.EyeDepth * .32f;

        const int segs = 20, rings = 12;
        var surface = new FigureSurface();
        int[]? prev = null;
        for (int r = 1; r < rings; r++)
        {
            float phi = PI * r / rings;
            float sinPhi = Sin(phi);
            float cosPhi = Cos(phi);
            var loop = surface.Loop(segs, a =>
            {
                float x = sinPhi * Sin(a);
                float y = -cosPhi;
                float z = sinPhi * Cos(a);
                // 前极（角膜/虹膜区）微凸，赋予眼球真实光学曲面层次。
                float cornea = z > .62f ? .11f * Pow((z - .62f) / .38f, 1.6f) : 0f;
                float rad = radius * (1f + cornea);
                // 眼裂露出的是前半球偏下的区域，圆心下移后瞳孔才落在可见眼睛中央。
                float irisX = x;
                float irisY = y + .18f;
                float iris = irisX * irisX + irisY * irisY;
                uint tint = z > .35f && iris < .045f ? 0x1A1A1Au : 0xF4F1ECu;
                return (new Vector3(eyeX + rad * x, eyeY + rad * y, eyeZ + rad * z), tint);
            });
            if (prev is null) surface.Cap(loop, new(eyeX, eyeY - radius, eyeZ), false, 0xF4F1ECu);
            else surface.Join(prev, loop);
            prev = loop;
        }
        surface.Cap(prev!, new(eyeX, eyeY + radius, eyeZ), true, 0xF4F1ECu);
        var eye = Mount(_head, surface, "eye" + SideKey(side));
        eye.Material = _materialsCatalog.GetOrFallback(MaterialRole.Eye, ColorF.FromHex(0xF4F1EC), vertexColors: true);
    }

    // 在给定 (x, y) 近似反求正面颅骨 + 浮雕基准 Z，保证眼球定位随脸宽/眼距自适应。
    private float SampleFaceFrontZ(float x, float y)
    {
        var center = SkullPoint(y, 0f);
        var sidePt = SkullPoint(y, PI / 2f);
        float w = Max(.05f, Abs(sidePt.X));
        float sinA = Math.Clamp(x / w, -.9f, .9f);
        float a = Asin(sinA);
        var p = SkullPoint(y, a);
        return p.Z + Profile(p.X, y);
    }

    // 程序化 3D 耳廓网格：单一 C¹ 光滑极参数 phi ∈ (0, PI) 从耳背贴颅 -> 圆润外耳轮卷边 -> 耳甲腔内凹 -> 耳屏微凸 -> 耳垂，
    // 全程无分段阶跃，且绕序严格保证左右耳 100% 法线朝外、有向体积 > 0。
    private void BuildDetailedEar(Object3D parent, int side)
    {
        float scale = _body.Sculpt.EarScale;
        const int uCount = 24;
        const int vCount = 14;
        var surface = new FigureSurface();
        int[][] rings = new int[vCount][];

        // 连续平滑的 C 形耳廓包络：(y, z) 为耳廓平面，x = side * depthX 为耳廓内外厚度。
        // phi = 0 在耳背贴颅中心，phi = PI/2 为外耳轮最外缘，phi = PI 在正面耳甲腔中心。
        for (int vi = 0; vi < vCount; vi++)
        {
            float phi = PI * (vi + 1) / (vCount + 1);
            float radial = Sin(phi);             // 0 -> 1 -> 0，在 phi = PI/2 处 C¹ 达峰
            float half = -Cos(phi);              // -1（耳背中心）-> 0（外耳轮缘）-> +1（耳甲腔中心）
            float frontMask = .5f * (1f + half); // 0（耳背）-> 0.5（外耳轮）-> 1（正面中心），全程 C∞ 平滑
            float backMask = 1f - frontMask;

            // u 绕耳廓轮廓一圈：0=耳顶，PI/2=后缘，PI=耳垂底，3PI/2=前缘（贴脸颊）。
            rings[vi] = surface.Loop(uCount, u =>
            {
                float sinU = Sin(u), cosU = Cos(u);

                // 周期光滑角度距离（防止 u=0/2PI 接缝处导数跳变）。
                float topArc = Exp(-2.2f * (1f - cosU));
                float lobe = Exp(-3.2f * (1f + cosU));
                float backArc = .5f * (1f + sinU); // 0（前缘）.. 1（后缘）
                float tragusAngular = Exp(-8.0f * (1f + sinU)) * Exp(-4.5f * cosU * cosU); // 前缘中下部

                // 光滑耳廓平面轮廓（上宽圆润、后缘柔弧、下端肉感耳垂、前缘内收贴面）。
                float outlineY = (.090f * cosU - .015f * lobe + .007f * topArc) * scale;
                float backBulge = .60f + .44f * backArc;
                float outlineZ = (-.054f * sinU * backBulge - .008f * cosU + .007f * lobe) * scale;

                // 耳廓中心略向后下偏移，与正面耳甲腔自然居中。
                float centerY = -.004f * scale;
                float centerZ = -.005f * scale;
                float localY = centerY + outlineY * radial;
                float localZ = centerZ + outlineZ * radial;

                // 全程 C¹ 连续厚度场：
                // - 基准椭球厚度：back=-0.018 -> rim=+0.008 -> front=+0.022（全程平滑无阶跃）
                // - 外耳轮圆润卷边（phi ≈ 0.56*PI，后上缘饱满、前缘柔和收敛）
                // - 耳甲腔自然内凹（仅在正面中内圈 phi ≈ 0.80*PI，保留足够壁厚防止正背面翻转）
                // - 耳屏微凸（前缘耳道口外侧）
                // - 圆润耳垂（底部肉感饱满并轻贴面颊）
                float rimBand = Soft((phi - .56f * PI) / (.22f * PI));
                float conchaBand = Soft((phi - .80f * PI) / (.18f * PI));
                float tragusBand = Soft((phi - .76f * PI) / (.17f * PI));
                float lobeBand = Soft((phi - .58f * PI) / (.30f * PI));

                float baseX = (.007f + .016f * half) * scale;
                float helixRim = .012f * rimBand * (.35f + .65f * backArc) * (1f - .55f * lobe) * scale;
                float conchaDip = -.011f * conchaBand * (.45f + .55f * backArc) * (1f - .70f * lobe) * scale;
                float tragusBump = .009f * tragusBand * tragusAngular * scale;
                float lobeFull = .009f * lobeBand * lobe * scale;

                // 整体轻度后缘微张、耳垂与前缘柔顺贴颅，保证耳根背面微贴侧颅且正面耳屏/耳甲腔完全外露。
                float contourTilt = (.005f * backArc * radial - .005f * lobe * frontMask - .002f * backMask) * scale;
                float depthX = baseX + helixRim + conchaDip + tragusBump + lobeFull + contourTilt;

                // 前缘贴颅、后缘外张：以前缘（靠近脸）为支点向内收，后缘（靠近后脑）保持张开，
                // 消除“只有中间贴着、前后两端翘起”的跷跷板。
                float frontEdge = 1f - backArc;
                depthX -= .006f * frontEdge * frontEdge * scale;
                depthX += .012f * backArc * backArc * scale;
                localZ -= .030f * backArc * backArc * radial * scale;

                return new Vector3(side * depthX, localY, localZ);
            });

            // 绕序验证：phi 增方向在外耳轮处沿 +side*X，u 增方向 (0->PI/2) 从 +Y 向 -Z，
            // 当 side > 0 时 (dP/du) x (dP/dphi) 沿径向朝内，故 reverse: side > 0 使外法线 100% 朝外。
            if (vi > 0) surface.Join(rings[vi - 1], rings[vi], reverse: side > 0);
        }

        // 背面贴颅中心封口 (phi=0) 与正面耳甲腔中心封口 (phi=PI)，与相邻环共享边且法线严格朝外。
        surface.Cap(rings[0], new Vector3(side * (-.010f * scale), -.004f * scale, -.005f * scale), top: side > 0);
        surface.Cap(rings[^1], new Vector3(side * (.015f * scale), -.004f * scale, -.005f * scale), top: side < 0);
        Mount(parent, surface, "ear.mesh" + SideKey(side));
    }

    // 耳根背面轻贴入侧颅约 0.004–0.006（对照 SkullPoint(-0.066, PI/2) 半径 ~0.228），耳廓主体、耳屏与耳甲腔完整露在侧颅外侧。
    private Vector3 Ear(int side) => new(side * .234f * (.36f + .64f * Size("faceWidth")), -.066f, -.020f);

    private float Profile(float x, float y)
    {
        float u = Abs(x);
        // 颧面、鼻根、鼻梁、鼻尖、鼻翼、鼻孔微凹与下巴都是连续同色浮雕，正/侧/3-4 近景均柔和清晰。
        float cheek = .027f * Soft((u - .126f) / .064f) * Soft((y + .094f) / .082f);
        float bridge = .036f * Soft(u / .033f) * Soft((y + .064f) / .094f);
        float tip = .034f * Soft(u / .039f) * Soft((y + .130f) / .037f);
        float wing = .025f * Soft((u - .034f) / .019f) * Soft((y + .141f) / .021f);
        float nostril = -.008f * Soft((u - .021f) / .011f) * Soft((y + .152f) / .010f);
        float philtrum = -.004f * Soft(u / .013f) * Soft((y + .184f) / .020f);
        float chin = .018f * Soft(u / .070f) * Soft((y + .313f) / .032f);
        return cheek + (bridge + tip + wing + nostril) * Size("noseHeight") + philtrum + chin;
    }

    private readonly record struct Relief(int Index, Vector3 Point);
    private readonly record struct Expression(float Blink, float Brow, float Smile, float Jaw, float Width, float Press);

    private void AnimateFace(BufferGeometry geometry, List<Relief> relief)
    {
        float spacing = .101f * Size("eyeSpacing"), eyeSize = Size("eyeSize");
        float eyeDepth = _body.Sculpt.EyeDepth;
        bool detailedEyes = _body.Sculpt.DetailedEyes;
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
                float offset = point.Y > -.12f
                    ? Eye(point, current, spacing, eyeSize, eyeDepth, detailedEyes)
                    : Mouth(point, current);
                points[index] = point with { Z = point.Z + offset };
            }
            positions.NeedsUpdate();
            normals.Update(points);
            geometry.InvalidateBounds();
        });
    }

    private static float Eye(Vector3 p, Expression expression, float spacing, float eyeSize, float eyeDepth, bool detailedEyes)
    {
        float u = (Abs(p.X) - spacing) / eyeSize;
        float y = p.Y + .024f - u * .074f;
        float brow = .021f * Soft(u / .082f) * Soft((y - .064f - expression.Brow * .024f + 4 * u * u) / .028f);
        float depth = detailedEyes ? eyeDepth : .019f;
        float orbit = -depth * Soft(u / .062f) * Soft(y / .046f);
        float open = 1 - expression.Blink;
        float arc = .021f * open * (1 - Pow(u / .052f, 2));
        if (!detailedEyes)
        {
            float lid = .021f * Soft(y / .024f) - .011f * Soft((y - arc + .006f) / .007f);
            return brow + orbit + lid * Soft(u / .044f);
        }

        // 立体眼眶 + 上下眼睑缘厚度：睁眼时在眼裂中心收凹露出独立眼球，眨眼时上眼睑前移覆盖不穿模。
        float aperture = Max(0f, 1f - Pow(u / .046f, 2));
        float upperMargin = .019f * open * aperture;
        float lowerMargin = -.012f * open * aperture;
        float upperLid = (.020f + .011f * expression.Blink) * Soft((y - upperMargin - .007f) / .013f);
        float lowerLid = .014f * Soft((y - lowerMargin + .007f) / .013f);
        float slitOpening = -depth * 1.15f * open * Soft((y - .003f * open) / (.008f + .011f * open)) * Soft(u / .041f);
        float crease = -.007f * open * Soft((y - upperMargin - .019f) / .007f) * Soft(u / .045f);
        return brow + orbit + (upperLid + lowerLid) * Soft(u / .052f) + slitOpening + crease;
    }

    private static float Mouth(Vector3 p, Expression expression)
    {
        float u = Abs(p.X) / expression.Width;
        float y = p.Y + .225f - expression.Smile * .027f * u * u;
        float open = .024f * expression.Jaw * Max(0, 1 - u * u);
        // 柔和的上下唇峰（M 形上唇弓 + 丰润下唇）与清晰唇缝。
        float cupidBow = .0035f * Soft((Abs(u) - .28f) / .22f) - .0025f * Soft(u / .18f);
        float upperLip = .0135f * Soft((y - .011f - cupidBow) / .0095f);
        float lowerLip = .0145f * Soft((y + .013f + open) / .0115f);
        float crease = .016f * Soft((y + open * .5f) / (.0055f + open * .52f));
        return ((upperLip + lowerLip) * (1 - .6f * expression.Press) - crease) * Soft(u * u);
    }
}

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
        // 在鼻孔与鼻小柱处插入专用纬环，原主体拓扑预算保持不变。
        float[] baseY = Enumerable.Range(1, rows - 1)
            .Select(j => -Pole * Cos(PI * j / rows))
            .Where(y => y is < -.163f or > -.141f)
            .Concat([-.163f, -.159f, -.1545f, -.150f, -.145f, -.141f])
            .OrderBy(y => y).ToArray();
        var skull = _body.Skull;
        float pole = Pole;
        var surface = new FigureSurface();
        var features = new List<Relief>();
        int[]? previous = null;
        for (int j = 0; j < baseY.Length; j++)
        {
            float y = baseY[j];
            var loop = surface.Loop(columns, phase =>
            {
                float a = phase - .57f * Sin(phase);
                var p = SkullPoint(y, a);
                if (_body.Sculpt.DetailedEars && Abs(Sin(a)) > .75f)
                {
                    // 颞侧在耳屏前形成一小段缓坡，沿耳根上下两端自然消退。
                    float root = Soft((y + .073f) / .053f) * Soft((p.Z - .028f) / .036f);
                    p.X += .0055f * Sin(a) * root * _body.Sculpt.EarScale;
                }
                if (Cos(a) > .44f && y is > -.352f and < .17f)
                {
                    // 在侧颊边缘同时收平位移与斜率，避免侧面出现明暗折线。
                    float blend = Math.Clamp((Cos(a) - .44f) / .28f, 0f, 1f);
                    blend = blend * blend * (3f - 2f * blend);
                    p.Z += Profile(p.X, y, out float openingY) * blend;
                    p.Y += openingY * blend;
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
    private float GlobeRadius(float size) => _body.Sculpt.EyeRadius * (.65f + .35f * size);
    private float GlobeZ(float x, float radius) => SampleFaceFrontZ(x, -.024f) - radius - .42f * _body.Sculpt.EyeDepth;
    private const float CorneaLift = .032f;

    private void BuildEyeball(int side)
    {
        float spacing = .101f * Size("eyeSpacing");
        float eyeSize = Size("eyeSize");
        float radius = GlobeRadius(eyeSize);
        float eyeY = -.024f;
        float eyeX = side * spacing;

        // 从颅骨正面采样基准 Z，使眼球自然镶嵌在眼窝内，角膜微露于眼裂，眨眼时由上眼睑完整覆盖不穿模。
        float eyeZ = GlobeZ(eyeX, radius);

        // 虹膜在眼裂内略偏上，左右眼仅保留小幅镜像补偿，避免正视时视线外散。
        float irisScale = 1.05f * Size("irisSize");
        float centerX = side * .015f;
        const float centerY = .070f;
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
                float cornea = z > .62f ? CorneaLift * Pow((z - .62f) / .38f, 1.6f) : 0f;
                float rad = radius * (1f + cornea);
                float irisX = rad / radius * x - centerX;
                float irisY = rad / radius * y - centerY;
                float irisRadius = .3125f * irisScale;
                uint tint = z > 0 && irisX * irisX + irisY * irisY < irisRadius * irisRadius
                    ? 0x34231Bu : 0xF4F1ECu;
                return (new Vector3(eyeX + rad * x, eyeY + rad * y, eyeZ + rad * z), tint);
            });
            if (prev is null) surface.Cap(loop, new(eyeX, eyeY - radius, eyeZ), false, 0xF4F1ECu);
            else surface.Join(prev, loop);
            prev = loop;
        }
        surface.Cap(prev!, new(eyeX, eyeY + radius, eyeZ), true, 0xF4F1ECu);
        var eye = Mount(_head, surface, "eye" + SideKey(side));
        // 使用单眼局部平面投影，左右眼共享同一张正视图；背面只采眼白。
        var positions = eye.Geometry.GetAttribute(BufferGeometry.Position)!;
        var uv = eye.Geometry.GetAttribute(BufferGeometry.Uv)!;
        var data = uv.FloatData;
        for (int i = 0; i < positions.Count; i++)
        {
            Vector3 local = (positions.GetVector3(i) - new Vector3(eyeX, eyeY, eyeZ)) / radius;
            data[2 * i] = local.Z < -.01f ? .01f : Math.Clamp(.5f + (local.X - centerX) / (2 * irisScale), .01f, .99f);
            data[2 * i + 1] = Math.Clamp(.5f + (local.Y - centerY) / (2 * irisScale), .01f, .99f);
        }
        uv.NeedsUpdate();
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
        return p.Z + Profile(p.X, y, out _);
    }

    // 程序化 3D 耳廓网格：单一 C¹ 光滑极参数 phi ∈ (0, PI) 从耳背贴颅 -> 圆润外耳轮卷边 -> 耳甲腔内凹 -> 耳屏微凸 -> 耳垂，
    // 全程无分段阶跃，且绕序严格保证左右耳 100% 法线朝外、有向体积 > 0。
    private void BuildDetailedEar(Object3D parent, int side)
    {
        float scale = _body.Sculpt.EarScale;
        float spread = Size("earSpread");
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
                float outlineY = (.085f * cosU - .013f * lobe + .006f * topArc) * scale;
                float backBulge = .79f + .22f * backArc + .16f * cosU;
                // 耳屏下缘向后收出耳屏间切迹，耳垂在切迹下方回到前侧。
                float notch = Soft((cosU + .46f) / .22f) * MathF.Max(0f, -sinU);
                float outlineZ = (-.052f * sinU * backBulge - .004f * cosU + .005f * lobe - .008f * notch) * scale;

                // 耳廓中心略向后下偏移，与正面耳甲腔自然居中。
                float centerY = -.004f * scale;
                float centerZ = -.005f * scale;
                float localY = centerY + outlineY * radial;
                float localZ = centerZ + outlineZ * radial;

                // 全程 C¹ 连续厚度场：
                // - 基准椭球厚度：back=-0.007 -> rim=+0.008 -> front=+0.023（全程平滑无阶跃）
                // - 外耳轮圆润卷边（phi ≈ 0.59*PI，后上缘饱满、前缘柔和收敛）
                // - 耳甲腔自然内凹（仅在正面中内圈 phi ≈ 0.84*PI，保留足够壁厚防止正背面翻转）
                // - 耳屏微凸（前缘耳道口外侧）
                // - 圆润耳垂（底部肉感饱满并轻贴面颊）
                // 外耳轮上部向耳甲腔内侧回卷，下端逐渐过渡到耳垂。
                float rimBand = Soft((phi / PI - .59f - .018f * cosU) / .098f);
                float conchaBand = Soft((phi / PI - .838f) / .142f);
                float tragusBand = Soft((phi - .76f * PI) / (.17f * PI));
                float lobeBand = Soft((phi - .58f * PI) / (.30f * PI));

                float baseX = (.008f + .015f * half) * scale;
                float helixRim = .020f * rimBand * (.36f + .64f * backArc + .23f * topArc) * (1f - .78f * lobe) * scale;
                float conchaDip = -.016f * conchaBand * (.74f + .26f * backArc) * (1f - .64f * lobe) * scale;
                float tragusBump = .012f * tragusBand * tragusAngular * radial * scale;
                float lobeFull = .013f * lobeBand * lobe * scale;

                // 整体轻度后缘微张、耳垂与前缘柔顺贴颅，保证耳根背面微贴侧颅且正面耳屏/耳甲腔完全外露。
                float contourTilt = (.005f * backArc * radial - .005f * lobe * frontMask - .002f * backMask) * scale;
                // 对耳轮沿耳甲腔后上方弯曲，向耳垂和中心淡出。
                float ridge = Soft((phi / PI - .742f + .018f * cosU) / .049f);
                float antihelix = .010f * ridge * radial * backArc * (1f - lobe) * scale;
                float depthX = baseX + helixRim + antihelix + conchaDip + tragusBump + lobeFull + contourTilt;

                // 前缘贴颅、后缘外张：以前缘（靠近脸）为支点向内收，后缘（靠近后脑）保持张开，
                // 消除“只有中间贴着、前后两端翘起”的跷跷板。
                float frontEdge = 1f - backArc;
                // 前缘先向颅面收拢，耳屏和耳垂保留厚度，后轮与耳根分离。
                float attachment = Soft((localY / scale + .010f) / .070f);
                depthX -= (.007f + .003f * attachment) * frontEdge * frontEdge * radial * scale;
                depthX += .005f * radial * backArc * (1f - lobe) * scale;
                depthX -= .004f * radial * lobe * scale;
                // 耳屏下方朝脸颊延伸，让耳根从侧颅平缓过渡到耳垂。
                float foot = Soft((cosU + .35f) / .48f) * frontEdge * frontEdge * radial;
                localZ += .009f * foot * scale;
                depthX -= .005f * foot * backMask * scale;
                depthX += (.007f + .040f * (spread - 1f)) * backArc * backArc * radial * scale;
                localZ -= .008f * backArc * backArc * radial * scale;

                return new Vector3(side * depthX, localY, localZ);
            });

            // 绕序验证：phi 增方向在外耳轮处沿 +side*X，u 增方向 (0->PI/2) 从 +Y 向 -Z，
            // 当 side > 0 时 (dP/du) x (dP/dphi) 沿径向朝内，故 reverse: side > 0 使外法线 100% 朝外。
            if (vi > 0) surface.Join(rings[vi - 1], rings[vi], reverse: side > 0);
        }

        // 背面贴颅中心封口 (phi=0) 与正面耳甲腔中心封口 (phi=PI)，与相邻环共享边且法线严格朝外。
        surface.Cap(rings[0], new Vector3(side * (-.010f * scale), -.004f * scale, -.005f * scale), top: side > 0);
        surface.Cap(rings[^1], new Vector3(side * (.019f * scale), -.004f * scale, -.005f * scale), top: side < 0);
        Mount(parent, surface, "ear.mesh" + SideKey(side));
    }

    // 耳根稍嵌入侧颅，后缘张角只影响耳廓，不平移附着点。
    private Vector3 Ear(int side) => new(side * .235f * (.36f + .64f * Size("faceWidth")), -.060f, -.020f);

    private float Profile(float x, float y, out float openingY)
    {
        float u = Abs(x);
        // 颧面、鼻根、鼻梁、鼻尖、鼻翼、鼻孔微凹与下巴都是连续同色浮雕，正/侧/3-4 近景均柔和清晰。
        float cheek = .019f * Soft((u - .129f) / .070f) * Soft((y + .082f) / .074f);
        cheek -= .003f * Soft((u - .153f) / .048f) * Soft((y + .165f) / .044f);
        // 鼻梁向鼻尖平顺增宽，鼻翼与鼻孔共用横向尺度，避免两侧形成独立尖峰。
        float bridgeWidth = .030f + .010f * Soft((y + .105f) / .057f);
        float bridge = .035f * Size("noseBridge") * Soft(u / bridgeWidth) * Soft((y + .080f) / .090f);
        // 鼻尖上缘融入鼻背，下缘更快收向鼻底；两侧鼻翼在鼻尖下方独立转折。
        float tipY = y + .129f;
        float tip = .027f * Size("noseTip") * Soft(u / .037f) * Soft(tipY / (tipY > 0f ? .050f : .036f));
        float wingX = u / Size("noseWing");
        float wing = .012f * Soft((wingX - .037f) / .024f) * Soft((y + .140f) / .025f);
        float column = .007f * Soft(u / .010f) * Soft((y + .153f) / .014f);
        float alarRim = .0006f * Soft((wingX - .034f) / .009f) * Soft((y + .147f) / .008f);
        wing += .006f * Soft((wingX - .042f) / .013f) * Soft((y + .144f) / .017f);
        wing -= .0035f * Soft((wingX - .058f) / .009f) * Soft((y + .139f) / .022f);

        // 孔口外端微降。上缘向前、下缘向内缓收，避免原椭圆凹坑下缘形成朝光的小平面。
        // 沿弧线压近相邻纬环，不增加顶点；纵向位移幅度小于过渡宽度，保持环序。
        float q = (wingX - .023f) / .0115f;
        float arc = y + .153f + .005f * q * q + .0026f * q;
        float opening = Soft(q * q) * Soft((y + .154f) / .014f);
        openingY = -.0036f * opening * Tanh(arc / .005f);
        float nostril = opening * (.006f * Tanh(arc / .0045f) - .0018f);
        float philtralColumn = .0025f * Soft(u / .013f) * Soft((y + .190f) / .024f);
        float philtrum = -.004f * Soft(u / .013f) * Soft((y + .184f) / .020f);
        float chin = .013f * Soft(u / .070f) * Soft((y + .313f) / .032f);
        return cheek + (bridge + tip + column + wing + alarRim + nostril + philtralColumn) * Size("noseHeight")
            + philtrum + chin;
    }

    private readonly record struct Relief(int Index, Vector3 Point);
    private readonly record struct Expression(float Blink, float Brow, float Smile, float Jaw, float Width, float Press)
    {
        // 眨眼优先：闭合时两条边仍在同一处相遇，睫毛使用相同位移。
        public float UpperDrop => .023f * Blink + .0017f * Smile * (1f - Blink);
        public float LowerRise => .006f * Blink + .003f * Smile * (1f - Blink);

        // 唇色与几何共用局部坐标。两端斜率归零，嘴角之外不再随横向距离继续上扬。
        public Vector2 LipCoordinates(Vector3 point)
        {
            float u = point.X / Width;
            float t = Min(1f, Abs(u));
            float lift = .017f * Smile * t * t * (3f - 2f * t);
            return new(u, (point.Y + .225f - lift) / (1f - .075f * Smile));
        }
    }

    // 只复制妆区内的脸部三角形。顶点跟随表情，透明边缘使用钳制采样。
    private List<Action<Expression>> BuildFaceLayers(BufferGeometry face, List<Relief> relief, float spacing, float size)
    {
        var updates = new List<Action<Expression>>();
        var source = face.GetAttribute(BufferGeometry.Position)!;
        var triangles = (uint[])face.Index!;
        Add(MaterialRole.Skin, "blush", p => p.Y is > -.207f and < -.025f && Abs(p.X) is > .132f and < .205f,
            (p, e) => new(Math.Clamp(.5f + (Abs(p.X) - .135f) / .158f, 0f, 1f),
                Math.Clamp(.5f + (p.Y + .108f) / .134f, 0f, 1f)));
        Add(MaterialRole.Brow, null, p => p.Y is > -.018f and < .135f,
            (p, e) => new(.5f + (Abs(p.X) - spacing) / (.172f * size), .5f + (p.Y - .034f - e.Brow * .024f) / .133f));
        Add(MaterialRole.Brow, "lash", p => p.Y is > -.09f and < .064f,
            (p, e) =>
            {
                float u = (Abs(p.X) - spacing) / size;
                float weight = Max(0, 1 - u * u / (.046f * .046f));
                float y = p.Y + .024f - u * .074f;
                // 按当前眼裂中线分配上下睫毛，并补偿贴图中睫毛根部与眼缘之间的留白。
                float middle = (.0035f + .5f * (e.LowerRise - e.UpperDrop)) * weight;
                float upperWeight = Math.Clamp(.5f + (y - middle) / .009f, 0, 1);
                float shift = weight * float.Lerp(-e.LowerRise - .002f, e.UpperDrop + .0026f, upperWeight);
                return new(.5f + u / .144f, .5f + (p.Y + .024f + shift) / .15f);
            });
        Add(MaterialRole.Lip, null, p => p.Y is > -.31f and < -.15f && Abs(p.X) < .17f,
            (p, e) =>
            {
                var lip = e.LipCoordinates(p);
                return new(.5f + .395f * lip.X, .5f + lip.Y / (.167f + .08f * e.Jaw));
            });
        return updates;

        void Add(MaterialRole role, string? variant, Func<Vector3, bool> include, Func<Vector3, Expression, Vector2> map)
        {
            if (_materialsCatalog.TryGet(role, variant) is null) return;
            var ids = new Dictionary<int, int>();
            var selected = new List<Relief>();
            foreach (var point in relief)
            {
                if (!include(point.Point)) continue;
                ids.Add(point.Index, selected.Count);
                selected.Add(point);
            }
            var indices = new List<uint>();
            for (int i = 0; i < triangles.Length; i += 3)
            {
                if (!ids.TryGetValue((int)triangles[i], out int a) ||
                    !ids.TryGetValue((int)triangles[i + 1], out int b) ||
                    !ids.TryGetValue((int)triangles[i + 2], out int c)) continue;
                indices.Add((uint)a);
                indices.Add((uint)b);
                indices.Add((uint)c);
            }
            if (indices.Count == 0) return;
            var layer = new BufferGeometry();
            var pos = VertexAttribute.Float(new float[selected.Count * 3], 3);
            var uv = VertexAttribute.Float(new float[selected.Count * 2], 2);
            pos.Dynamic = uv.Dynamic = true;
            layer.SetAttribute(BufferGeometry.Position, pos);
            layer.SetAttribute(BufferGeometry.Uv, uv);
            layer.SetIndex(indices.ToArray());
            void Sync(Expression e)
            {
                var xyz = MemoryMarshal.Cast<float, Vector3>(pos.FloatData.AsSpan());
                var coords = MemoryMarshal.Cast<float, Vector2>(uv.FloatData.AsSpan());
                for (int i = 0; i < selected.Count; i++)
                {
                    var point = selected[i];
                    xyz[i] = source.GetVector3(point.Index) + Vector3.UnitZ * .00065f;
                    coords[i] = Vector2.Clamp(map(point.Point, e), Vector2.Zero, Vector2.One);
                }
                pos.NeedsUpdate();
                uv.NeedsUpdate();
                layer.InvalidateBounds();
            }
            Sync(new(0, 0, 0, 0, .079f * Size("mouthWidth"), 0));
            layer.ComputeVertexNormals();
            var normals = new FigureNormals(layer);
            updates.Add(e => { Sync(e); normals.Update(MemoryMarshal.Cast<float, Vector3>(pos.FloatData.AsSpan())); });
            _owned.Add(layer, null);
            float opacity = role switch
            {
                MaterialRole.Lip => .72f,
                MaterialRole.Brow when variant == "lash" => .80f,
                MaterialRole.Skin when variant == "blush" => .18f,
                _ => .90f
            };
            var paint = _materialsCatalog.CreateTranslucent(role, ColorF.White, opacity, variant);
            _head.Add(new Mesh(layer, paint) { Name = "makeup." + MaterialCatalog.ResolveTextureId(role, variant) });
        }
    }

    private void AnimateFace(BufferGeometry geometry, List<Relief> relief)
    {
        float spacing = .101f * Size("eyeSpacing"), eyeSize = Size("eyeSize");
        float eyeDepth = _body.Sculpt.EyeDepth;
        bool detailedEyes = _body.Sculpt.DetailedEyes;
        var positions = geometry.GetAttribute(BufferGeometry.Position)!;
        positions.Dynamic = true;
        var normals = new FigureNormals(geometry);
        float radius = GlobeRadius(eyeSize);
        float centerZ = detailedEyes ? GlobeZ(spacing, radius) : 0;
        float wingCenter = .036f * Size("noseWing");
        var updateLayers = BuildFaceLayers(geometry, relief, spacing, eyeSize);
        Expression? last = null;
        _pose.Add(p =>
        {
            float smile = p.Weight("smile"), press = p.Weight("press");
            float width = Size("mouthWidth") * (.079f + smile * .009f + p.Weight("spread") * .018f - p.Weight("round") * .032f);
            var current = new Expression(p.Weight("blink"), p.Weight("brow"), smile, p.Weight("jaw") * (1 - press), width, press);
            if (current == last) return;
            last = current;
            var points = MemoryMarshal.Cast<float, Vector3>(positions.FloatData.AsSpan());
            foreach (var (index, point) in relief)
            {
                float offset = point.Y > -.12f
                    ? Eye(point, current, spacing, eyeSize, eyeDepth, detailedEyes, radius, centerZ)
                    : Mouth(point, current);
                // 从静止位置计算，笑时轻抬鼻翼和颧面；鼻梁、鼻尖中线保持稳定。
                float x = Abs(point.X);
                float wing = Soft((x - wingCenter) / .016f) * Soft((point.Y + .142f) / .020f);
                float cheek = Soft((x - .118f) / .052f) * Soft((point.Y + .109f) / .041f);
                float lift = smile * (.002f * wing + .004f * cheek);
                points[index] = point + new Vector3(MathF.Sign(point.X) * .0025f * smile * wing,
                    lift, offset + smile * (.004f * cheek - .001f * wing));
            }
            positions.NeedsUpdate();
            normals.Update(points);
            foreach (var update in updateLayers) update(current);
            geometry.InvalidateBounds();
        });
    }

    private static float Eye(Vector3 p, Expression expression, float spacing, float eyeSize, float eyeDepth, bool detailedEyes, float radius, float centerZ)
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

        float dx = u * eyeSize, dy = p.Y + .024f;
        float outer = radius * (1 + CorneaLift);
        float square = outer * outer - dx * dx - dy * dy;
        float skin = brow + orbit * .68f;
        if (square <= 0) return skin;

        // 在眼裂以内露出角膜，在眼裂以外为三角形插值留出眼睑厚度。
        float arcWeight = Max(0, 1 - u * u / (.046f * .046f));
        float upper = (.018f - expression.UpperDrop) * arcWeight;
        float lower = (-.011f + expression.LowerRise) * arcWeight;
        float distance = Min(upper - y, y - lower);
        // 加宽眼裂边缘的过渡带，减轻相邻三角形插值造成的眼白锯齿。
        float cover = Math.Clamp(.5f - distance / .015f, 0, 1);
        cover = cover * cover * (3 - 2 * cover);
        float sphere = centerZ + Sqrt(square) - p.Z;
        float lidSurface = sphere + .004f + .0015f * Soft(distance / .006f);
        float closed = Max(skin, lidSurface);
        float inset = .004f + .0005f * open;
        return closed + (sphere - inset - closed) * (1 - cover);
    }

    private static float Mouth(Vector3 p, Expression expression)
    {
        var lip = expression.LipCoordinates(p);
        float u = Abs(lip.X);
        float y = lip.Y;
        float open = .024f * expression.Jaw * Max(0, 1 - u * u);
        // 柔和的上下唇峰（M 形上唇弓 + 丰润下唇）与清晰唇缝。
        float cupidBow = .004f * Soft((Abs(u) - .26f) / .20f) - .0032f * Soft(u / .16f);
        float upperLip = .013f * Soft((y - .010f - cupidBow) / .0095f);
        float lowerLip = .015f * Soft((y + .014f + open) / .012f);
        float crease = .0095f * Soft((y + open * .5f) / (.007f + open * .52f));
        float corner = .0012f * expression.Smile * Soft((u - 1.04f) / .17f) * Soft(y / .014f);
        return ((upperLip + lowerLip) * (1 - .6f * expression.Press) - crease) * Soft(u * u) - corner;
    }
}

using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private const int TrunkSides = 96, ArmSides = 48;
    private const uint Plain = uint.MaxValue;
    private const int SocketHalf = ArmSides / 8;
    private const int ChestOpening = 9, ChestCapeHem = 6;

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
        float smooth = _body.Sculpt.HipSmoothness;
        float glute = _body.Sculpt.GluteFullness;
        // smooth 控制腰→胯→大腿外侧过渡柔顺度；glute 控制臀部后方饱满度与柔顺收口。
        float hipEase = 1f - .03f * Math.Clamp(smooth - 1f, -.5f, 1f);
        float zBack = -.026f - .005f * Math.Clamp(glute, 0f, 2f);
        // 臀峰与腰下锚点之间均匀布环。窄腰、长骨盆也不留下跨越数个正常环距的直边。
        float peak = _rig.Hip + Min(.022f, _rig.HipToWaist * .1f);
        float waistSpan = Min(.13f, (y - peak) * .5f);
        float step = (y - waistSpan - peak) / 7f;
        Section Rise(int row, float taper, float depth, float center) =>
            new(peak + step * row, float.Lerp(h, w, taper), depth * float.Lerp(hip, waist, taper), center);
        return
        [
            new(_rig.Hip - .055f, h * (.994f * hipEase), .342f * hip, zBack - .005f),
            new(_rig.Hip - .016f, h * (.998f * hipEase), .348f * hip, zBack - .006f),
            new(peak, h * hipEase, .350f * hip, zBack - .006f),
            Rise(1, .033f, .349f, zBack - .004f),
            Rise(2, .112f, .343f, zBack + .001f),
            Rise(3, .223f, .334f, zBack + .011f),
            Rise(4, .354f, .322f, -.009f),
            Rise(5, .505f, .308f, .003f),
            Rise(6, .650f, .296f, .013f),
            new(y - waistSpan, float.Lerp(h, w, .77f), .287f * float.Lerp(hip, waist, .76f), .018f),
            new(y - waistSpan * (9f / 13f), float.Lerp(h, w, .88f), .279f * float.Lerp(hip, waist, .88f), .019f),
            new(y - waistSpan * (4.5f / 13f), float.Lerp(h, w, .965f), .272f * float.Lerp(hip, waist, .95f), .016f),
            new(y, w, .268f * waist, .010f)
        ];
    }

    private Section[] ChestSections()
    {
        float w = _rig.WaistWidth;
        float s = _rig.Shoulder, h = _rig.Torso, y = _rig.Waist;
        float socket = s - .105f;
        // 胸廓侧缘受肩孔包络柔和限幅（不超过 socket + 0.010），避免增大 chestWidth 或默认比例时在腋下外侧鼓包。
        float cSoftBase = socket - .008f;
        float c = _rig.Chest <= cSoftBase
            ? _rig.Chest
            : cSoftBase + .018f * Tanh((_rig.Chest - cSoftBase) / .10f);
        float upperRib = Min(c, socket + .006f);
        float waist = Size("waistDepth"), chest = Size("chestDepth");
        float round = _body.Sculpt.ShoulderRoundness;
        // 胸廓基准深度收顺，双侧立体胸型由 TrunkRing 中的对称双峰高斯塑形叠加，避免横贯整圈的“平板单峰”。
        float chestBase = .326f;
        float topSlope = .018f * Math.Clamp(round, 0f, 2f);
        return
        [
            new(y, w, .268f * waist, .010f),
            new(y + h * .045f, float.Lerp(w, c, .04f), .267f * float.Lerp(waist, chest, .04f), .003f),
            new(y + h * .095f, float.Lerp(w, c, .11f), .269f * float.Lerp(waist, chest, .11f), -.005f),
            new(y + h * .155f, float.Lerp(w, c, .23f), .275f * float.Lerp(waist, chest, .23f), -.013f),
            new(y + h * .30f, float.Lerp(w, c, .56f), .296f * float.Lerp(waist, chest, .56f), -.022f),
            new(y + h * .43f, float.Lerp(w, upperRib, .84f), .316f * float.Lerp(waist, chest, .84f), -.016f),
            new(y + h * .54f, upperRib, chestBase * chest, -.004f),
            new(y + h * .58f, float.Lerp(upperRib, socket - .006f, .45f), (chestBase - .003f) * chest, -.003f),
            new(y + h * .61f, float.Lerp(upperRib, socket - .009f, .78f), (chestBase - .008f) * chest, -.004f),
            // 肩孔段 [ChestOpening .. ChestOpening + SocketHalf * 2] = [9 .. 21]（共 13 环）
            new(y + h - .302f, socket - .010f, .310f * float.Lerp(chest, 1, .50f), -.006f),
            new(y + h - .267f, socket - .008f, .301f * float.Lerp(chest, 1, .72f), -.012f),
            new(y + h - .233f, socket - .004f, .293f * float.Lerp(chest, 1, .88f), -.017f),
            new(y + h - .20f, socket - .001f, .285f, -.021f),
            new(y + h - .167f, socket - .001f, .278f, -.024f),
            new(y + h - .133f, socket - .001f, .272f, -.027f),
            new(y + h - .10f, socket, .265f, -.029f),
            new(y + h - .067f, socket + .001f, .258f, -.031f),
            new(y + h - .033f, socket + .001f - topSlope * .15f, .249f, -.033f),
            new(y + h - .004f, socket - .003f - topSlope * .40f, .239f, -.035f),
            new(y + h + .020f, socket - .014f - topSlope * .70f, .227f, -.036f),
            new(y + h + .044f, socket - .030f - topSlope * .95f, .213f, -.036f),
            new(y + h + .068f, socket - .052f - topSlope * 1.15f, .199f, -.035f),
            // 锁骨与斜方肌自然溜肩收束段（消除肩峰平直切角）
            new(y + h + .098f, float.Lerp(socket - .052f - topSlope * 1.15f, .252f, .48f), .184f, -.032f),
            new(y + h + .129f, .254f, .171f, -.027f),
            new(y + h + .163f, .204f, .158f, -.021f),
            new(y + h + .197f, .166f, .149f, -.015f)
        ];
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

    private static float SmoothWeight(float value)
    {
        float t = Math.Clamp(value, 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    // 躯干连续塑形（对称双峰自然胸型 + 胸骨微凹 + 圆润臀弧 + 柔顺斜方肌溜肩），作用于人体及贴身衣物同相位，杜绝穿模。
    private Vector3 SculptTrunkPoint(Vector3 point, float y, float angle, float ease)
    {
        var sculpt = _body.Sculpt;
        float cosA = Cos(angle), sinA = Sin(angle);
        float absSin = Abs(sinA);
        // 衣物层略柔化凹槽避免布料紧贴沟壑，外扩正隆起保留一致防止穿模。
        float garmentSoft = ease > 0 ? Math.Clamp(1f - ease * 8f, .45f, 1f) : 1f;

        // 1. 胸部双峰圆润塑形 + 中央胸骨微凹（仅前胸 cosA > 0，由 bustSize * BustFullness 驱动，不拉宽肋骨两侧）。
        float bustScale = Size("bustSize") * sculpt.BustFullness;
        float bustCenterY = _rig.Waist + _rig.Torso * (.495f + .08f * sculpt.BustHeight);
        float bustDy = (y - bustCenterY) / (_rig.Torso * .182f);
        if (cosA > 0f && Abs(bustDy) < 2.8f && bustScale > 0f)
        {
            float peakSin = Math.Clamp(.36f * (.78f + .22f * sculpt.BustSeparation), .22f, .54f);
            // 只在前胸中段修形，腰封、肩孔和腋下边界沿用原来的轮廓。
            float lower = SmoothWeight((y - _rig.Waist - .06f) / .20f);
            float upper = SmoothWeight((_rig.Waist + _rig.Torso - .302f - y) / .16f);
            float blend = lower * upper * SmoothWeight((.82f - absSin) / .24f);
            // 左右镜像的 |sin| 在胸骨处有尖点。三次补偿让中心零斜率，在带宽边界回到原值、原斜率。
            const float radius = .21f;
            float tCenter = Max(0, 1 - absSin / radius);
            float smoothSin = absSin + blend * (radius / 3) * tCenter * tCenter * tCenter;
            float lateral = (smoothSin - peakSin) / float.Lerp(.322f, .334f, blend);
            float vertical = bustDy < 0f ? bustDy * float.Lerp(1.12f, 1.06f, blend) : bustDy * .76f;
            float r2 = lateral * lateral + vertical * vertical;
            // 广义圆顶函数：在峰顶附近平坦圆润（告别尖锥），向四周光滑衰减至 0。
            float dome = Exp(-r2 * (.90f + .10f * r2));
            // 仅作用于前胸（cosA 衰减限制在正面弧段，避免拉宽胸廓两侧）。
            float frontFocus = Pow(cosA, .85f);
            float mound = dome * frontFocus;

            // 只在同一局部窗口补偿圆滑过渡损失的截面深度，不调整角色的体型倍率。
            float fullness = float.Lerp(.077f, .081f, blend) * bustScale;
            point.Z += fullness * mound;
            // 轻微自然下缘承托垂感（仅在胸体中下段，让侧面轮廓呈自然水滴圆弧而非上翘锥体）。
            float droop = Exp(-lateral * lateral - Pow((bustDy + .32f) / .85f, 2)) * frontFocus;
            point.Y -= .016f * bustScale * droop;

            // 中央胸骨微凹（仅在两峰之间且仅在裸体/薄衣显现），柔和勾勒双峰分界。
            float sternum = Exp(-Pow(sinA / .14f, 2) - Pow(bustDy / .95f, 2)) * cosA;
            point.Z -= .009f * Math.Clamp(bustScale, 0f, 1.8f) * sternum * garmentSoft;
        }

        // 2. 臀部圆润双侧饱满弧 + 脊柱后正中微凹（仅后侧 cosA < 0，位于骨盆段），下缘自然延续至骨盆底，消除臀下横向截断凹痕。
        float gluteCenterY = _rig.Hip + .035f;
        float gluteDy = (y - gluteCenterY) / .22f;
        if (cosA < 0f && Abs(gluteDy) < 2.6f)
        {
            float back = -cosA;
            float gluteFull = sculpt.GluteFullness;
            point.Z -= .007f * Soft((y - _rig.Hip + .020f) / .14f) * back * back;
            float hipDepth = Size("hipDepth");
            // 臀下缘（y < gluteCenterY）保持柔和圆弧衰减，避免在骨盆底环（atHip）处急剧内凹。
            float vTerm = gluteDy < 0f ? gluteDy * 1.08f : gluteDy * .95f;
            float cheek = Exp(-Pow((absSin - .36f) / .34f, 2) - vTerm * vTerm) * Pow(back, .7f);
            point.Z -= .032f * gluteFull * hipDepth * cheek;
            // 将后侧弧顶分布在两侧，不在中线叠加。臀下向共用桥和腰线平滑淡出。
            float haunch = Soft((absSin - .43f) / .24f) * Soft((y - gluteCenterY) / .15f)
                * SmoothWeight((_rig.Waist - y) / .14f);
            point.Z -= .008f * gluteFull * hipDepth * haunch * back * SmoothWeight(absSin / .28f);
            // 后正中微微柔凹，避免侧面臀尖成单点棱。
            float cleft = Exp(-Pow(sinA / .13f, 2) - Pow(vTerm / 1.05f, 2)) * back;
            point.Z += .010f * Math.Clamp(gluteFull, 0f, 1.8f) * cleft * garmentSoft;
        }

        // 3. 骨盆外侧柔顺收弧（HipSmoothness）：削弱腰下骤鼓的“葫芦包”，让腰→胯→大腿外侧成流畅 S 线。
        float hipBandY = (y - (_rig.Hip + .03f)) / .20f;
        if (Abs(hipBandY) < 2.2f)
        {
            float smoothFactor = Math.Clamp(sculpt.HipSmoothness, 0f, 2f);
            float sidePinch = Exp(-hipBandY * hipBandY) * Pow(absSin, 3f);
            point.X -= Sign(sinA) * .014f * smoothFactor * sidePinch;
        }

        // 胸廓的厚度和肩胛弧独立于局部隆起；躯干长度变化时保持相对位置。
        if (y > _rig.Waist)
        {
            float t = (point.Y - _rig.Waist) / _rig.Torso;
            float back = Max(0f, -cosA), front = Max(0f, cosA);
            point.Z += .014f * cosA * Soft((t - .49f) / .272f) - .012f * back * back * Soft((t - .81f) / .21f);
            point.Z += .010f * front * Soft((absSin - .50f) / .28f) * Soft((t - .48f) / .202f);
            point.Z += .010f * cosA * Soft((t - .895f) / .158f) * Soft((absSin - .63f) / .31f);
        }

        // 4. 锁骨与斜方肌自然溜肩圆弧（ShoulderRoundness）：消除肩峰平直折角与腋下前后竖向硬棱。
        float shoulderY = _rig.Waist + _rig.Torso;
        if (y > shoulderY - .38f && y < shoulderY + .24f)
        {
            float round = Math.Clamp(sculpt.ShoulderRoundness, 0f, 2f);
            // 肩顶外侧与斜方肌柔和下倾，让锁骨至肩峰呈流畅圆润下垂坡度。
            float outerTrap = Exp(-Pow((y - (shoulderY + .060f)) / .095f, 2)) * Pow(absSin, 1.55f);
            point.Y -= .028f * round * outerTrap;
            float shoulderOffset = y - shoulderY;
            point.Y -= .034f * Soft((shoulderOffset - .128f) / .077f) * Pow(absSin, 1.4f);
            point.Z += .009f * cosA * Soft((absSin - .56f) / .23f) * Soft((shoulderOffset + .03f) / .12f);
            if (ease > 0f)
            {
                // 肩孔转向袖山时改沿前后方向补足衣料厚度；不隐藏皮肤或改变共享边。
                float edge = Soft((absSin - .91f) / .14f) * Soft((shoulderOffset + .09f) / .25f);
                point.Z += 1.25f * ease * Math.Clamp(cosA / .32f, -1f, 1f) * edge;
                point.Y += .83f * ease * absSin * absSin * absSin * Soft((shoulderOffset - .04f) / .094f);
            }
            // 肩孔前后边缘（|sinA|≈0.70..0.95）沿 Y 柔化 Z/X 过渡差值，显著弱化腋下与胸大肌/背阔肌交界的竖向棱线。
            float axillaY = Exp(-Pow((y - (shoulderY - .175f)) / .145f, 2));
            float frontFold = Exp(-Pow((absSin - .76f) / .20f, 2)) * Pow(Max(0f, cosA), .75f);
            float backFold = Exp(-Pow((absSin - .78f) / .20f, 2)) * Pow(Max(0f, -cosA), .75f);
            point.Z -= .015f * round * axillaY * frontFold * garmentSoft;
            point.Z += .011f * round * axillaY * backFold * garmentSoft;
            point.X -= Sign(sinA) * .006f * round * axillaY * (frontFold + backFold) * garmentSoft;
        }

        return point;
    }

    private int[] TrunkRing(FigureSurface surface, Section row, uint tint, float ease, bool opening = false)
    {
        int start = surface.Count;
        int[] indices = new int[TrunkSides];
        for (int i = 0; i < indices.Length; i++)
        {
            int distance = Math.Abs(i % (TrunkSides / 2) - TrunkSides / 4);
            float angle = Tau * i / TrunkSides;
            var point = SculptTrunkPoint(row.At(angle, ease), row.Y, angle, ease);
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
        const int opening = ChestOpening, end = opening + SocketHalf * 2;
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
        // 只修整胸廓完整环，保留领口、腋孔及腰封边界。
        const int firstRib = 2;
        if (hem == 0)
        {
            surface.FairRings(rows[firstRib][0], TrunkSides, opening - firstRib + 1, .28f, depthOnly: true, passes: 2);
            // 末次只修整前胸纵向折线，权重在腋前淡出，不改变背部、肩孔与腰封。
            for (int i = -14; i <= 14; i++)
            {
                int column = (i + TrunkSides) % TrunkSides;
                float weight = SmoothWeight((15 - Math.Abs(i)) / 6f);
                surface.FairColumn(rows[firstRib][column], TrunkSides, opening - firstRib + 1, .22f * weight, depthOnly: true);
            }
        }
        foreach (int side in Sides) UpperArm(surface, side, rows, tint, ease);
        if (tint != Plain) return;

        int[] neck = rows[^1];
        float shoulderY = _rig.Waist + _rig.Torso;
        foreach (var row in new Section[]
        {
            new(shoulderY + .234f, _rig.NeckBaseUnits, .143f, -.012f),
            new(shoulderY + _rig.Neck * .5f + .09f, .145f, .147f, -.01f),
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

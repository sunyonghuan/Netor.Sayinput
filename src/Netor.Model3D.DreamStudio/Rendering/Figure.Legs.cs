using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private const int LegSides = 72;

    // 盆底内弧由双腿共用。一圈 TrunkSides/2 条外弧边 + (LegSides - TrunkSides/2) 条内弧边，各自收至大腿截面。
    private int[] Bridge(FigureSurface surface, int[] hip, uint tint, float ease)
    {
        const int count = LegSides - TrunkSides / 2;
        int[] bridge = new int[count + 1];
        bridge[0] = hip[TrunkSides / 2];
        bridge[count] = hip[0];
        float hipDepth = Size("hipDepth");
        float glute = Math.Clamp(_body.Sculpt.GluteFullness, 0f, 2f);
        // 与 HipSections()[0]（zBack - .005, depth = .342 * hipDepth）严格对齐，确保胯底中线与 atHip[0]/[TrunkSides/2] 无折角衔接。
        float zBack = -.031f - .005f * glute;
        float depth = .342f * hipDepth + ease;
        for (int i = 1; i < count; i++)
        {
            float a = PI * i / count;
            bridge[i] = surface.Point(new(0, _rig.Hip - .055f - (.175f + ease) * Sin(a),
                zBack - depth * Cos(a)), tint);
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
        float smooth = Math.Clamp(_body.Sculpt.HipSmoothness, 0f, 2f);
        float glute = Math.Clamp(_body.Sculpt.GluteFullness, 0f, 2f);
        float hipDepth = Size("hipDepth");
        // 与 HipSections()[0] 的外侧极值及臀下后弧对齐，使大腿上段单调柔和收束，避免在 atHip 下方顶出外棱或后方尖角。
        float hipEase = 1f - .03f * Math.Clamp(smooth - 1f, -.5f, 1f);
        float hipBottomOuter = _rig.HipWidth * (.994f * hipEase) - .0117f * smooth;
        float leg0Outer = float.Lerp(x + (x - .014f), hipBottomOuter - .005f, .70f);
        float leg0Inner = .010f;
        float leg0X = (leg0Outer + leg0Inner) * .5f;
        float leg0W = Max(.16f, (leg0Outer - leg0Inner) * .5f);
        float leg1Outer = float.Lerp(x + (x - .016f), hipBottomOuter - .014f, .50f);
        float leg1Inner = .018f;
        float leg1X = (leg1Outer + leg1Inner) * .5f;
        float leg1W = Max(.155f, (leg1Outer - leg1Inner) * .5f);
        float topDepth = (.306f + .008f * glute) * float.Lerp(1f, hipDepth, .72f);
        float topZ = -.026f - .007f * glute;
        float secondDepth = (.292f + .005f * glute) * float.Lerp(1f, hipDepth, .42f);
        float secondZ = -.012f - .004f * glute;
        var rows = new Section[]
        {
            new(_rig.Hip - .168f, leg0W, topDepth, topZ, leg0X),
            new(_rig.Hip - .285f, leg1W, secondDepth, secondZ, leg1X),
            new(knee + h * .68f, x - .024f, .278f, -.002f, x),
            new(knee + h * .55f, .238f, .258f, .021f, float.Lerp(x, kneeX, .25f)),
            new(knee + h * .41f, .212f, .234f, .036f, float.Lerp(x, kneeX, .55f)),
            new(knee + h * .27f, .182f, .202f, .047f, float.Lerp(x, kneeX, .82f)),
            new(knee + h * .20f, .169f, .186f, .052f, float.Lerp(x, kneeX, .93f)),
            new(knee + h * .15f, .161f, .174f, .055f, kneeX),
            new(knee + h * .115f, .159f, .165f, .055f, kneeX - .003f),
            new(knee + h * .086f, .158f, .159f, .054f, kneeX - .005f),
            new(knee + .041f, .161f, .156f, .047f, kneeX - .004f),
            new(knee + .02f, .159f, .156f, .043f, kneeX - .002f),
            new(knee, .157f, .157f, .039f, kneeX)
        };
        // 侧面轮廓从臀下逐渐过渡到腿后，不在第二环突然撤掉后侧厚度。
        ReadOnlySpan<float> posteriorBlend = [.018f, .00954f, .02988f, .036f, .02088f, .00504f];
        // 浅骨盆保留原余量，避免把腿根推到臀底之后。
        float rearScale = widthScale * SmoothWeight((hipDepth - .80f) / .20f);
        // 以髋外缘为锚点，把收束分散到腿根以下几环，避开内弧与膝盖。
        ReadOnlySpan<float> taper = [0f, .18f, .67f, 1f, .85f, .49f, .16f];
        int thighStart = surface.Count;
        for (int j = 0; j < rows.Length; j++)
        {
            float t = (rows[j].Y - knee) / h;
            var row = rows[j].Widen(widthScale, Math.Clamp(Min(t, 1 - t) * 3, 0, 1));
            // 沿骨长的权重只需每环计算一次，内侧衣料余量在上段逐环释放。
            float lateralBulge = .0055f * Soft((t - .61f) / .23f);
            if (j < taper.Length) lateralBulge -= .042f * widthScale * taper[j];
            float medialBulge = .007f * (Soft((t - .22f) / .10f) + Soft((t - .66f) / .20f));
            float quadriceps = .013f * (Soft((t - .48f) / .24f) + Soft((t - .68f) / .16f));
            float posterior = (j switch { 0 => .029f, 1 => .019f, _ => 0f }) * hipDepth;
            if (j < posteriorBlend.Length) posterior += posteriorBlend[j] * rearScale;
            float relief = j switch { < 3 => 1f, 3 => .64f, 4 => .33f, _ => 0f };
            // 后弧转入共用桥前，两个截面的列距差最大；仅在这里补偿深度，不挤占腿间距。
            float fold = rearScale * (j switch { 0 => .022f, 1 => .01056f, 2 => .00264f, _ => 0f });
            float patella = Kneecap(row.Y - knee);
            var loop = surface.Loop(LegSides, a =>
            {
                float angle = a - PI / 6;
                var p = row.At(angle, ease);
                float lateral = Sin(angle), forward = Cos(angle);
                float outer = Max(0, lateral), inner = Max(0, -lateral);
                float front = Max(0, forward), back = Max(0, -forward);
                p.X += outer * outer * lateralBulge - inner * inner * medialBulge;
                p.Z += front * front * (quadriceps + patella * front * front) - back * back * posterior;
                if (fold > 0 && back > 0 && inner > 0)
                    p.Z -= fold * Soft((inner - .57f) / .25f) * SmoothWeight(back / .65f) * SmoothWeight(inner / .22f);
                p.X = Max(.004f, p.X + ease * inner * relief);
                if (j == 0) p.Y -= (.085f + ease) * Pow(inner, 4);
                if (j == 1) p.Y -= ease * inner;
                p.X *= side;
                return p;
            }, tint);
            surface.Join(loop, above, side < 0);
            above = loop;
        }
        LowerLeg(surface, side, above, tint, ease, thighStart: thighStart);
        FairHipJoin(surface, hip, thighStart, side);
    }

    // 两套截面每侧分别有 48 与 72 个点。只沿外弧的同号列跨环修形，盆底共用桥和腿内侧固定。
    private static void FairHipJoin(FigureSurface surface, int[] hip, int thighStart, int side)
    {
        const int half = TrunkSides / 2;
        ReadOnlySpan<float> weights = [.10f, .35f, .75f, 1f, .90f, .50f, .18f];
        const int start = TrunkSides / 4 - 4;
        Span<FigureSurface.Stencil> patch = stackalloc FigureSurface.Stencil[(half - start) * weights.Length];
        int index = 0;
        // Pelvis 的躯干各环连续存放；列号始终从前向后，左右共用同一衰减函数。
        int Point(int row, int column) => row <= 0
            ? hip[(TrunkSides + column * side) % TrunkSides] - row * TrunkSides
            : thighStart + (row - 1) * LegSides + column;

        for (int column = start; column < half; column++)
        {
            float fade = SmoothWeight((column - start + 1) / 8f) * SmoothWeight((half - column) / 5f);
            for (int row = -3; row <= 3; row++)
            {
                patch[index++] = new(Point(row, column), weights[row + 3] * fade,
                    Point(row - 1, column), Point(row + 1, column), Point(row, column - 1), Point(row, column + 1));
            }
        }
        surface.Relax(patch, .52f, .009f, 5);
    }

    private const int CalfStockingStart = 1, CalfBootStart = 6, CalfShortSockStart = 9, CalfShoeStart = 13;

    private Section[] CalfSections()
    {
        float x = _rig.LegX, k = Abs(_rig.KneePoint(1).X), y = _rig.AnkleHeight, h = _rig.Calf;
        return
        [
            new(y + h * .975f, .154f, .152f, .031f, k),
            new(y + h * .95f, .15f, .148f, .023f, k),
            new(y + h * .885f, .148f, .147f, .012f, k + .002f),
            new(y + h * .81f, .162f, .165f, -.008f, k + .008f),
            new(y + h * .71f, .181f, .191f, -.037f, k + .016f),
            new(y + h * .62f, .183f, .196f, -.05f, x - .013f),
            new(y + h * .52f, .17f, .18f, -.052f, x - .004f),
            new(y + h * .43f, .148f, .158f, -.047f, x + .001f),
            new(y + h * .30f, .119f, .131f, -.033f, x + .003f),
            new(y + h * .18f, .1f, .118f, -.024f, x + .002f),
            new(y + h * .13f, .095f, .115f, -.018f, x + .001f),
            new(y + h * .09f, .092f, .113f, -.013f, x),
            new(y + h * .042f, .097f, .12f, -.007f, x),
            new(y, .105f, .132f, .002f, x)
        ];
    }

    private static float Kneecap(float dy) => .012f * Soft((dy - .012f) / .105f);

    private void LowerLeg(FigureSurface surface, int side, int[]? above, uint tint, float ease, int start = 0,
        int thighStart = -1)
    {
        var rows = CalfSections();
        float widthScale = Size("calfWidth");
        for (int i = start; i < rows.Length; i++)
        {
            float t = (rows[i].Y - _rig.AnkleHeight) / _rig.Calf;
            var row = rows[i].Widen(widthScale, Math.Clamp(Min(t, 1 - t) * 3, 0, 1));
            // 小腿外侧肌腹偏高，内侧偏低；外踝低于内踝。鞋袜沿用同一轮廓。
            float lateralHead = .013f * Soft((t - .74f) / .135f) - .006f * Soft((t - .47f) / .15f);
            float medialHead = .008f * Soft((t - .59f) / .125f) - .006f * Soft((t - .78f) / .14f);
            float lateralAnkle = .009f * Soft((t - .04f) / .043f);
            float medialAnkle = .007f * Soft((t - .095f) / .043f);
            float calf = .012f * Soft((t - .665f) / .14f);
            float patella = Kneecap(row.Y - _rig.Knee);
            bool hem = tint != Plain && i == start && above is null;
            int[] loop = surface.Loop(LegSides, a =>
            {
                float angle = a - PI / 6;
                var p = row.At(angle, ease + (hem ? .007f : 0));
                float lateral = Sin(angle), forward = Cos(angle);
                float outer = Max(0, lateral), inner = Max(0, -lateral);
                float front = Max(0, forward), back = Max(0, -forward);
                p.X += outer * outer * (lateralHead + outer * lateralAnkle)
                    - inner * inner * (medialHead + inner * medialAnkle);
                p.Z += patella * front * front * front * front - calf * back * back;
                p.X *= side;
                return p;
            }, hem ? Gold : tint);
            if (above is not null) surface.Join(loop, above, side < 0);
            above = loop;
            if (thighStart >= 0 && i == CalfShortSockStart - 1)
                surface.FairRings(thighStart, LegSides, (surface.Count - thighStart) / LegSides, .32f);
            if (start == 0 && tint != Plain && i == CalfShortSockStart) return;
        }
        Foot(surface, side, above!, tint, ease);
    }

    // 踵、脚背、跖骨至趾端：绕踝向下修顺前弧。裸足且 DetailedToes 时前掌略收于跖趾关节，由 5 根独立圆润脚趾承接。
    private void Foot(FigureSurface surface, int side, int[] above, uint tint, float ease)
    {
        float length = _rig.FootLength, width = _rig.FootWidth;
        bool bareToes = tint == Plain && _body.Sculpt.DetailedToes;
        // 裸足启用独立五趾时，前掌包络收至跖趾线（约 0.87 倍长），避免脚趾埋在厚面包块里；穿鞋/袜保持完整平滑包覆。
        float frontScale = bareToes ? .87f : 1.0f;
        var rows = new Section[]
        {
            new(.218f, .104f, .178f, .016f),
            new(.201f, .103f, .208f, .032f),
            new(.184f, .103f, .236f, .052f),
            new(.166f, .104f, .265f, .074f),
            new(.134f, width * .835f, .340f, .138f),
            new(.106f, width * .975f, .408f, .204f),
            new(.086f, width * 1.040f, .448f, .244f),
            new(.064f, width * 1.065f, .468f, .266f),
            new(.038f, width * 1.060f, .476f, .274f),
            new(.016f, width * 1.030f, .470f, .268f),
            new(.004f, width * .975f, .450f, .252f),
            new(0, width * .87f, .428f, .234f)
        };
        foreach (var row in rows)
        {
            var loop = surface.Loop(LegSides, a =>
            {
                float angle = a - PI / 6, u = Sin(angle), v = Cos(angle);
                float fullness = Math.Clamp((.185f - row.Y) / .095f, 0, 1);
                float taper = 1 + fullness * (.26f * v - .072f * Cos(4 * angle));
                float zRaw = (row.Z + row.Depth * v) * length;
                float z = (zRaw > 0f ? zRaw * frontScale : zRaw) + v * ease;
                float x = u * (row.Width * taper + ease) + .095f * Max(0, z) - .045f * Pow(Max(0, v), 5) * fullness;
                float arch = tint == Plain ? .028f * Max(-u, 0) * Math.Clamp(1 - row.Y / .095f, 0, 1) : 0;
                return new(side * (_rig.LegX + x), row.Y + arch + ease * Sin(PI * row.Y / _rig.AnkleHeight), z);
            }, tint);
            surface.Join(loop, above, side < 0);
            above = loop;
        }
        surface.Cap(above, new(side * _rig.LegX, 0, length * .20f), side < 0, tint);

        // 裸足独立五趾：挂在 Root 下独立网格，既保持 body 主网格流形与 12k-18k 预算，又在穿鞋/穿袜时隐藏不穿模。
        if (bareToes && Item("shoe" + SideKey(side)) is null && Item("sock" + SideKey(side)) is null)
            BuildToes(side);
    }

    // 按 CharacterRig.ToePoint(side, 0..4) 生成 5 根独立圆润脚趾（大趾位于内侧粗壮圆润，二至五趾渐短微收自然贴地）。
    private void BuildToes(int side)
    {
        const int toeSides = 12;
        var surface = new FigureSurface();
        float footLen = _rig.FootLength;
        float footWidth = _rig.FootWidth;

        // 0=大趾（严格位于内侧）.. 4=小趾（外侧）
        ReadOnlySpan<float> lenRatio = [.218f, .202f, .174f, .146f, .118f];
        ReadOnlySpan<float> radRatio = [.230f, .168f, .156f, .145f, .132f];
        ReadOnlySpan<float> zShift = [-.095f, -.092f, -.096f, -.100f, -.105f];

        for (int digit = 0; digit < 5; digit++)
        {
            var anchor = _rig.ToePoint(side, digit);
            float toeLen = footLen * lenRatio[digit];
            float baseRad = footWidth * radRatio[digit];
            // 脚趾根平滑埋入前掌包络内，消除前掌与趾根之间的台阶与断层，趾底自然贴地（Y >= 0）。
            var root = new Vector3(anchor.X, baseRad * .95f, anchor.Z + footLen * zShift[digit]);

            Vector3 Center(float t)
            {
                float z = root.Z + toeLen * t;
                // 趾背平滑微拱后自然落地，趾底贴近 Y=0。
                float archY = root.Y - baseRad * .16f * t * t + baseRad * .08f * Sin(PI * t);
                // 大脚趾笔直向前延伸（绝不向外歪斜），外侧趾极轻微顺前掌弧度内收。
                float splayX = digit == 0 ? 0f : -side * (digit - 1) * .004f * footWidth * t;
                return new Vector3(root.X + splayX, Max(baseRad * .52f, archY), z);
            }

            int[]? prev = null;
            foreach (float t in new[] { 0f, .22f, .48f, .72f, .88f, .96f })
            {
                float profile = t < .22f ? 1.04f : t > .88f ? .66f : 1.0f - .14f * t;
                float rx = baseRad * profile;
                float ry = baseRad * profile * .84f; // 脚趾上下略扁更贴合真人足趾截面
                var c = Center(t);
                var loop = surface.Loop(toeSides, a =>
                {
                    float x = c.X + rx * Sin(a);
                    float y = Max(0f, c.Y + ry * Cos(a));
                    return new Vector3(x, y, c.Z);
                });
                // 绕序验证：a 从 0 (+Y) 向 PI/2 (+X)，沿 +Z 推进时 dP/da=(+X) 与 dP/dt=(+Z) 的叉积沿 -Y（朝内），
                // 故 Join 需 reverse: true，根端 Cap 需 top: true（法线朝 -Z），尖端 Cap 需 top: false（法线朝 +Z）。
                if (prev is null) surface.Cap(loop, root with { Z = root.Z - baseRad * .22f }, top: true);
                else surface.Join(prev, loop, reverse: true);
                prev = loop;
            }
            var tip = Center(1f);
            surface.Cap(prev!, tip with { Z = tip.Z + baseRad * .26f }, top: false);
        }

        Mount(Root, surface, "toes" + SideKey(side));
    }
}

using System.Numerics;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Rendering;

// 02 垂臂站姿的局部形变场。坐标单位为未变形的身高，原点在地面；不推断骨骼或写回 OBJ。
internal sealed class ReferenceMeshShape
{
    private const float Ankle = .078f, Knee = .3f, Hip = .52f, Shoulder = .805f, Chin = .855f;
    private readonly float _shoulder;
    private readonly Vector2 _chest, _waist, _hip;
    private readonly float _calfLength, _thighLength, _torsoLength, _neckLength, _headScale, _headWidth;
    private readonly float _spacing, _calfWidth, _thighWidth, _footWidth, _footLength;
    private readonly NormalMap[]? _normalMaps;

    internal static bool Supports(string key) => ReferenceFaceShape.Supports(key) ||
        ReferenceArmShape.Supports(key) || ReferenceAppearance.Supports(key) || key is "height" or "shoulderWidth" or
        "chestWidth" or "chestDepth" or "waistWidth" or "waistDepth" or "hipWidth" or "hipDepth" or
        "headScale" or "headWidth" or "neckLength" or "torsoLength" or "thighLength" or "calfLength" or
        "legSpacing" or "thighWidth" or "calfWidth" or "footLength" or "footWidth";

    internal ReferenceMeshShape(Character actor, Vector3[] points)
    {
        foreach (var (key, value) in actor.Body ?? [])
        {
            if (!Supports(key) || !BodyCatalog.TryGet(key, out var spec) ||
                !double.IsFinite(value) || value < spec.Min || value > spec.Max)
                throw new InvalidDataException($"不支持的参数或数值越界：{key}");
        }
        float height = actor.Size("height");
        _shoulder = actor.Size("shoulderWidth") - 1;
        _chest = new(actor.Size("chestWidth") - 1, actor.Size("chestDepth") - 1);
        _waist = new(actor.Size("waistWidth") - 1, actor.Size("waistDepth") - 1);
        _hip = new(actor.Size("hipWidth") - 1, actor.Size("hipDepth") - 1);
        _calfLength = actor.Size("calfLength") - 1;
        _thighLength = actor.Size("thighLength") - 1;
        _torsoLength = actor.Size("torsoLength") - 1;
        _neckLength = actor.Size("neckLength") - 1;
        _headScale = actor.Size("headScale") - 1;
        _headWidth = actor.Size("headScale") * actor.Size("headWidth") - 1;
        _spacing = actor.Size("legSpacing") - 1;
        _calfWidth = actor.Size("calfWidth") - 1;
        _thighWidth = actor.Size("thighWidth") - 1;
        _footWidth = actor.Size("footWidth") - 1;
        _footLength = actor.Size("footLength") - 1;

        bool trunk = _shoulder != 0 || _chest != default || _waist != default || _hip != default;
        bool legs = _spacing != 0 || _calfWidth != 0 || _thighWidth != 0 || _footWidth != 0 || _footLength != 0;
        bool head = _headScale != 0 || _headWidth != 0;
        bool length = _calfLength != 0 || _thighLength != 0 || _torsoLength != 0 || _neckLength != 0 || _headScale != 0;
        var arms = new ReferenceArmShape(actor);
        if (trunk || legs || head || length || arms.Active) _normalMaps = new NormalMap[points.Length];

        // 沿用 CharacterRig 的等比归一：仅 height 改变标尺读数，最低绘制点由场景落地。
        const float unit = CharacterRig.BaseHeight;
        float growth = (Knee - Ankle) * _calfLength + (Hip - Knee) * _thighLength +
            (Shoulder - Hip) * _torsoLength + (Chin - Shoulder) * _neckLength + (1 - Chin) * _headScale;
        float scale = height / (1 + growth);
        float offset = growth * (.5f * unit);
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            float level = p.Y / unit + .5f;
            bool body = trunk && level is > .36f and < .86f;
            bool lower = legs && level < .475f;
            bool upper = head && level > .825f;
            bool vertical = length && level > Ankle - .02f;
            bool arm = arms.Active && level is > .34f and < .82f && MathF.Abs(p.X) > .045f * unit;
            if (body || lower || upper || vertical || arm)
            {
                var x = new Field(p.X / unit, Vector3.UnitX);
                var y = new Field(level, Vector3.UnitY);
                var z = new Field(p.Z / unit, Vector3.UnitZ);
                Field dx = 0, dz = 0;
                if (body) Trunk(x, y, z, ref dx, ref dz);
                if (lower) Legs(x, y, z, ref dx, ref dz);
                if (upper)
                {
                    var weight = Ramp(.825f, Chin, y);
                    dx += x * _headWidth * weight;
                    dz += z * _headScale * weight;
                }
                // 先做横向形变，再在新横坐标上分配垂臂位移；两次剪切的偏导须按链式法则合成。
                Field dy = vertical ? Lift(x + dx, y, growth) : 0;
                if (arm) arms.Apply(x, y, z, ref dx, ref dy, ref dz);
                p += new Vector3(dx.Value, dy.Value, dz.Value) * unit;
                if (dx.Gradient != default || dy.Gradient != default || dz.Gradient != default)
                    _normalMaps![i] = NormalMap.Create(x + dx, y + dy, z + dz);
            }
            p.Y -= offset;
            points[i] = p * scale;
        }
    }

    // 在关节两侧用二次曲线连接直线，斜率连续且始终在相邻两段倍率之间。
    internal static Field Hinge(Field y, float joint, float radius)
    {
        float d = y.Value - joint;
        if (d <= -radius) return 0;
        if (d >= radius) return new(d, y.Gradient);
        float t = (d + radius) / (2 * radius);
        return new(radius * t * t, y.Gradient * t);
    }

    private Field Lift(Field x, Field y, float growth)
    {
        const float chinBlend = .012f;
        // 头部密集角点只需围绕头顶线性伸缩，无须反复计算已走完的各段。
        if (y.Value >= Chin + chinBlend) return growth + (y - 1) * _headScale;
        var ankle = Hinge(y, Ankle, .02f);
        var knee = Hinge(y, Knee, .028f);
        var hip = Hinge(y, Hip, .025f);
        var shoulder = Hinge(y, Shoulder, .014f);
        var chin = Hinge(y, Chin, chinBlend);
        var thigh = (knee - hip) * _thighLength;
        var torso = (hip - shoulder) * _torsoLength;
        var lift = (ankle - knee) * _calfLength + thigh + torso +
            (shoulder - chin) * _neckLength + chin * _headScale;

        // 指尖低至 .475，与大腿同高。垂臂随肩平移，不能把掌指当成髋或把前臂按腰部拉伸。
        if (y.Value > .28f && y.Value < Shoulder + .014f && (_torsoLength != 0 || _thighLength != 0))
        {
            // 掌内缘约 .144，前臂内缘约 .083；腋下逐渐放宽混合带，避免拉出陡折。
            var waist = Ramp(.49f, .655f, y);
            var inner = .092f - .042f * waist;
            var span = .05f - .01f * waist + .024f * Ramp(.675f, .765f, y);
            var arm = Ramp(.28f, .47f, y) * Ramp(0, 1, (Abs(x) - inner) / span);
            float full = (Hip - Knee) * _thighLength + (Shoulder - Hip) * _torsoLength;
            lift += arm * (full - thigh - torso);
        }
        return lift;
    }

    private void Legs(Field x, Field y, Field z, ref Field dx, ref Field dz)
    {
        // 02 足尖到后跟约为 Z=[-.039,.076]；绕踝轴伸缩，足底不抬高。腿围绕各自中心变化。
        var foot = 1 - Ramp(.044f, .09f, y);
        var calf = Ramp(Ankle, .17f, y) * (1 - Ramp(.235f, Knee, y)) * _calfWidth;
        var thigh = Ramp(Knee, .37f, y) * (1 - Ramp(.405f, .475f, y)) * _thighWidth;
        var leg = 1 - Ramp(.4f, .475f, y);
        var center = .031f + Ramp(.09f, .21f, y) * .009f;
        // 中缝用奇对称三次曲线代替 sign，窄腿距叠加最大腿围时也不穿过中线。
        var t = x * (1 / .018f);
        Field side = MathF.Abs(t.Value) >= 1 ? MathF.Sign(t.Value) : t * (1.5f - .5f * t * t);
        var axis = side * center;
        dx += axis * _spacing * leg + (x - axis) * (calf + thigh + foot * _footWidth);
        dz += (z + .012f) * (foot * _footLength + calf) + z * thigh;
    }

    private void Trunk(Field x, Field y, Field z, ref Field dx, ref Field dz)
    {
        // 保留 M9 的四个基准截面与手臂遮罩，宽深均以原始坐标为基准。
        var waist = Ramp(Hip, .655f, y);
        Field hipWeight = Ramp(.36f, Hip, y) - waist;
        var chest = Ramp(.655f, .745f, y);
        Field waistWeight = waist - chest;
        Field chestWeight = chest - Ramp(.745f, .81f, y);
        var lateral = Abs(x);
        var core = .088f - .041f * waist;
        var outer = .13f - .049f * waist;
        var torso = 1 - Ramp(0, 1, (lateral - core) / (outer - core));
        var shoulder = Ramp(.69f, .795f, y) * (1 - Ramp(.795f, .86f, y));
        var follow = Ramp(.615f, .77f, y) * (1 - Ramp(.77f, .81f, y));
        var arm = Ramp(.048f, .105f, lateral) * follow;
        var width = hipWeight * _hip.X + waistWeight * _waist.X + chestWeight * _chest.X;
        var depth = hipWeight * _hip.Y + waistWeight * _waist.Y + chestWeight * _chest.Y;
        dx += x * (width * torso + _shoulder * (shoulder + (1 - shoulder) * arm));
        dz += z * depth * torso;
    }

    internal static Field Abs(Field x) => x.Value < 0 ? x * -1 : x;

    internal static Field Ramp(float lower, float upper, Field value)
    {
        if (value.Value <= lower) return 0;
        if (value.Value >= upper) return 1;
        float t = (value.Value - lower) / (upper - lower);
        return new(t * t * (3 - 2 * t), value.Gradient * (6 * t * (1 - t) / (upper - lower)));
    }

    // 一次前向求值同时传递 X/Y/Z 偏导，避免拖动时为每个位置多次采样形变场。
    internal readonly struct Field(float value, Vector3 gradient)
    {
        internal float Value { get; } = value;
        internal Vector3 Gradient { get; } = gradient;
        public static implicit operator Field(float value) => new(value, default);
        public static Field operator +(Field a, Field b) => new(a.Value + b.Value, a.Gradient + b.Gradient);
        public static Field operator -(Field a, Field b) => new(a.Value - b.Value, a.Gradient - b.Gradient);
        public static Field operator *(Field a, Field b) =>
            new(a.Value * b.Value, a.Gradient * b.Value + b.Gradient * a.Value);
        public static Field operator /(Field a, Field b)
        {
            float ratio = a.Value / b.Value;
            return new(ratio, (a.Gradient - ratio * b.Gradient) / b.Value);
        }
    }

    // 雅可比三行的余因子除以行列式即逆转置。垂臂引入 dY/dX，不能再假设 Y 行为单位向量。
    private readonly record struct NormalMap(Vector3 X, Vector3 Y, Vector3 Z)
    {
        internal static NormalMap Create(Field x, Field y, Field z)
        {
            var row = Vector3.Cross(y.Gradient, z.Gradient);
            float det = Vector3.Dot(x.Gradient, row);
            if (!(det > 0) || !float.IsFinite(det)) throw new InvalidDataException("局部形变超出可用范围。");
            float inv = 1 / det;
            return new(row * inv, Vector3.Cross(z.Gradient, x.Gradient) * inv,
                Vector3.Cross(x.Gradient, y.Gradient) * inv);
        }
    }

    internal Vector3 TransformNormal(int vertexId, Vector3 normal)
    {
        if (_normalMaps is null) return normal;
        ref readonly var map = ref _normalMaps[vertexId - 1];
        // 本形变的 Z 只影响深度，故已写入的逆转置 Z 对角元恒正，零表示该点仅平移或等比缩放。
        if (map.Z.Z == 0) return normal;
        return new(Vector3.Dot(map.X, normal), Vector3.Dot(map.Y, normal), Vector3.Dot(map.Z, normal));
    }
}

using System.Numerics;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Rendering;

// 02 站姿局部地标；坐标相对原始身高。先调整脸，再应用头颈与身材形变。
internal sealed class ReferenceFaceShape
{
    private readonly float _face, _jaw, _chin, _cheek, _tip, _mouth, _eyes;
    private readonly float _cheekDepth, _eyeDepth, _nose, _bridge, _wing, _lipDepth;
    private readonly float _foreheadHeight, _foreheadDepth, _chinLength, _earHeight, _earSpread;
    private readonly float _eyeSize, _eyeTilt, _lidHeight, _upperLip, _lowerLip, _lipCurve;
    private readonly Dictionary<int, Matrix4x4> _normals = [];

    internal static (Vector3 Center, float Radius) FocusSphere(Character actor)
    {
        float height = CharacterRig.BaseHeight * actor.Size("height");
        float head = height * actor.Size("headScale");
        return (new Vector3(0, height - .083f * head, .012f * head), .106f * head);
    }

    internal static bool Supports(string key) => key is "faceWidth" or "jawWidth" or "chinDepth" or
        "cheekWidth" or "noseTip" or "mouthWidth" or "eyeSpacing" or
        "cheekDepth" or "eyeDepth" or "noseHeight" or "noseBridge" or "noseWing" or "lipDepth" or
        "foreheadHeight" or "foreheadDepth" or "chinLength" or "earHeight" or "earSpread" or
        "eyeSize" or "eyeTilt" or "lidHeight" or "upperLip" or "lowerLip" or "lipCurve";

    internal static ReferenceFaceShape? Apply(Character actor, Vector3[] points)
    {
        if (actor.Body is null || !actor.Body.Any(p => Supports(p.Key) && p.Value != 1)) return null;
        return new ReferenceFaceShape(actor, points);
    }

    private ReferenceFaceShape(Character actor, Vector3[] points)
    {
        _face = actor.Size("faceWidth") - 1;
        _jaw = actor.Size("jawWidth") - 1;
        _chin = actor.Size("chinDepth") - 1;
        _cheek = actor.Size("cheekWidth") - 1;
        _tip = actor.Size("noseTip") - 1;
        _mouth = actor.Size("mouthWidth") - 1;
        _eyes = actor.Size("eyeSpacing") - 1;
        _cheekDepth = actor.Size("cheekDepth") - 1;
        _eyeDepth = actor.Size("eyeDepth") - 1;
        _nose = actor.Size("noseHeight") - 1;
        _bridge = actor.Size("noseBridge") - 1;
        _wing = actor.Size("noseWing") - 1;
        _lipDepth = actor.Size("lipDepth") - 1;
        _foreheadHeight = actor.Size("foreheadHeight") - 1;
        _foreheadDepth = actor.Size("foreheadDepth") - 1;
        _chinLength = actor.Size("chinLength") - 1;
        _earHeight = actor.Size("earHeight") - 1;
        _earSpread = actor.Size("earSpread") - 1;
        _eyeSize = actor.Size("eyeSize") - 1;
        _eyeTilt = actor.Size("eyeTilt") - 1;
        _lidHeight = actor.Size("lidHeight") - 1;
        _upperLip = actor.Size("upperLip") - 1;
        _lowerLip = actor.Size("lowerLip") - 1;
        _lipCurve = actor.Size("lipCurve") - 1;
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i] / CharacterRig.BaseHeight;
            p.Y += .5f;
            if (p.Y is <= .842f or >= .958f || p.Z <= -.027f) continue;
            var displacement = Offset(p);
            points[i] += displacement * CharacterRig.BaseHeight;
            _normals.Add(i + 1, NormalMap(p));
        }
    }

    private static float Ramp(float start, float end, float x)
    {
        float t = Math.Clamp((x - start) / (end - start), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    private static float Band(float center, float radius, float x) => 1 - Ramp(0, radius, Math.Abs(x - center));

    private Vector3 Offset(Vector3 p)
    {
        float x = Math.Abs(p.X), y = p.Y, z = p.Z;
        float front = Ramp(-.012f, .032f, z);
        float face = Ramp(.847f, .879f, y) * (1 - Ramp(.91f, .966f, y));
        float jaw = Band(.875f, .031f, y) * Ramp(.004f, .026f, x);
        float cheek = Band(.894f, .023f, y) * Ramp(.01f, .031f, x);
        float dx = p.X * front * (_face * face + _jaw * jaw + _cheek * cheek);
        float eyeCenterX = MathF.CopySign(.0205f, p.X);
        float eyeDistance = MathF.Sqrt(MathF.Pow((x - .0205f) / .0105f, 2) + MathF.Pow((y - .9075f) / .009f, 2));
        float eye = (1 - Ramp(.55f, 1.45f, eyeDistance)) * Ramp(.038f, .044f, z) * (1 - Ramp(.052f, .057f, z));
        // 唇与眼睑前表面没有命名索引环；用原始地标的非负余弦帽权重，令 Jacobian 在边界连续回零。
        float eyeCore = (1 - Ramp(.35f, 1f, eyeDistance)) * Ramp(.040f, .044f, z) * (1 - Ramp(.052f, .057f, z));
        dx += MathF.Sign(p.X) * .004f * _eyes * eyeCore;
        dx += _eyeSize * (p.X - eyeCenterX) * eyeCore;
        float eyeY = y - .9075f;
        float dz = 0;
        float dy = .80f * _eyeTilt * (x - .0205f) * eyeCore;
        dy += (.15f * _eyeSize + .40f * _lidHeight) * eyeY * eyeCore;
        dx += p.X * _mouth * Band(.870f, .013f, y) * (1 - Ramp(.009f, .026f, x)) * Ramp(.027f, .045f, z);
        float chin = Band(.857f, .015f, y) * Band(0, .023f, x) * Ramp(.008f, .04f, z);
        float tip = Band(.885f, .014f, y) * Band(0, .013f, x) * Ramp(.035f, .054f, z);
        dz += .026f * _chin * chin + .018f * _tip * tip;

        // 颧弓与眼窝分区；眼裂在原始站姿的左右眼内缘和外缘处平滑收敛。
        float surface = Ramp(.023f, .043f, z);
        float arch = Band(.891f, .017f, y) * Band(.024f, .018f, x);
        dz += .020f * _cheekDepth * arch * surface - .012f * _eyeDepth * eye;
        float lipFront = Ramp(.034f, .049f, z);
        float lipWidth = Band(0, .034f, x);
        float upperLip = Band(.875f, .008f, y) * lipWidth * lipFront;
        float lowerLip = Band(.864f, .008f, y) * lipWidth * lipFront;
        dz += .010f * _upperLip * upperLip + .010f * _lowerLip * lowerLip;
        float cupid = Band(.006f, .0045f, x) - .45f * Band(0, .004f, x);
        dz += .008f * _lipCurve * Band(.875f, .008f, y) * cupid * lipFront;
        dz += .011f * _lipDepth * Band(.870f, .011f, y) * Band(0, .021f, x) * surface;

        // 鼻高覆盖鼻根到鼻尖。鼻梁只抬升中上段；鼻翼左右展开，不平移鼻中线。
        float nose = Band(.891f, .021f, y) * Band(0, .016f, x);
        float bridge = Band(.900f, .013f, y) * Band(0, .011f, x);
        dz += (.010f * _nose * nose + .011f * _bridge * bridge) * surface;
        dx += p.X * _wing * Band(.883f, .009f, y) * Band(.008f, .010f, x) * surface;
        // 额区在眉弓上方渐入，头顶与颈部不参与纵向位移。
        float forehead = Band(.941f, .029f, y) * Band(0, .044f, x) * surface;
        dy += .028f * _foreheadHeight * forehead - .017f * _chinLength * chin;
        dz += .024f * _foreheadDepth * forehead;

        // 垂直站姿的耳根略在中心面后方，按原始位置对称外展，避开颧弓。
        float ear = Ramp(.030f, .044f, x) * Band(.905f, .024f, y) * Band(-.004f, .023f, z);
        dx += Math.Sign(p.X) * .021f * _earSpread * ear;
        dy += .023f * _earHeight * ear;
        return new Vector3(dx, dy, dz);
    }

    private Matrix4x4 NormalMap(Vector3 p)
    {
        const float h = .00005f;
        Vector3 Tangent(Vector3 axis) => axis + (Offset(p + axis * h) - Offset(p - axis * h)) / (2 * h);
        var x = Tangent(Vector3.UnitX);
        var y = Tangent(Vector3.UnitY);
        var z = Tangent(Vector3.UnitZ);
        var map = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        if (!(map.GetDeterminant() > 0) || !Matrix4x4.Invert(map, out var inverse))
            throw new InvalidDataException("面部参数组合超出有效形变范围。");
        return Matrix4x4.Transpose(inverse);
    }

    internal Vector3 TransformNormal(int id, Vector3 normal) =>
        _normals.TryGetValue(id, out var map) ? Vector3.TransformNormal(normal, map) : normal;
}

using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Rendering.ReferenceMeshShape;

namespace Netor.Model3D.DreamStudio.Rendering;

// 正立垂臂的肩、肘、腕和掌指参考截面。仅改显示副本，不推断单根手指骨骼。
internal sealed class ReferenceArmShape(Character actor)
{
    private const float Shoulder = .796f, Elbow = .655f, Wrist = .54f, Knuckle = .506f;
    private readonly float _upperLength = actor.Size("upperArmLength") - 1;
    private readonly float _foreLength = actor.Size("forearmLength") - 1;
    private readonly float _upperWidth = actor.Size("upperArmWidth") - 1;
    private readonly float _foreWidth = actor.Size("forearmWidth") - 1;
    private readonly float _palmWidth = actor.Size("palmWidth") - 1;
    private readonly float _fingers = actor.Size("fingerLength") - 1;

    internal static bool Supports(string key) => key is "upperArmLength" or "forearmLength" or
        "upperArmWidth" or "forearmWidth" or "palmWidth" or "fingerLength";

    internal bool Active => _upperLength != 0 || _foreLength != 0 || _upperWidth != 0 ||
        _foreWidth != 0 || _palmWidth != 0 || _fingers != 0;

    internal void Apply(Field x, Field y, Field z, ref Field dx, ref Field dy, ref Field dz)
    {
        // 以原始 X 分离两侧。腋部减弱靠近躯干前表面的权重，腕下与髋部留出空隙。
        var ax = Abs(x);
        var elbow = Ramp(.53f, Elbow, y);
        var upper = Ramp(Elbow, .735f, y);
        var inner = .098f - .038f * elbow - .012f * upper;
        var outer = .138f - .055f * elbow - .006f * upper;
        var weight = Ramp(0, 1, (ax - inner) / (outer - inner)) * Ramp(.34f, .47f, y) *
            (1 - Ramp(.745f, .82f, y)) * (1 - upper * Ramp(.012f, .052f, z));
        if (weight.Value == 0) return;
        float side = MathF.Sign(x.Value);
        var upStretch = (Shoulder - y - Hinge(Elbow - y, 0, .012f)) * _upperLength;
        var foreStretch = (Hinge(Elbow - y, 0, .012f) - Hinge(Wrist - y, 0, .012f)) * _foreLength;
        var digitStretch = Hinge(Knuckle - y, 0, .005f) * _fingers;
        var shaft = .148f - .046f * elbow - .024f * upper + .014f * (1 - Ramp(.5f, Wrist, y));
        var depth = -.001f - .026f * elbow + .011f * upper;
        var width = _upperWidth * Ramp(.64f, .69f, y) * (1 - Ramp(.744f, .796f, y)) +
            _foreWidth * Ramp(.535f, .59f, y) * (1 - Ramp(.625f, .67f, y)) +
            _palmWidth * (1 - Ramp(.51f, .548f, y));
        dx += side * weight * ((ax - shaft) * width + .16f * upStretch + .39f * foreStretch);
        dy -= weight * (upStretch + foreStretch + digitStretch);
        dz += weight * ((z - depth) * width + .2f * foreStretch);
    }
}

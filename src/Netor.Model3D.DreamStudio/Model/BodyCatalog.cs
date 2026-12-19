namespace Netor.Model3D.DreamStudio.Model;

internal static class BodyCatalog
{
    private const double Step = .01;

    // 顺序兼容 v1 的前 23 项；分组只作展示和复原，不能据此重排旧键。
    public static IReadOnlyList<BodySpec> All { get; } =
    [
        new("height", BodyGroup.Form, .88, 1.10, .1 / 168),
        new("headScale", BodyGroup.Form, .86, 1.22, Step),
        new("headWidth", BodyGroup.Contour, .88, 1.12, Step),
        new("faceWidth", BodyGroup.Contour, .88, 1.12, Step),
        new("faceLength", BodyGroup.Contour, .88, 1.12, Step),
        new("eyeSpacing", BodyGroup.Eyes, .83, 1.17, Step),
        new("eyeSize", BodyGroup.Eyes, .70, 1.30, Step),
        new("noseHeight", BodyGroup.Nose, .70, 1.30, Step),
        new("mouthWidth", BodyGroup.Lips, .70, 1.30, Step),
        new("neckLength", BodyGroup.Form, .83, 1.17, Step),
        new("shoulderWidth", BodyGroup.Trunk, .83, 1.17, Step),
        new("chestWidth", BodyGroup.Trunk, .83, 1.17, Step),
        new("torsoLength", BodyGroup.Form, .83, 1.17, Step),
        new("waistWidth", BodyGroup.Trunk, .83, 1.17, Step),
        new("upperArmLength", BodyGroup.Arms, .83, 1.17, Step),
        new("forearmLength", BodyGroup.Arms, .83, 1.17, Step),
        new("palmWidth", BodyGroup.Arms, .70, 1.30, Step),
        new("fingerLength", BodyGroup.Arms, .70, 1.30, Step),
        new("legSpacing", BodyGroup.Legs, .83, 1.17, Step),
        new("thighLength", BodyGroup.Legs, .83, 1.17, Step),
        new("calfLength", BodyGroup.Legs, .83, 1.17, Step),
        new("footLength", BodyGroup.Legs, .83, 1.17, Step),
        new("footWidth", BodyGroup.Legs, .83, 1.17, Step),

        new("shoulderSlope", BodyGroup.Trunk, .80, 1.20, Step),
        new("chestDepth", BodyGroup.Trunk, .88, 1.12, Step),
        new("waistDepth", BodyGroup.Trunk, .88, 1.12, Step),
        new("hipWidth", BodyGroup.Trunk, .88, 1.12, Step),
        new("hipDepth", BodyGroup.Trunk, .88, 1.12, Step),
        new("upperArmWidth", BodyGroup.Arms, .88, 1.12, Step),
        new("forearmWidth", BodyGroup.Arms, .88, 1.12, Step),
        new("thighWidth", BodyGroup.Legs, .88, 1.12, Step),
        new("calfWidth", BodyGroup.Legs, .88, 1.12, Step),
        new("foreheadHeight", BodyGroup.Contour, .88, 1.12, Step),
        new("foreheadDepth", BodyGroup.Contour, .88, 1.12, Step),
        new("cheekWidth", BodyGroup.Contour, .88, 1.12, Step),
        new("cheekDepth", BodyGroup.Contour, .88, 1.12, Step),
        new("jawWidth", BodyGroup.JawEar, .88, 1.12, Step),
        new("chinLength", BodyGroup.JawEar, .88, 1.12, Step),
        new("chinDepth", BodyGroup.JawEar, .88, 1.12, Step),
        new("earHeight", BodyGroup.JawEar, .88, 1.12, Step),
        new("earSpread", BodyGroup.JawEar, .88, 1.12, Step),
        new("eyeTilt", BodyGroup.Eyes, .80, 1.20, Step),
        new("eyeDepth", BodyGroup.Eyes, .80, 1.20, Step),
        new("lidHeight", BodyGroup.Eyes, .80, 1.20, Step),
        new("irisSize", BodyGroup.Eyes, .80, 1.20, Step),
        new("browHeight", BodyGroup.Brows, .80, 1.20, Step),
        new("browArch", BodyGroup.Brows, .80, 1.20, Step),
        new("browLength", BodyGroup.Brows, .80, 1.20, Step),
        new("noseBridge", BodyGroup.Nose, .80, 1.20, Step),
        new("noseWing", BodyGroup.Nose, .80, 1.20, Step),
        new("noseTip", BodyGroup.Nose, .80, 1.20, Step),
        new("upperLip", BodyGroup.Lips, .80, 1.20, Step),
        new("lowerLip", BodyGroup.Lips, .80, 1.20, Step),
        new("lipCurve", BodyGroup.Lips, .80, 1.20, Step),
        new("lipDepth", BodyGroup.Lips, .80, 1.20, Step),
        new("skinR", BodyGroup.Skin, 0, 1.30, Step),
        new("skinG", BodyGroup.Skin, 0, 1.30, Step),
        new("skinB", BodyGroup.Skin, 0, 1.30, Step),
        new("skinLight", BodyGroup.Skin, .70, 1.30, Step),
        new("skinWarmth", BodyGroup.Skin, .80, 1.20, Step),
        new("skinGloss", BodyGroup.Skin, 0, 2, Step),
        new("browR", BodyGroup.BrowColor, 0, 1.30, Step),
        new("browG", BodyGroup.BrowColor, 0, 1.30, Step),
        new("browB", BodyGroup.BrowColor, 0, 1.30, Step),
        new("irisR", BodyGroup.IrisColor, 0, 1.30, Step),
        new("irisG", BodyGroup.IrisColor, 0, 1.30, Step),
        new("irisB", BodyGroup.IrisColor, 0, 1.30, Step),
        new("lipR", BodyGroup.LipColor, 0, 1.30, Step),
        new("lipG", BodyGroup.LipColor, 0, 1.30, Step),
        new("lipB", BodyGroup.LipColor, 0, 1.30, Step),
        new("bustSize", BodyGroup.Trunk, .60, 1.50, Step)
    ];

    private static readonly Dictionary<string, BodySpec> ByKey = All.ToDictionary(spec => spec.Key, StringComparer.Ordinal);

    public static bool TryGet(string key, out BodySpec spec) => ByKey.TryGetValue(key, out spec);

    public static Character Reset(Character actor, BodyGroup group)
    {
        // 用原始 double 判断，避免 Size 的 float 舍入掩盖文件中的微小改动。
        if (actor.Body is not { } body || !body.Any(pair =>
            TryGet(pair.Key, out var spec) && spec.Group == group && !pair.Value.Equals(spec.Default)))
            return actor;

        var copy = new Dictionary<string, double>(body, StringComparer.Ordinal);
        foreach (var spec in All)
        {
            if (spec.Group == group) copy.Remove(spec.Key);
        }
        return actor with { Body = copy.Count == 0 ? null : copy };
    }
}

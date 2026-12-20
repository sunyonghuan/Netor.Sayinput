using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

internal static class ReferenceAppearance
{
    // 策划 08：在石膏的 8 位基色上合并倍率，最后才截断并转为渲染颜色。
    private const int PlasterChannel = 196;

    internal static bool Supports(string key) => key is
        "skinR" or "skinG" or "skinB" or "skinWarmth" or "skinLight" or "skinGloss";

    internal static void Apply(PhongMaterial plaster, Character actor)
    {
        double Value(string key) => actor.Body?.GetValueOrDefault(key, 1) ?? 1;

        double light = Value("skinLight");
        double warmth = Value("skinWarmth");
        uint Channel(string key, double tint) =>
            (uint)Math.Round(Math.Clamp(PlasterChannel * Value(key) * light * tint, 0, byte.MaxValue));

        uint rgb = (Channel("skinR", warmth) << 16) | (Channel("skinG", 1) << 8) | Channel("skinB", 2 - warmth);
        plaster.Color = ColorF.FromHex(rgb);

        float gloss = actor.Size("skinGloss");
        float strength = gloss * gloss;
        float specular = plaster.Specular.R * strength;
        plaster.Specular = new(specular, specular, specular);
        plaster.Shininess = 1 + (plaster.Shininess - 1) * strength;
    }
}

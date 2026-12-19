using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private const float ShirtEase = .015f, SkirtEase = .026f, CapeEase = .044f;

    private void Clothes()
    {
        if (Item("upper.body") is { } top)
        {
            var bodice = new FigureSurface();
            UpperBody(bodice, null, Dye(top), ShirtEase);
            Mount(Root, bodice, "upper.body", true);
        }
        if (Item("lower.body") is { } lower)
        {
            if (lower.Shape == "trousers") Trousers(lower);
            else Skirt(lower);
        }
        if (Item("waist.belt") is { } belt) Belt(belt);
        if (Item("shoulder.cape") is { } cape) Cape(cape);
        if (Item("neck.jewel") is { } jewel) Pendant(jewel);
    }

    private void Trousers(Part part)
    {
        const float ease = .032f;
        uint color = Dye(part);
        var surface = new FigureSurface();
        var pelvis = Pelvis(surface, out var waist, color, ease);
        var bridge = Bridge(surface, pelvis, color, ease);
        foreach (int side in Sides) Leg(surface, pelvis, bridge, side, color, ease);
        var band = TrunkRing(surface, ChestSections()[0] with { Y = _rig.Waist + .041f }, color, ease);
        surface.Join(waist, band);
        Mount(Root, surface, "lower.body", true);
    }

    private void Skirt(Part part)
    {
        bool shortSkirt = part.Shape == "shortSkirt";
        int pleats = part.Pleats ?? 16, sides = Math.Max(TrunkSides, pleats * 6);
        float hem = shortSkirt ? _rig.Knee + .36f * _rig.Thigh : _rig.AnkleHeight + .22f * _rig.Calf;
        float hip = _rig.Hip, w = _rig.HipWidth, span = hip - hem;
        float flare = shortSkirt ? .211f : .379f;
        uint cloth = Dye(part);
        var surface = new FigureSurface();
        int[]? below = null;
        void Layer(Section row, uint color, float flute, float ease = 0)
        {
            int start = surface.Count;
            int[] loop = surface.Loop(sides, a => row.At(a, ease + flute * (.5f + .5f * Cos(a * pleats))), color);
            float weight = WaistWeight(row.Y);
            if (weight > 0) surface.Bind(start, _waist, weight);
            if (below is not null) surface.Join(below, loop);
            below = loop;
        }
        foreach (float t in new[] { 1, .979f, .97f, .93f, .921f, .79f, .53f, .31f, .12f })
        {
            uint color = t > .98f ? Snow : t is > .925f and < .96f or > .975f ? Gold : cloth;
            Layer(new(hip - t * span, w + .04f + t * t * flare, .406f + .82f * t * flare, -.028f), color, .012f + .063f * t);
        }
        foreach (var row in HipSections())
            Layer(row, cloth, .012f, SkirtEase + .019f * Math.Clamp((hip + .19f - row.Y) / .245f, 0, 1));
        Layer(ChestSections()[0] with { Y = _rig.Waist + .027f }, cloth, .006f, SkirtEase);
        Mount(Root, surface, "lower.body", true);
    }

    private void Belt(Part part)
    {
        var surface = new FigureSurface();
        float ease = Item("lower.body") is not null ? .051f : Item("upper.body") is not null ? .03f : .016f;
        var hips = HipSections();
        var chest = ChestSections();
        int[]? below = null;
        foreach (var row in new[] { hips[^2], hips[^2] with { Y = hips[^2].Y + .014f }, hips[^1],
            chest[1] with { Y = chest[1].Y - .014f }, chest[1] })
        {
            uint tint = row == hips[^2] || row == chest[1] ? Gold : Dye(part);
            var loop = TrunkRing(surface, row, tint, ease);
            if (below is not null) surface.Join(below, loop);
            below = loop;
        }
        Mount(Root, surface, "waist.belt", true);
    }

    private void Cape(Part part)
    {
        // 肩孔与人体同相位，披肩随两臂分别弯曲。
        var surface = new FigureSurface();
        UpperBody(surface, null, Dye(part), CapeEase, ChestCapeHem);
        Mount(Root, surface, "shoulder.cape", true);
    }

    private void Pendant(Part part)
    {
        var joint = Joint(_waist.Joint, default, "neck.jewel");
        var rows = ChestSections();
        float ease = Item("shoulder.cape") is not null ? CapeEase : Item("upper.body") is not null ? ShirtEase : 0;
        Vector3 last = default;
        int span = rows.Length - 1 - ChestOpening;
        foreach (int side in Sides)
        {
            last = rows[^1].At(side * 1.42f, ease + .01f);
            for (int i = rows.Length - 2; i >= ChestOpening; i--)
            {
                float frac = (float)(i - ChestOpening) / span;
                var target = rows[i].At(side * frac * .972f, ease + .014f);
                int count = (int)Ceiling(Vector3.Distance(last, target) / .026f);
                for (int k = 1; k <= count; k++)
                    Bead(joint, Vector3.Lerp(last, target, (float)k / count) - _waist.Rest, new(.014f), Gold);
                last = target;
            }
        }
        Bead(joint, last - _waist.Rest + new Vector3(0, -.051f, .031f), new(.052f, .075f, .029f), Dye(part));
    }
}

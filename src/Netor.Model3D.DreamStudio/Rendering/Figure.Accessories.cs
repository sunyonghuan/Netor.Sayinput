using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private readonly Dictionary<string, Mesh> _sleeves = [];

    private void Accessories(int side)
    {
        string suffix = SideKey(side), sleeve = "arm.sleeve" + suffix, shoe = "shoe" + suffix, sock = "sock" + suffix;
        if (Item(sleeve) is { } part)
        {
            var surface = new FigureSurface();
            Forearm(surface, side, null, part);
            _sleeves.Add(sleeve, Mount(Root, surface, sleeve, true));
        }
        if (Item(sock) is { } cotton)
        {
            var surface = new FigureSurface();
            LowerLeg(surface, side, null, Dye(cotton), .012f, cotton.Shape == "stocking" ? CalfStockingStart : CalfShortSockStart);
            Mount(Root, surface, sock, true);
        }
        if (Item(shoe) is { } leather)
        {
            var surface = new FigureSurface();
            bool boot = leather.Shape == "boot";
            LowerLeg(surface, side, null, Dye(leather), boot ? .047f : .031f, boot ? CalfBootStart : CalfShoeStart);
            var mesh = Mount(Root, surface, shoe, true);
            if (!boot) Flower(mesh, new(side * (_rig.LegX + .04f), .149f, _rig.FootLength * .55f), .032f, Snow);
        }
        var wrist = _arms[side].Wrist.Joint;
        string jewel = "hand.wrist" + suffix, held = "hand.held" + suffix;
        if (Item(jewel) is { } bangle)
        {
            var surface = new FigureSurface();
            var low = surface.Loop(ArmSides, a => new Section(-.038f, .084f, .115f).At(a), Gold);
            var middle = surface.Loop(ArmSides, a => new Section(-.008f, .089f, .12f).At(a), Dye(bangle));
            var high = surface.Loop(ArmSides, a => new Section(.022f, .083f, .113f).At(a), Dye(bangle));
            surface.Join(low, middle);
            surface.Join(middle, high);
            Mount(wrist, surface, jewel, true);
        }
        if (Item(held) is not { } fan) return;
        var mount = Joint(wrist, new(-side * .061f, -.203f, _rig.PalmWidth * .96f), held);
        mount.EulerAngles = new(.39f, 0, -side * 1.18f);
        Bead(mount, new(0, .114f, 0), new(.017f, .243f, .017f), Gold);
        Bead(mount, new(0, .51f, 0), new(.228f, .236f, .026f), Dye(fan));
        Flower(mount, new(0, .51f, .024f), .05f, Gold);
    }

    // 重读包后 Slots 数组引用不同；只比较影响渲染的字段。空袖即移除，不能拿替代几何充当槽位。
    public bool TrySleeves(Character actor, Dictionary<string, Part> slots, BodyProfile? body = null)
    {
        var targetBody = body ?? BodyProfile.Defaults();
        if (!_body.ContentEquals(targetBody) || actor.Id != _actor.Id || !PackageRules.Dimensions.All(k => actor.Size(k) == _actor.Size(k))) return false;
        static bool SamePart(Part? a, Part? b) => ReferenceEquals(a, b) || a is not null && b is not null &&
            a.Id == b.Id && a.Shape == b.Shape && a.Width == b.Width && a.Color == b.Color && a.Pleats == b.Pleats;
        string[] changed = slots.Keys.Union(_slots.Keys).Where(k => !SamePart(Item(k), slots.GetValueOrDefault(k))).ToArray();
        if (changed.Length == 0) return true;
        if (changed.Any(k => k is not ("arm.sleeve.L" or "arm.sleeve.R"))) return false;
        var prepared = new Dictionary<string, (Mesh Mesh, FigureSkin? Skin)>();
        try
        {
            foreach (string key in changed)
            {
                if (!slots.TryGetValue(key, out var part)) continue;
                var surface = new FigureSurface();
                Forearm(surface, key == "arm.sleeve.L" ? 1 : -1, null, part);
                var geometry = surface.Build(out var skin);
                prepared.Add(key, (new Mesh(geometry, Silk) { Name = key }, skin));
                skin?.Update();
            }
        }
        catch
        {
            foreach (var pair in prepared.Values) pair.Mesh.Geometry.Dispose();
            throw;
        }
        foreach (string key in changed)
        {
            if (_sleeves.Remove(key, out var old))
            {
                old.RemoveFromParent();
                _owned.Remove(old.Geometry);
                old.Geometry.Dispose();
                _slots.Remove(key);
            }
            if (!prepared.TryGetValue(key, out var next)) continue;
            _slots.Add(key, slots[key]);
            _owned.Add(next.Mesh.Geometry, next.Skin);
            _sleeves.Add(key, next.Mesh);
            Root.Add(next.Mesh);
        }
        return true;
    }
}

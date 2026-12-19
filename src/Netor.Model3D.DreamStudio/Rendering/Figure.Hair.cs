using System.Numerics;
using Netor.Model3D.DreamStudio.Model;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    private void Hair()
    {
        var hair = Item("head.hair");
        if (hair is not null) HairCap(hair);
        foreach (int side in Sides)
        {
            string pinSlot = "head.pin" + SideKey(side);
            string earSlot = "face.ear" + SideKey(side);
            if (Item(earSlot) is { } earring)
            {
                var joint = Joint(_head, Ear(side) + new Vector3(side * .011f, -.065f, .023f), earSlot);
                Bead(joint, new(0, -.036f, 0), new(.008f, .052f, .008f), Gold);
                Bead(joint, new(0, -.095f, 0), new(.03f, .038f, .03f), Dye(earring));
            }
            if (Item(pinSlot) is not { } pin) continue;
            var at = SkullPoint(.19f, side * 1.24f);
            at += new Vector3(side * (hair is null ? .012f : .052f), 0, .011f);
            var mount = Joint(_head, at, pinSlot);
            mount.EulerAngles = new(0, side * .56f, 0);
            Bead(mount, default, new(.151f, .011f, .013f), Gold, side * .53f);
            if (pin.Shape == "camellia") Flower(mount, default, .042f, Dye(pin));
            else Bead(mount, default, new(.047f, .089f, .04f), Dye(pin), -side * .65f);
            var tassel = Joint(mount, new(.054f * side, -.026f, 0));
            Bead(tassel, new(0, -.083f, 0), new(.006f, .092f, .006f), Gold);
            Bead(tassel, new(0, -.185f, 0), new(.02f, .041f, .022f), Dye(pin));
            _pose.Add(p => tassel.EulerAngles = new(-.58f * p.Weight("bow"), 0,
                -.1f * p.Weight("wave") + .23f * p.Weight("listen") + .065f * p.Breath));
        }
    }

    private void HairCap(Part part)
    {
        uint color = Dye(part);
        var cap = new FigureSurface();
        int[]? above = null;
        const int hairColumns = 96, hairRows = 32;
        for (int i = 1; i <= hairRows; i++)
        {
            float t = i / (float)hairRows;
            var loop = cap.Loop(hairColumns, a =>
            {
                float bottom = -.041f + .185f * Cos(a) + .02f * Sin(4 * a);
                float y = float.Lerp(Pole, bottom, t * t);
                var point = SkullPoint(y, a);
                float lift = i == hairRows ? -.004f : .044f + .007f * t * Cos(16 * a);
                return point + new Vector3(lift * Sin(a) * t, lift * (1 - t), lift * Cos(a) * t);
            }, color);
            if (above is null) cap.Cap(loop, new(0, Pole + .044f, -.05f), true, color);
            else cap.Join(loop, above);
            above = loop;
        }
        var hair = Mount(_head, cap, "head.hair", true);
        foreach (int side in Sides)
        {
            if (part.Shape == "buns")
            {
                var bun = Joint(hair, new(side * .218f, .285f, -.138f));
                Bead(bun, default, new(.157f, .16f, .16f), color);
                Bead(bun, default, new(.16f, .027f, .164f), Gold, .41f * side);
            }
            else
            {
                var strands = Joint(hair, new(side * .111f, .025f, -.309f));
                Bead(strands, new(0, -.414f, -.062f), new(.182f, .602f, .111f), color, side * .039f);
                _pose.Add(p => strands.EulerAngles = new(.19f - .46f * p.Weight("bow"), 0,
                    .19f * p.Weight("listen") - .085f * p.Weight("wave")));
            }
        }
    }
}

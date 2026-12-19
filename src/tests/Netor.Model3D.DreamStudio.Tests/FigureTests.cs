using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class FigureTests
{
    private const float Tolerance = .0001f;
    private readonly StudioPackage _pack = PackageCodec.Defaults();

    private Figure Build(Character actor) => new(actor, Wardrobe.Bind(_pack.Parts, actor.Wear));

    private static Mesh MeshOf(Figure figure, string name) => (Mesh)figure.Root.Find(name)!;

    private static Vector3[] Points(Figure figure, string name)
    {
        var mesh = MeshOf(figure, name);
        var positions = mesh.Geometry.GetAttribute(BufferGeometry.Position)!;
        return Enumerable.Range(0, positions.Count).Select(i => mesh.LocalToWorld(positions.GetVector3(i))).ToArray();
    }

    private static Vector3 At(Figure figure, string name) => figure.Root.Find(name)!.WorldPosition;

    [TestMethod]
    public void EmptyWear_DefaultCharacterHasOnlyUnpaintedPlaster()
    {
        {
            var actor = _pack.Character;
            using var figure = Build(actor);
            var skin = MeshOf(figure, "body").Material;
            // 有默认皮肤贴图时走 StandardMaterial；缺图时回退 PhongMaterial。两种路径都要求素模无顶点色、可见、材质统一。
            if (skin is PhongMaterial plaster)
            {
                Assert.IsFalse(plaster.VertexColors);
                var color = plaster.Color.ToVector3();
                Assert.IsGreaterThan(.4f, color.X);
                Assert.AreEqual(color.X, color.Y);
                Assert.AreEqual(color.X, color.Z);
            }
            else
            {
                var standard = (StandardMaterial)skin;
                Assert.IsNotNull(standard.Map);
                Assert.IsFalse(standard.VertexColors);
                Assert.AreEqual(0f, standard.Metalness, 1e-4f);
            }
            figure.Root.Traverse(node =>
            {
                if (node is not Mesh mesh) return;
                // 眼球使用独立眼材质（有贴图为 Standard，缺图回退 Phong）；其余裸模网格共用皮肤材质。
                if (mesh.Name?.StartsWith("eye", StringComparison.Ordinal) == true)
                    Assert.IsTrue(mesh.Material is StandardMaterial or PhongMaterial);
                else
                    Assert.AreSame(skin, mesh.Material);
                // 眼球用顶点色区分黑眼珠与眼白，其余裸模网格不带顶点色。
                if (mesh.Name?.StartsWith("eye", StringComparison.Ordinal) != true)
                    Assert.IsFalse(mesh.Geometry.HasAttribute(BufferGeometry.Color));
                Assert.IsTrue(mesh.Visible);
            });
            foreach (var slot in _pack.Parts.SelectMany(p => p.Slots)) Assert.IsNull(figure.Root.Find(slot), slot);
        }
    }

    [TestMethod]
    public void SelectEachPart_OnlyOccupiedSlotsAppearAndBodyIsUnchanged()
    {
        var actor = _pack.Character;
        using var bare = Build(actor);
        var positions = Points(bare, "body");
        foreach (var part in _pack.Parts)
        {
            using var figure = Build(actor with { Wear = [part.Id] });
            foreach (var slot in _pack.Parts.SelectMany(p => p.Slots).Distinct())
                Assert.AreEqual(part.Slots.Contains(slot), figure.Root.Find(slot) is not null, $"{part.Id}: {slot}");
            CollectionAssert.AreEqual(positions, Points(figure, "body"), part.Id);
            Assert.AreEqual(0, Points(figure, "body").Min(p => p.Y), Tolerance);
        }
    }

    [TestMethod]
    public void SwapSleeves_At810PreservesOppositeMeshAndFreesRemovedGeometry()
    {
        var player = new Playback();
        player.Seek(_pack.Clips.Single(c => c.Id == "wave"), 810);
        var actor = _pack.Character;
        using var figure = Build(actor);
        figure.Pose(player);
        var wrist = At(figure, "wrist.L");
        var pose = Points(figure, "body");
        Assert.IsGreaterThan(At(figure, "shoulder.L").Y, wrist.Y);
        Assert.IsLessThan(At(figure, "shoulder.R").Y, At(figure, "wrist.R").Y);
        void Swap(params string[] ids)
        {
            var slots = Wardrobe.Bind(_pack.Parts, ids);
            Assert.IsTrue(figure.TrySleeves(actor with { Wear = ids }, slots));
        }
        Swap("wide-r");
        var right = MeshOf(figure, "arm.sleeve.R");
        for (int i = 0; i < 20; i++)
        {
            string[] wear = [i % 2 == 0 ? "wide-l" : "slim-l", "wide-r"];
            Swap(wear);
            var sleeve = MeshOf(figure, "arm.sleeve.L");
            Assert.IsFalse(sleeve.Geometry.IsDisposed);
            using var expected = Build(actor with { Wear = wear });
            expected.Pose(player);
            CollectionAssert.AreEqual(Points(expected, "arm.sleeve.L"), Points(figure, "arm.sleeve.L"));
            Swap("wide-r");
            figure.Pose(player);
            Assert.IsTrue(sleeve.Geometry.IsDisposed);
            Assert.IsNull(figure.Root.Find("arm.sleeve.L"));
            Assert.AreSame(right, MeshOf(figure, "arm.sleeve.R"));
            Assert.IsFalse(right.Geometry.IsDisposed);
            Assert.AreEqual(wrist, At(figure, "wrist.L"));
        }
        Swap();
        Assert.IsTrue(right.Geometry.IsDisposed);
        CollectionAssert.AreEqual(pose, Points(figure, "body"));
        Assert.AreEqual(810, player.Milliseconds);
        Assert.IsFalse(figure.TrySleeves(actor.Resize("upperArmLength", 1.02), []));
        Assert.IsFalse(figure.TrySleeves(actor, Wardrobe.Bind(_pack.Parts, ["red-top"])));
    }

    [TestMethod]
    public void Standing_DefaultMeshMatchesScaleAndAdultLandmarks()
    {
        using var figure = Build(_pack.Character);
        var body = Points(figure, "body");
        var head = Points(figure, "face");
        float height = head.Max(p => p.Y);
        Assert.AreEqual(Vector3.Zero, figure.Root.Position);
        Assert.AreEqual(5.6f, height, Tolerance);
        Assert.AreEqual(168, height * CharacterRig.CentimetersPerUnit, Tolerance);
        Assert.AreEqual(7.5f, height / (height - head.Min(p => p.Y)), Tolerance);
        Assert.AreEqual(3.4f, At(figure, "waist").Y, Tolerance);
        float shoulder = body.Where(p => p.Y > 4.28f).Max(p => p.X);
        Assert.IsInRange(.60f, .72f, shoulder);
        Assert.IsInRange(2.68f, 2.86f, At(figure, "wrist.L").Y);
        float fingertips = body.Where(p => p.X > .66f).Min(p => p.Y);
        Assert.IsInRange(2.05f, 2.30f, fingertips);
    }

    [TestMethod]
    public void Resize_AllExtremesKeepBothSolesGroundedAndMatchCentimeters()
    {
        foreach (bool high in new[] { true, false })
        {
            var actor = _pack.Character;
            foreach (string key in PackageRules.Dimensions)
            {
                var range = PackageRules.Range(key);
                actor = actor.Resize(key, high ? range.Max : range.Min);
            }
            using var figure = Build(actor);
            var body = Points(figure, "body");
            foreach (int side in new[] { 1, -1 })
            {
                var foot = body.Where(p => p.X * side > 0 && p.Y < .25f).ToArray();
                Assert.AreEqual(0, foot.Where(p => p.Z < 0).Min(p => p.Y), Tolerance);
                Assert.AreEqual(0, foot.Where(p => p.Z > .3f).Min(p => p.Y), Tolerance);
            }
            Assert.AreEqual(168 * actor.Size("height"), 30 * Points(figure, "face").Max(p => p.Y), Tolerance);
        }
    }

    [TestMethod]
    public void Pose_BentAndRaisedArmsKeepCuffsAndJointLengthsAfterResizing()
    {
        var actor = _pack.Character.Resize("upperArmLength", .88).Resize("forearmLength", 1.16)
            .Resize("shoulderWidth", .86).Resize("height", 1.08) with { Wear = ["slim-l", "jade-l", "fan-l"] };
        var rig = new CharacterRig(actor);
        using var figure = Build(actor);
        var player = new Playback();
        foreach (var clip in _pack.Clips)
        {
            foreach (var key in clip.Tracks[0].Keys)
            {
                player.Seek(clip, key[0]);
                figure.Pose(player);
                var wrist = At(figure, "wrist.L");
                var elbow = At(figure, "elbow.L");
                Assert.AreEqual(rig.UpperArm * rig.Scale, Vector3.Distance(elbow, At(figure, "shoulder.L")), Tolerance);
                Assert.AreEqual(rig.Forearm * rig.Scale, Vector3.Distance(wrist, elbow), Tolerance);
                Assert.IsLessThan(.18f, Points(figure, "arm.sleeve.L").Min(p => Vector3.Distance(p, wrist)));
                Assert.IsLessThan(.12f, Points(figure, "hand.wrist.L").Min(p => Vector3.Distance(p, wrist)));
                Assert.IsLessThan(.38f, Vector3.Distance(wrist, At(figure, "hand.held.L")));
                var body = Points(figure, "body");
                Assert.AreEqual(figure.Root.Position.Y, body.Min(p => p.Y), Tolerance);
                Assert.IsLessThan(.10f, body.Min(p => Vector3.Distance(p, wrist)));
            }
        }
        var initial = Points(figure, "face");
        player.Preview["smile"] = 1;
        figure.Pose(player);
        CollectionAssert.AreNotEqual(initial, Points(figure, "face"));
        player.Stop();
        figure.Pose(player);
        CollectionAssert.AreEqual(initial, Points(figure, "face"));
    }

    [TestMethod]
    [DataRow("snow")]
    [DataRow("moon")]
    [DataRow("garden")]
    public void Outfit_ScaledAndAnimatedTracksWaistBothCuffsAndFeet(string id)
    {
        var wear = _pack.Outfits.Single(o => o.Id == id).Wear;
        var actor = _pack.Character.Resize("torsoLength", 1.15).Resize("waistWidth", .87)
            .Resize("forearmLength", 1.13).Resize("footLength", .88) with { Wear = wear };
        using var figure = Build(actor);
        var player = new Playback();
        foreach (var (clip, ms) in new[] { ("wave", 810), ("bow", 1200), ("hop", 550) })
        {
            player.Seek(_pack.Clips.Single(c => c.Id == clip), ms);
            figure.Pose(player);
            var belt = Points(figure, "waist.belt");
            var waist = At(figure, "waist");
            Assert.IsLessThan(.06f, Vector3.Distance(waist, belt.Aggregate(Vector3.Zero, (a, b) => a + b) / belt.Length));
            foreach (string suffix in new[] { ".L", ".R" })
            {
                var wrist = At(figure, "wrist" + suffix);
                var cuff = Points(figure, "arm.sleeve" + suffix);
                Assert.IsLessThan(.21f, cuff.Min(p => Vector3.Distance(p, wrist)), clip);
                var foot = At(figure, "sole" + suffix);
                var shoe = Points(figure, "shoe" + suffix);
                Assert.AreEqual(foot.Y, shoe.Min(p => p.Y), Tolerance);
                Assert.IsLessThan(.15f, shoe.Min(p => Vector3.Distance(p, foot)));
            }
        }
        player.Stop();
        figure.Pose(player);
        using var bare = Build(actor with { Wear = [] });
        CollectionAssert.AreEqual(Points(bare, "body"), Points(figure, "body"));
    }

    [TestMethod]
    public void Body_SharesAllEdgesAcrossPelvisShouldersAndWrists()
    {
        using var figure = Build(_pack.Character);
        var geometry = MeshOf(figure, "body").Geometry;
        var edges = new HashSet<(int From, int To)>();
        for (int i = 0; i < geometry.IndexCount; i += 3)
        {
            int a = geometry.GetIndex(i), b = geometry.GetIndex(i + 1), c = geometry.GetIndex(i + 2);
            Assert.IsTrue(edges.Add((a, b)) && edges.Add((b, c)) && edges.Add((c, a)));
        }
        foreach (var (from, to) in edges) Assert.IsTrue(edges.Contains((to, from)), $"{from} - {to}");
    }
}

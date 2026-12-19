using System.Diagnostics;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class FigureDetailTests
{
    private readonly StudioPackage _pack = PackageCodec.Defaults();

    public TestContext TestContext { get; set; } = null!;

    private Figure Build(Character actor, BodyProfile? body = null) =>
        new(actor, Wardrobe.Bind(_pack.Parts, actor.Wear), body);

    private static Mesh MeshOf(Figure figure, string name) => (Mesh)figure.Root.Find(name)!;

    private static int CountUniqueVertices(Figure figure)
    {
        var seen = new HashSet<BufferGeometry>(ReferenceEqualityComparer.Instance);
        int total = 0;
        figure.Root.Traverse(node =>
        {
            if (node is not Mesh mesh) return;
            if (!seen.Add(mesh.Geometry)) return;
            total += mesh.Geometry.GetAttribute(BufferGeometry.Position)!.Count;
        });
        return total;
    }

    private static int CountInstancedVertices(Figure figure)
    {
        int total = 0;
        figure.Root.Traverse(node =>
        {
            if (node is not Mesh mesh) return;
            total += mesh.Geometry.GetAttribute(BufferGeometry.Position)!.Count;
        });
        return total;
    }

    private static void AssertClosedManifold(BufferGeometry geometry, string name)
    {
        var edges = new HashSet<(int From, int To)>();
        for (int i = 0; i < geometry.IndexCount; i += 3)
        {
            int a = geometry.GetIndex(i), b = geometry.GetIndex(i + 1), c = geometry.GetIndex(i + 2);
            Assert.IsTrue(edges.Add((a, b)) && edges.Add((b, c)) && edges.Add((c, a)),
                $"Duplicate directed edge in {name}");
        }
        foreach (var (from, to) in edges)
            Assert.IsTrue(edges.Contains((to, from)), $"Open boundary edge {from}->{to} in {name}");
    }

    private static float SignedVolume(BufferGeometry geometry)
    {
        var pos = geometry.GetAttribute(BufferGeometry.Position)!;
        double sum = 0;
        for (int i = 0; i < geometry.IndexCount; i += 3)
        {
            var a = pos.GetVector3(geometry.GetIndex(i));
            var b = pos.GetVector3(geometry.GetIndex(i + 1));
            var c = pos.GetVector3(geometry.GetIndex(i + 2));
            sum += Vector3.Dot(a, Vector3.Cross(b, c));
        }
        return (float)(sum / 6.0);
    }

    private string[] HeaviestWear()
    {
        // 选取覆盖最多槽位、顶点数最重的全套搭配（逐槽挑最重件，并对比默认套装取最大值）。
        string[] bestWear = [];
        int bestVertices = 0;
        foreach (var outfit in _pack.Outfits)
        {
            using var fig = Build(_pack.Character with { Wear = outfit.Wear });
            int verts = CountUniqueVertices(fig);
            if (verts > bestVertices)
            {
                bestVertices = verts;
                bestWear = outfit.Wear;
            }
        }

        // 构造贪心全槽最重组合（每个不冲突槽位选最重单件）。
        var chosen = new List<string>();
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in _pack.Parts.GroupBy(p => string.Join(",", p.Slots.OrderBy(s => s))))
        {
            Part? heaviest = null;
            int maxPartVerts = -1;
            foreach (var part in group)
            {
                if (part.Slots.Any(occupied.Contains)) continue;
                using var fig = Build(_pack.Character with { Wear = [part.Id] });
                int verts = CountUniqueVertices(fig);
                if (verts > maxPartVerts)
                {
                    maxPartVerts = verts;
                    heaviest = part;
                }
            }
            if (heaviest is not null)
            {
                chosen.Add(heaviest.Id);
                foreach (var s in heaviest.Slots) occupied.Add(s);
            }
        }

        using var full = Build(_pack.Character with { Wear = [.. chosen] });
        if (CountUniqueVertices(full) > bestVertices)
            bestWear = [.. chosen];

        return bestWear;
    }

    [TestMethod]
    public void V17_VertexBudgets_MatchContractSection4()
    {
        using var bare = Build(_pack.Character);
        int bodyVertices = MeshOf(bare, "body").Geometry.GetAttribute(BufferGeometry.Position)!.Count;
        int faceVertices = MeshOf(bare, "face").Geometry.GetAttribute(BufferGeometry.Position)!.Count;

        string[] heaviestWear = HeaviestWear();
        using var heavy = Build(_pack.Character with { Wear = heaviestWear });
        int hairVertices = MeshOf(heavy, "head.hair").Geometry.GetAttribute(BufferGeometry.Position)!.Count;
        int uniqueTotal = CountUniqueVertices(heavy);
        int instancedTotal = CountInstancedVertices(heavy);

        TestContext.WriteLine($"[V17] Body vertices: {bodyVertices} (target 12,000-18,000)");
        TestContext.WriteLine($"[V17] Face vertices: {faceVertices} (target >= 30,000, 192x160=30,530)");
        TestContext.WriteLine($"[V17] Hair cap vertices: {hairVertices} (96x32+1=3,073)");
        TestContext.WriteLine($"[V17] Heaviest wear: [{string.Join(", ", heaviestWear)}]");
        TestContext.WriteLine($"[V17] Scene unique vertices: {uniqueTotal}, instanced vertices: {instancedTotal} (budget <= 80,000)");

        Assert.IsInRange(12_000, 18_000, bodyVertices, $"Body vertices {bodyVertices} out of [12000, 18000].");
        Assert.IsGreaterThanOrEqualTo(30_000, faceVertices, $"Face vertices {faceVertices} < 30000.");
        Assert.AreEqual(96 * 32 + 1, hairVertices, "Hair cap should be 96x32 + pole.");
        Assert.IsLessThanOrEqualTo(80_000, uniqueTotal, $"Scene unique vertices {uniqueTotal} > 80000.");
    }

    [TestMethod]
    public void V17_AllMeshes_HaveValidFiniteVerticesNormalsAndIndices()
    {
        string[] heaviestWear = HeaviestWear();
        using var figure = Build(_pack.Character with { Wear = heaviestWear });
        var player = new Playback();
        player.Seek(_pack.Clips.Single(c => c.Id == "wave"), 810);
        player.Preview["smile"] = 0.8f;
        player.Preview["blink"] = 0.5f;
        figure.Pose(player);

        int meshCount = 0;
        figure.Root.Traverse(node =>
        {
            if (node is not Mesh mesh) return;
            meshCount++;
            var geometry = mesh.Geometry;
            var pos = geometry.GetAttribute(BufferGeometry.Position);
            var nrm = geometry.GetAttribute(BufferGeometry.Normal);
            Assert.IsNotNull(pos, $"Missing positions on {mesh.Name}");
            Assert.IsNotNull(nrm, $"Missing normals on {mesh.Name}");
            Assert.AreEqual(pos.Count, nrm.Count, $"Position/normal count mismatch on {mesh.Name}");
            Assert.IsGreaterThan(0, pos.Count, $"Empty mesh {mesh.Name}");

            for (int i = 0; i < pos.Count; i++)
            {
                var p = pos.GetVector3(i);
                var n = nrm.GetVector3(i);
                Assert.IsTrue(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z),
                    $"Non-finite position at {mesh.Name}[{i}]: {p}");
                Assert.IsTrue(float.IsFinite(n.X) && float.IsFinite(n.Y) && float.IsFinite(n.Z),
                    $"Non-finite normal at {mesh.Name}[{i}]: {n}");
                float nLen = n.Length();
                Assert.IsInRange(0.95f, 1.05f, nLen,
                    $"Unnormalized normal at {mesh.Name}[{i}]: len={nLen}");
            }

            Assert.AreEqual(0, geometry.IndexCount % 3, $"Index count not multiple of 3 on {mesh.Name}");
            Assert.IsGreaterThan(0, geometry.IndexCount, $"No triangles on {mesh.Name}");
            for (int i = 0; i < geometry.IndexCount; i += 3)
            {
                int a = geometry.GetIndex(i);
                int b = geometry.GetIndex(i + 1);
                int c = geometry.GetIndex(i + 2);
                Assert.IsInRange(0, pos.Count - 1, a, $"Index out of bounds on {mesh.Name}");
                Assert.IsInRange(0, pos.Count - 1, b, $"Index out of bounds on {mesh.Name}");
                Assert.IsInRange(0, pos.Count - 1, c, $"Index out of bounds on {mesh.Name}");
                Assert.IsTrue(a != b && b != c && c != a,
                    $"Degenerate index triangle ({a},{b},{c}) on {mesh.Name}");
            }
        });
        Assert.IsGreaterThan(5, meshCount);
    }

    [TestMethod]
    public void V17_SkinningAndNormals_200FramesAverageUnder8Ms()
    {
        string[] heaviestWear = HeaviestWear();
        using var figure = Build(_pack.Character with { Wear = heaviestWear });
        var clip = _pack.Clips.Single(c => c.Id == "wave");
        var player = new Playback();

        // 预热 JIT，避免冷启动干扰帧耗时测量。
        for (int i = 0; i < 20; i++)
        {
            player.Seek(clip, (i * 37) % clip.DurationMs);
            figure.Pose(player);
        }

        const int frames = 200;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
        {
            // 每帧变化时间戳，确保触发完整骨骼矩阵、全部蒙皮与法线重算（不命中 _lastPose 缓存）。
            player.Seek(clip, (i * 19 + 1) % clip.DurationMs);
            figure.Pose(player);
        }
        sw.Stop();

        double avgMs = sw.Elapsed.TotalMilliseconds / frames;
        TestContext.WriteLine($"[V17] 200 frames skinning+normals total: {sw.Elapsed.TotalMilliseconds:F2} ms, avg: {avgMs:F3} ms/frame (budget <= 8.0 ms)");
        Assert.IsLessThan(8.0, avgMs, $"Average frame skinning+normals {avgMs:F3} ms exceeded 8.0 ms budget.");
    }

    [TestMethod]
    public void SculptDefaults_GeneratesDetailedEarsEyesAndBareToesAsClosedManifolds()
    {
        using var bare = Build(_pack.Character);
        foreach (string suffix in new[] { ".L", ".R" })
        {
            var ear = MeshOf(bare, "ear.mesh" + suffix);
            var eye = MeshOf(bare, "eye" + suffix);
            var toes = MeshOf(bare, "toes" + suffix);

            AssertClosedManifold(ear.Geometry, ear.Name);
            AssertClosedManifold(eye.Geometry, eye.Name);
            AssertClosedManifold(toes.Geometry, toes.Name);

            // 裸足脚趾必须全部落地（Y >= 0）。
            var toePos = toes.Geometry.GetAttribute(BufferGeometry.Position)!;
            for (int i = 0; i < toePos.Count; i++)
            {
                var p = toes.LocalToWorld(toePos.GetVector3(i));
                Assert.IsGreaterThanOrEqualTo(-0.0005f, p.Y, $"Toe vertex below ground: {p}");
            }
        }

        // 穿鞋或穿袜时隐藏裸足五趾，防止穿模。
        using var shod = Build(_pack.Character with { Wear = ["boots-l", "long-r"] });
        Assert.IsNull(shod.Root.Find("toes.L"), "Wearing boots-l should suppress bare toes.L");
        Assert.IsNull(shod.Root.Find("toes.R"), "Wearing long-r should suppress bare toes.R");

        // 关闭开关时按预期回退。
        var legacySculpt = BodyProfile.Defaults() with
        {
            Sculpt = BodyProfile.Defaults().Sculpt with
            {
                DetailedEars = false,
                DetailedEyes = false,
                DetailedToes = false
            }
        };
        using var simple = Build(_pack.Character, legacySculpt);
        Assert.IsNull(simple.Root.Find("ear.mesh.L"));
        Assert.IsNull(simple.Root.Find("eye.L"));
        Assert.IsNull(simple.Root.Find("toes.L"));
    }

    [TestMethod]
    public void SculptParameters_DriveBustShoulderHipFingerAndElbowGeometry()
    {
        var defaults = BodyProfile.Defaults();
        var altered = defaults with
        {
            Sculpt = defaults.Sculpt with
            {
                BustFullness = 1.6f,
                ShoulderRoundness = 1.8f,
                HipSmoothness = 1.8f,
                GluteFullness = 1.6f,
                FingerCurl = 0.5f,
                ElbowRelax = 0.55f
            }
        };

        using var figA = Build(_pack.Character, defaults);
        using var figB = Build(_pack.Character, altered);

        var posA = MeshOf(figA, "body").Geometry.GetAttribute(BufferGeometry.Position)!;
        var posB = MeshOf(figB, "body").Geometry.GetAttribute(BufferGeometry.Position)!;
        Assert.AreEqual(posA.Count, posB.Count);

        float maxDiff = 0f;
        for (int i = 0; i < posA.Count; i++)
            maxDiff = MathF.Max(maxDiff, Vector3.Distance(posA.GetVector3(i), posB.GetVector3(i)));
        Assert.IsGreaterThan(0.05f, maxDiff, $"Sculpt params should visibly deform body geometry (maxDiff={maxDiff}).");

        // 验证头颅额头与头顶区域无剧烈二阶导梯田跳变（PCHIP 平滑性检查）。
        var facePos = MeshOf(figA, "face").Geometry.GetAttribute(BufferGeometry.Position)!;
        // 取背面中线（每环第 96 列，192 列正背对）沿 Y 的最大相邻 Z 二阶差分，应极小且平滑。
        float maxSecondDiff = 0f;
        const int cols = 192;
        for (int row = 20; row < 140; row++)
        {
            float z0 = facePos.GetVector3((row - 1) * cols + 96).Z;
            float z1 = facePos.GetVector3(row * cols + 96).Z;
            float z2 = facePos.GetVector3((row + 1) * cols + 96).Z;
            maxSecondDiff = MathF.Max(maxSecondDiff, MathF.Abs(z2 - 2f * z1 + z0));
        }
        Assert.IsLessThan(0.002f, maxSecondDiff, $"Skull back centerline has terrace kink: maxSecondDiff={maxSecondDiff}");
    }

    [TestMethod]
    public void EarsAndToes_AreClosedOutwardManifoldsWithCorrectToeMedialLateralOrder()
    {
        using var bare = Build(_pack.Character);
        var rig = new CharacterRig(_pack.Character);

        foreach (int side in new[] { 1, -1 })
        {
            string suffix = side > 0 ? ".L" : ".R";
            var ear = MeshOf(bare, "ear.mesh" + suffix);
            var toes = MeshOf(bare, "toes" + suffix);

            AssertClosedManifold(ear.Geometry, ear.Name);
            AssertClosedManifold(toes.Geometry, toes.Name);

            float earVolume = SignedVolume(ear.Geometry);
            float toesVolume = SignedVolume(toes.Geometry);
            Assert.IsGreaterThan(0f, earVolume, $"{ear.Name} signed volume must be > 0 (outward normals), actual={earVolume}");
            Assert.IsGreaterThan(0f, toesVolume, $"{toes.Name} signed volume must be > 0 (outward normals), actual={toesVolume}");

            // 大脚趾（digit 0）严格位于内侧，小脚趾（digit 4）严格位于外侧：|bigToe.X| < |littleToe.X| 且同侧符号一致。
            var bigToe = rig.ToePoint(side, 0);
            var littleToe = rig.ToePoint(side, 4);
            Assert.AreEqual(side, MathF.Sign(bigToe.X), $"Big toe {suffix} should stay on side {side}.");
            Assert.AreEqual(side, MathF.Sign(littleToe.X), $"Little toe {suffix} should stay on side {side}.");
            Assert.IsLessThan(MathF.Abs(littleToe.X), MathF.Abs(bigToe.X),
                $"Big toe ({bigToe.X}) must be closer to midline than little toe ({littleToe.X}) on {suffix}.");
        }
    }

    [TestMethod]
    public void BustSizeSlider_IncreasesAnteriorBustProjectionWithoutWideningRibcageSides()
    {
        var smallActor = _pack.Character.Resize("bustSize", 0.70);
        var largeActor = _pack.Character.Resize("bustSize", 1.40);
        using var smallFig = Build(smallActor);
        using var largeFig = Build(largeActor);

        var smallPos = MeshOf(smallFig, "body").Geometry.GetAttribute(BufferGeometry.Position)!;
        var largePos = MeshOf(largeFig, "body").Geometry.GetAttribute(BufferGeometry.Position)!;
        Assert.AreEqual(smallPos.Count, largePos.Count);

        var rig = new CharacterRig(_pack.Character);
        float bustYMin = rig.Waist + rig.Torso * .35f;
        float bustYMax = rig.Waist + rig.Torso * .65f;

        float smallFrontMaxZ = float.NegativeInfinity;
        float largeFrontMaxZ = float.NegativeInfinity;
        float smallRibMaxX = float.NegativeInfinity;
        float largeRibMaxX = float.NegativeInfinity;

        for (int i = 0; i < smallPos.Count; i++)
        {
            var ps = smallPos.GetVector3(i);
            var pl = largePos.GetVector3(i);
            if (ps.Y < bustYMin || ps.Y > bustYMax) continue;

            // 前胸双峰区域（正面 Z > 0.10 且 |X| < 0.35）
            if (ps.Z > 0.10f && MathF.Abs(ps.X) < 0.35f)
            {
                smallFrontMaxZ = MathF.Max(smallFrontMaxZ, ps.Z);
                largeFrontMaxZ = MathF.Max(largeFrontMaxZ, pl.Z);
            }

            // 胸廓最外侧腋下附近（|Z| < 0.08，仅在躯干宽度范围内排除双臂顶点）
            if (MathF.Abs(ps.Z) < 0.08f && MathF.Abs(ps.X) < rig.Shoulder + 0.08f)
            {
                smallRibMaxX = MathF.Max(smallRibMaxX, MathF.Abs(ps.X));
                largeRibMaxX = MathF.Max(largeRibMaxX, MathF.Abs(pl.X));
            }
        }

        float deltaZ = largeFrontMaxZ - smallFrontMaxZ;
        float deltaRibX = MathF.Abs(largeRibMaxX - smallRibMaxX);
        TestContext.WriteLine($"[BustSize 0.7->1.4] frontMaxZ: {smallFrontMaxZ:F4} -> {largeFrontMaxZ:F4} (delta={deltaZ:F4}), ribMaxX diff={deltaRibX:F5}");

        Assert.IsGreaterThan(0.03f, deltaZ, $"bustSize 0.7->1.4 should visibly increase anterior bust projection (deltaZ={deltaZ:F4}).");
        Assert.IsLessThan(0.005f, deltaRibX, $"bustSize should not widen lateral ribcage sides (deltaRibX={deltaRibX:F5}).");
    }
}

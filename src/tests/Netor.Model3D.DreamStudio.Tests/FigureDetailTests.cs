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
    public void Nose_OpeningFacesDownAndRetainsASeparateCentralColumn()
    {
        using var figure = Build(_pack.Character);
        var face = MeshOf(figure, "face").Geometry;
        var points = face.GetAttribute(BufferGeometry.Position)!;
        var normals = face.GetAttribute(BufferGeometry.Normal)!;
        int Nearest(float x, float y) => Enumerable.Range(0, points.Count)
            .Where(i => points.GetVector3(i).Z > .20f)
            .MinBy(i => Vector2.DistanceSquared(new(points.GetVector3(i).X, points.GetVector3(i).Y), new(x, y)));

        float column = points.GetVector3(Nearest(0, -.154f)).Z;
        foreach (int side in new[] { -1, 1 })
        {
            float x = side * .021f;
            int entry = Nearest(x, -.154f);
            var wall = normals.GetVector3(entry);
            Assert.IsTrue(wall.Y < -.90f && wall.Z > 0f, $"孔口朝向异常：{wall}");
            Assert.IsGreaterThan(.008f, column - points.GetVector3(entry).Z);
            Assert.IsLessThan(-.40f, normals.GetVector3(Nearest(x, -.162f)).Y);
        }
    }

    [TestMethod]
    public void Nose_HasTwoSeparatedVisibleReliefNostrils()
    {
        using var figure = Build(_pack.Character);
        var points = MeshOf(figure, "face").Geometry.GetAttribute(BufferGeometry.Position)!;
        foreach (float center in new[] { -.024f, .024f })
        {
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < points.Count; i++)
            {
                var p = points.GetVector3(i);
                if (p.Y is < -.164f or > -.144f || MathF.Abs(p.X) < .010f) continue;
                nearest = MathF.Min(nearest, MathF.Abs(p.X - center));
            }
            Assert.IsLessThan(.0035f, nearest, $"Nostril surface samples must cover x={center}.");
        }
    }

    [TestMethod]
    public void Smile_LiftsNoseWingsWithoutDriftingAfterRelease()
    {
        using var figure = Build(_pack.Character);
        var points = MeshOf(figure, "face").Geometry.GetAttribute(BufferGeometry.Position)!;
        var player = new Playback();
        figure.Pose(player);
        int index = Enumerable.Range(0, points.Count).MinBy(i =>
            System.Numerics.Vector3.DistanceSquared(points.GetVector3(i), new(.036f, -.142f, .26f)));
        var rest = points.GetVector3(index);
        player.Preview["smile"] = 1f;
        figure.Pose(player);
        float lift = points.GetVector3(index).Y - rest.Y;
        Assert.IsTrue(lift > 0f && lift < .004f);
        player.Preview["smile"] = 0f;
        figure.Pose(player);
        Assert.AreEqual(rest, points.GetVector3(index));
    }

    [TestMethod]
    public void Smile_KeepsLipCornersLevelBeyondMouthAndResetsMakeup()
    {
        using var textures = new TextureStore();
        var sample = UvLayout.ExportOrientationTestPng(512);
        Assert.IsTrue(textures.RegisterMemoryPng("lip", sample));
        Assert.IsTrue(textures.RegisterMemoryPng("brow_lash", sample));
        using var figure = new Figure(_pack.Character, [], textures: textures);
        var player = new Playback();
        var lips = MeshOf(figure, "makeup.lip").Geometry;
        var positions = lips.GetAttribute(BufferGeometry.Position)!;
        var uv = lips.GetAttribute(BufferGeometry.Uv)!.FloatData;
        var lashes = MeshOf(figure, "makeup.brow_lash").Geometry.GetAttribute(BufferGeometry.Uv)!.FloatData;
        float[] initialUv = [.. uv];
        float[] initialLashes = [.. lashes];
        float[] initialPositions = [.. positions.FloatData];
        int center = Enumerable.Range(0, positions.Count).MinBy(i =>
            MathF.Abs(positions.GetVector3(i).Y + .225f) + MathF.Abs(positions.GetVector3(i).X));
        float row = positions.GetVector3(center).Y;
        var corners = Enumerable.Range(0, positions.Count).Where(i =>
            MathF.Abs(positions.GetVector3(i).Y - row) < 1e-6f &&
            MathF.Abs(positions.GetVector3(i).X) is > .09f and < .108f).ToArray();
        Assert.IsTrue(corners.Any(i => positions.GetVector3(i).X < 0));
        Assert.IsTrue(corners.Any(i => positions.GetVector3(i).X > 0));

        player.Preview["smile"] = 1;
        figure.Pose(player);
        CollectionAssert.AreNotEqual(initialLashes, lashes);
        CollectionAssert.AreNotEqual(initialPositions, positions.FloatData);
        foreach (int i in corners)
        {
            float lift = (uv[2 * center + 1] - uv[2 * i + 1]) * .167f * .925f;
            Assert.AreEqual(.017f, lift, 1e-5f);
        }

        player.Preview["blink"] = 1;
        figure.Pose(player);
        float[] smilingClosed = [.. lashes];
        player.Preview["smile"] = 0;
        figure.Pose(player);
        CollectionAssert.AreEqual(smilingClosed, lashes);
        player.Stop();
        figure.Pose(player);
        CollectionAssert.AreEqual(initialUv, uv);
        CollectionAssert.AreEqual(initialPositions, positions.FloatData);
        CollectionAssert.AreEqual(initialLashes, lashes);
    }

    [TestMethod]
    [DataRow(0f)]
    [DataRow(1f)]
    public void Blink_CoversBothCorneasAndExposesOnlyTheOpening(float smile)
    {
        using var figure = Build(_pack.Character);
        var player = new Playback();
        player.Preview["smile"] = smile;
        var face = MeshOf(figure, "face").Geometry;
        var points = face.GetAttribute(BufferGeometry.Position)!;
        var indices = (uint[])face.Index!;
        foreach (float blink in new[] { 0f, .5f, 1f })
        {
            player.Preview["blink"] = blink;
            figure.Pose(player);
            foreach (string name in new[] { "eye.L", "eye.R" })
            {
                var eye = MeshOf(figure, name).Geometry.GetAttribute(BufferGeometry.Position)!;
                int exposed = 0;
                for (int j = 0; j < eye.Count; j++)
                {
                    var q = eye.GetVector3(j);
                    float front = float.NegativeInfinity;
                    for (int k = 0; k < indices.Length; k += 3)
                    {
                        var a = points.GetVector3((int)indices[k]);
                        if (MathF.Abs(a.Y - q.Y) > .03f) continue;
                        var b = points.GetVector3((int)indices[k + 1]) - a;
                        var c = points.GetVector3((int)indices[k + 2]) - a;
                        float det = b.X * c.Y - c.X * b.Y;
                        if (MathF.Abs(det) < 1e-10f) continue;
                        var v = q - a;
                        float x = (v.X * c.Y - v.Y * c.X) / det;
                        float y = (b.X * v.Y - b.Y * v.X) / det;
                        if (x >= -.0001f && y >= -.0001f && x + y <= 1.0001f)
                            front = MathF.Max(front, a.Z + x * b.Z + y * c.Z);
                    }
                    Assert.IsTrue(float.IsFinite(front));
                    if (q.Z <= front) continue;
                    exposed++;
                    Assert.IsTrue(q.Y < -.001f && q.Y > -.042f, $"{name} {blink} {q}");
                }
                if (blink == 1) Assert.AreEqual(0, exposed, name);
                if (blink == 0) Assert.IsTrue(exposed > 0, name);
            }
        }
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
        var backRows = Enumerable.Range(0, facePos.Count / cols)
            .Select(row => facePos.GetVector3(row * cols + 96))
            .Where(p => p.Y is > -.30f and < .30f)
            .OrderBy(p => p.Y).ToArray();
        for (int row = 1; row < backRows.Length - 1; row++)
        {
            var a = backRows[row - 1];
            var b = backRows[row];
            var c = backRows[row + 1];
            if (b.Y - a.Y < .001f || c.Y - b.Y < .001f) continue;
            float slopeA = (b.Z - a.Z) / (b.Y - a.Y);
            float slopeB = (c.Z - b.Z) / (c.Y - b.Y);
            maxSecondDiff = MathF.Max(maxSecondDiff, MathF.Abs(slopeB - slopeA) * MathF.Min(b.Y - a.Y, c.Y - b.Y));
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

    [TestMethod]
    [DataRow(1.0, 1.0)]
    [DataRow(1.09, .965)]
    [DataRow(.80, 1.0)]
    public void HipJoin_BackArcAvoidsAContinuousHardBand(double depth, double thigh)
    {
        var actor = _pack.Character.Resize("hipDepth", depth).Resize("thighWidth", thigh)
            with { Wear = ["trousers"] };
        using var figure = Build(actor);

        // 同一拓扑的第一腿环。逐边检查后侧外弧，避免只量极值点漏掉中间的横向折面。
        Check(MeshOf(figure, "body").Geometry, 1271, 4080);
        Check(MeshOf(figure, "lower.body").Geometry, 1271, 2927);

        static void Check(BufferGeometry mesh, int left, int right)
        {
            var points = mesh.GetAttribute(BufferGeometry.Position)!;
            var normals = new Dictionary<(int, int), Vector3>();
            for (int i = 0; i < mesh.IndexCount; i += 3)
            {
                int a = mesh.GetIndex(i), b = mesh.GetIndex(i + 1), c = mesh.GetIndex(i + 2);
                var origin = points.GetVector3(a);
                var n = Vector3.Normalize(Vector3.Cross(points.GetVector3(b) - origin, points.GetVector3(c) - origin));
                Add(a, b, n);
                Add(b, c, n);
                Add(c, a, n);
            }

            void Add(int from, int to, Vector3 normal)
            {
                int column = Math.Min(from, to);
                if (Math.Abs(from - to) != 1) return;
                if (column - left is >= 24 and < 44 || column - right is >= 24 and < 44)
                    normals.Add((from, to), normal);
            }

            foreach (int start in new[] { left, right })
            for (int i = start + 24; i < start + 44; i++)
            {
                float dot = Vector3.Dot(normals[(i, i + 1)], normals[(i + 1, i)]);
                Assert.IsTrue(dot > MathF.Cos(25 * MathF.PI / 180), $"Posterior edge {i}: dot={dot}");
            }
        }
    }

    [TestMethod]
    public void PelvisToThighPosteriorContour_TransitionsSmoothlyWithoutHorizontalNotchOrBackSpike()
    {
        var profiles = new (string Label, Character Actor, BodyProfile? Profile)[]
        {
            ("default", _pack.Character, null),
            ("high-glute-smooth", _pack.Character, BodyProfile.Defaults() with
            {
                Sculpt = BodyProfile.Defaults().Sculpt with { GluteFullness = 1.6f, HipSmoothness = 1.8f }
            }),
            ("low-glute", _pack.Character, BodyProfile.Defaults() with
            {
                Sculpt = BodyProfile.Defaults().Sculpt with { GluteFullness = 0.0f, HipSmoothness = 0.5f }
            }),
            ("deep-hip", _pack.Character.Resize("hipDepth", 1.25), null),
            ("slim-hip", _pack.Character.Resize("hipDepth", 0.80), null),
        };

        foreach (var (label, actor, profile) in profiles)
        {
            using var figure = Build(actor, profile);
            var rig = new CharacterRig(actor, profile);
            var pos = MeshOf(figure, "body").Geometry.GetAttribute(BufferGeometry.Position)!;

            // 采样骨盆中段 -> 骨盆底（atHip）-> 大腿首环（rows[0]）-> 大腿次环（rows[1]）的后侧轮廓极值 minZ(y) 与外侧极值 maxX(y)。
            float[] ringYs =
            [
                rig.Hip + 0.022f, // HipSections[2]（臀峰）
                rig.Hip - 0.016f, // HipSections[1]
                rig.Hip - 0.055f, // HipSections[0]（atHip 骨盆底）
                rig.Hip - 0.168f, // Leg rows[0]（大腿首环）
                rig.Hip - 0.285f, // Leg rows[1]（大腿次环）
            ];

            float[] minZs = new float[ringYs.Length];
            float[] maxXs = new float[ringYs.Length];
            Array.Fill(minZs, float.PositiveInfinity);
            Array.Fill(maxXs, float.NegativeInfinity);

            // 仅在躯干与双腿横向范围内采样，排除垂臂顶点。
            float armGuardX = rig.HipWidth + 0.10f;
            for (int i = 0; i < pos.Count; i++)
            {
                var p = pos.GetVector3(i);
                if (MathF.Abs(p.X) > armGuardX) continue;
                for (int r = 0; r < ringYs.Length; r++)
                {
                    if (MathF.Abs(p.Y - ringYs[r]) <= 0.010f)
                    {
                        minZs[r] = MathF.Min(minZs[r], p.Z);
                        maxXs[r] = MathF.Max(maxXs[r], MathF.Abs(p.X));
                    }
                }
            }

            TestContext.WriteLine(
                $"[{label}] minZ: hip+0.022={minZs[0]:F4}, hip-0.016={minZs[1]:F4}, atHip={minZs[2]:F4}, leg0={minZs[3]:F4}, leg1={minZs[4]:F4} | " +
                $"maxX: atHip={maxXs[2]:F4}, leg0={maxXs[3]:F4}, leg1={maxXs[4]:F4}");

            for (int r = 0; r < ringYs.Length; r++)
                Assert.IsTrue(float.IsFinite(minZs[r]), $"[{label}] Missing vertices near Y={ringYs[r]:F3}.");

            // 1. 禁止“骨盆底先内凹、大腿首环再向外反凸顶出尖角”的折返：leg0 的 minZ 不得比 atHip 更负超过 0.005。
            Assert.IsGreaterThanOrEqualTo(minZs[2] - 0.005f, minZs[3],
                $"[{label}] Thigh row[0] bulges behind atHip creating back spike: atHip={minZs[2]:F4}, leg0={minZs[3]:F4}");

            // 2. 禁止在 atHip 处出现相对上下环的水平内凹沟：atHip 不得同时比上方 hip-0.016 和下方 leg0 都更靠前（更正）。
            bool atHipNotched = minZs[2] > minZs[1] + 0.005f && minZs[2] > minZs[3] + 0.005f;
            Assert.IsFalse(atHipNotched,
                $"[{label}] Horizontal notch detected at atHip: above={minZs[1]:F4}, atHip={minZs[2]:F4}, leg0={minZs[3]:F4}");

            // 3. 大腿上段后缘沿 Y 向下柔和收束，相邻环间无剧烈阶跃突变。
            Assert.IsGreaterThanOrEqualTo(minZs[3] - 0.005f, minZs[4],
                $"[{label}] Thigh row[1] bulges behind row[0]: leg0={minZs[3]:F4}, leg1={minZs[4]:F4}");
            Assert.IsLessThan(0.080f, MathF.Abs(minZs[3] - minZs[2]),
                $"[{label}] Abrupt posterior Z step between atHip and leg0: atHip={minZs[2]:F4}, leg0={minZs[3]:F4}");
            Assert.IsLessThan(0.035f, MathF.Abs(minZs[2] - minZs[1]),
                $"[{label}] Abrupt posterior Z step between hip-0.016 and atHip: hip-0.016={minZs[1]:F4}, atHip={minZs[2]:F4}");
        }
    }

    [TestMethod]
    public void Ears_ProtrudeOutsideLateralSkullAndStayClosedOutwardManifolds()
    {
        using var bare = Build(_pack.Character);
        var face = MeshOf(bare, "face");
        var facePos = face.Geometry.GetAttribute(BufferGeometry.Position)!;

        // 采样侧颅在耳区中心带（y ∈ [-0.085, -0.045], z ∈ [-0.045, -0.005]）的最大 |X|，对照 SkullPoint(-0.066, PI/2) 实际侧颅半径。
        float skullSideAtEar = 0f;
        for (int i = 0; i < facePos.Count; i++)
        {
            var p = facePos.GetVector3(i);
            if (p.Y is >= -0.085f and <= -0.045f && p.Z is >= -0.045f and <= -0.005f)
                skullSideAtEar = MathF.Max(skullSideAtEar, MathF.Abs(p.X));
        }

        foreach (int side in new[] { 1, -1 })
        {
            string suffix = side > 0 ? ".L" : ".R";
            var ear = MeshOf(bare, "ear.mesh" + suffix);
            AssertClosedManifold(ear.Geometry, ear.Name);
            float volume = SignedVolume(ear.Geometry);
            Assert.IsGreaterThan(0f, volume, $"{ear.Name} signed volume must be > 0, actual={volume}");

            // 将耳廓顶点变换到 _head 局部空间，与 face 网格同坐标系对比。
            var earPos = ear.Geometry.GetAttribute(BufferGeometry.Position)!;
            Matrix4x4.Invert(face.WorldMatrix, out var worldToHead);
            var earToHead = ear.WorldMatrix * worldToHead;

            float minAbsX = float.PositiveInfinity, maxAbsX = float.NegativeInfinity;
            int outsideCount = 0;
            for (int i = 0; i < earPos.Count; i++)
            {
                var p = Vector3.Transform(earPos.GetVector3(i), earToHead);
                float ax = MathF.Abs(p.X);
                minAbsX = MathF.Min(minAbsX, ax);
                maxAbsX = MathF.Max(maxAbsX, ax);
                if (ax > skullSideAtEar) outsideCount++;
            }

            float outsideRatio = (float)outsideCount / earPos.Count;
            TestContext.WriteLine(
                $"[Ear{suffix}] skullSideAtEar={skullSideAtEar:F4}, ear |X|=[{minAbsX:F4}, {maxAbsX:F4}], outsideRatio={outsideRatio:P1}");

            // 耳廓最外侧（外耳轮/耳屏）必须明显突出于侧颅外侧，且耳根轻贴入侧颅不悬空。
            Assert.IsGreaterThan(skullSideAtEar + 0.022f, maxAbsX,
                $"{ear.Name} outermost point ({maxAbsX:F4}) must protrude outside lateral skull ({skullSideAtEar:F4}).");
            Assert.IsLessThan(skullSideAtEar, minAbsX,
                $"{ear.Name} back root ({minAbsX:F4}) should lightly meet lateral skull ({skullSideAtEar:F4}) without floating.");
            Assert.IsGreaterThan(0.75f, outsideRatio,
                $"{ear.Name} should have >75% vertices outside lateral skull (pinna/tragus/concha exposed), actual={outsideRatio:P1}.");
        }
    }

    [TestMethod]
    public void NaturalRise_DistributesHipRingsWithoutMovingTheHeadOrFeet()
    {
        var actor = _pack.Character;
        var original = BodyProfile.Defaults();
        var adjusted = original with
        {
            Proportions = original.Proportions with { HipToWaist = .53f, Thigh = 1.315f, Calf = 1.315f }
        };
        using var baseline = Build(actor, original);
        using var figure = Build(actor, adjusted);
        var rig = new CharacterRig(actor, adjusted);
        var points = MeshOf(figure, "body").Geometry.GetAttribute(BufferGeometry.Position)!;
        float[] levels = Enumerable.Range(0, points.Count).Select(i => points.GetVector3(i))
            .Where(p => MathF.Abs(p.X) < .001f && p.Z > .2f && p.Y > rig.Hip && p.Y < rig.Waist - .12f)
            .Select(p => p.Y).Distinct().Order().ToArray();
        Assert.HasCount(8, levels);
        for (int i = 1; i < levels.Length; i++)
            Assert.AreEqual((.53f - .13f - .022f) / 7, levels[i] - levels[i - 1], 1e-5f);

        CollectionAssert.AreEqual(MeshOf(baseline, "face").Geometry.GetAttribute(BufferGeometry.Position)!.FloatData,
            MeshOf(figure, "face").Geometry.GetAttribute(BufferGeometry.Position)!.FloatData);
        Assert.AreEqual(0f, Enumerable.Range(0, points.Count).Min(i => points.GetVector3(i).Y), 1e-6f);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShoulderSocket_UpperFrontAndBackStaySmoothDuringMotion(bool natural)
    {
        var profile = BodyProfile.Defaults();
        var actor = _pack.Character with { Wear = ["sea-top"] };
        if (natural)
        {
            profile = profile with
            {
                Proportions = profile.Proportions with { Shoulder = .544f, ShoulderDrop = .19f },
                Sculpt = profile.Sculpt with { ShoulderRoundness = 1.23f }
            };
            actor = actor.Resize("shoulderSlope", 1.18).Resize("chestDepth", 1.12);
        }
        using var figure = Build(actor, profile);
        var player = new Playback();

        foreach (var (wave, bow) in new[] { (0f, 0f), (.5f, 0f), (1f, 0f), (0f, 1f) })
        {
            player.Preview["wave"] = wave;
            player.Preview["bow"] = bow;
            figure.Pose(player);
            Check(MeshOf(figure, "body").Geometry, 9047, 11410);
            Check(MeshOf(figure, "upper.body").Geometry, 2254, 2686);
        }

        // 固定拓扑下，由相邻两个上臂顶点共同连接的躯干点还原肩孔，不依赖形变后的空间位置。
        static void Check(BufferGeometry geometry, int negative, int positive)
        {
            const int sides = 48;
            var p = geometry.GetAttribute(BufferGeometry.Position)!;
            var faces = new Dictionary<(int, int), Vector3>();
            var socket = new Dictionary<int, int>();
            for (int i = 0; i < geometry.IndexCount; i += 3)
            {
                int a = geometry.GetIndex(i), b = geometry.GetIndex(i + 1), c = geometry.GetIndex(i + 2);
                if (Math.Min(a, Math.Min(b, c)) >= negative) continue;
                Vector3 n = Vector3.Normalize(Vector3.Cross(p.GetVector3(b) - p.GetVector3(a),
                    p.GetVector3(c) - p.GetVector3(a)));
                faces[(a, b)] = faces[(b, c)] = faces[(c, a)] = n;
                // 两侧 Join 绕序相反，接缝三角形的躯干顶点分别为 a 和 c。
                if (a >= positive && a < positive + sides && b >= positive && c < negative) socket[a] = c;
                if (a < negative && b >= negative && b < negative + sides && c >= negative) socket[b] = a;
            }
            foreach (int start in new[] { negative, positive })
            for (int i = start; i < start + sides / 2; i++)
            {
                int x = socket[i], y = socket[i + 1];
                float cosine = Vector3.Dot(faces[(x, y)], faces[(y, x)]);
                Assert.IsTrue(cosine > .7071f, $"Shoulder edge {x}-{y}: cosine {cosine}");
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChestCenter_SoftensMirrorSeamWithoutFlatteningTheProfile(bool natural)
    {
        var profile = BodyProfile.Defaults();
        var actor = _pack.Character with { Wear = ["sea-top"] };
        if (natural)
        {
            profile = profile with
            {
                Proportions = profile.Proportions with { Shoulder = .544f },
                Sculpt = profile.Sculpt with { BustFullness = 1.48f, BustSeparation = 1.76f, BustHeight = .16f }
            };
            actor = actor.Resize("chestWidth", 1.1).Resize("chestDepth", 1.12);
        }
        using var figure = Build(actor, profile);
        var rig = new CharacterRig(actor, profile);
        float height = rig.Waist + rig.Torso * .53f;

        foreach (string name in new[] { "body", "upper.body" })
        {
            var mesh = MeshOf(figure, name).Geometry;
            float center = DepthBounds(mesh, 0, height).Front;
            float left = DepthBounds(mesh, -.02f, height).Front;
            float right = DepthBounds(mesh, .02f, height).Front;
            float peak = DepthBounds(mesh, .14f, height).Front;

            // 小范围对称割线的夹角须低于 35°，不能用整片削平来满足。
            float turn = MathF.Atan((left - center) / .02f) + MathF.Atan((right - center) / .02f);
            Assert.IsTrue(turn > 0 && turn < 35 * MathF.PI / 180, $"{name}: center turn {turn} rad");
            Assert.IsTrue(peak - center > .01f, $"{name}: missing relief {peak - center}");
        }
    }

    [TestMethod]
    public void ChestClothing_ClearsTheMidlineAndBothSidesWhenBowing()
    {
        var actor = _pack.Character.Resize("chestDepth", 1.12) with { Wear = ["sea-top"] };
        using var figure = Build(actor);
        var player = new Playback();
        var body = MeshOf(figure, "body").Geometry;
        var shirt = MeshOf(figure, "upper.body").Geometry;

        foreach (float bow in new[] { 0f, .5f, 1f })
        {
            player.Preview["bow"] = bow;
            figure.Pose(player);
            foreach (float x in new[] { -.25f, -.14f, 0, .14f, .25f })
            foreach (float y in new[] { 3.72f, 3.88f, 4f })
            {
                float skin = DepthBounds(body, x, y).Front;
                float cloth = DepthBounds(shirt, x, y).Front;
                Assert.IsTrue(float.IsFinite(skin) && cloth > skin, $"Chest at {x},{y}, bow={bow}: {skin}, {cloth}");
            }
        }
    }

    [TestMethod]
    public void ShoulderSeam_StaysOutsideTheBodyOnBothSides()
    {
        var profile = BodyProfile.Defaults();
        profile = profile with
        {
            Proportions = profile.Proportions with { Shoulder = .544f, ShoulderDrop = .19f },
            Sculpt = profile.Sculpt with { ShoulderRoundness = 1.23f }
        };
        var actor = _pack.Character.Resize("shoulderSlope", 1.18).Resize("chestDepth", 1.12)
            with { Wear = ["sea-top"] };
        using var figure = Build(actor, profile);
        var body = MeshOf(figure, "body").Geometry;
        var shirt = MeshOf(figure, "upper.body").Geometry;
        var player = new Playback();
        foreach (float wave in new[] { 0f, .68f, 1f })
        {
            player.Preview["wave"] = wave;
            figure.Pose(player);
            foreach (float x in new[] { -.416f, .416f })
            foreach (float y in new[] { 4.32f, 4.38f, 4.44f, 4.50f })
            {
                var skin = DepthBounds(body, x, y);
                var cloth = DepthBounds(shirt, x, y);
                Assert.IsTrue(cloth.Front > skin.Front && cloth.Back < skin.Back,
                    $"Shoulder seam at x={x}, y={y}, wave={wave}: skin={skin}, cloth={cloth}");
            }
        }
    }

    private static (float Back, float Front) DepthBounds(BufferGeometry geometry, float x, float y)
    {
        var points = geometry.GetAttribute(BufferGeometry.Position)!;
        float back = float.PositiveInfinity, front = float.NegativeInfinity;
        for (int i = 0; i < geometry.IndexCount; i += 3)
        {
            var a = points.GetVector3(geometry.GetIndex(i));
            var u = points.GetVector3(geometry.GetIndex(i + 1)) - a;
            var v = points.GetVector3(geometry.GetIndex(i + 2)) - a;
            float determinant = u.X * v.Y - u.Y * v.X;
            if (MathF.Abs(determinant) < 1e-9f) continue;
            float s = ((x - a.X) * v.Y - (y - a.Y) * v.X) / determinant;
            float t = (u.X * (y - a.Y) - u.Y * (x - a.X)) / determinant;
            if (s < 0 || t < 0 || s + t > 1) continue;
            float z = a.Z + u.Z * s + v.Z * t;
            back = MathF.Min(back, z);
            front = MathF.Max(front, z);
        }
        Assert.IsTrue(float.IsFinite(back) && float.IsFinite(front), $"No sample at x={x}, y={y}");
        return (back, front);
    }

    [TestMethod]
    public void WaistTransition_IsSmoothAcrossHipToChestWithoutHorizontalKink()
    {
        using var bare = Build(_pack.Character);
        var rig = new CharacterRig(_pack.Character);
        var pos = MeshOf(bare, "body").Geometry.GetAttribute(BufferGeometry.Position)!;

        // 采样跨 _rig.Waist 的连续 7 环：HipSections 顶部 4 环 -> ChestSections 底部 3 环。
        float y = rig.Waist, h = rig.Torso;
        float[] ringYs =
        [
            y - 0.130f,
            y - 0.090f,
            y - 0.045f,
            y,
            y + h * 0.045f,
            y + h * 0.095f,
            y + h * 0.155f,
        ];

        float[] maxX = new float[ringYs.Length];
        float[] maxZ = new float[ringYs.Length];
        float[] minZ = new float[ringYs.Length];
        Array.Fill(maxX, float.NegativeInfinity);
        Array.Fill(maxZ, float.NegativeInfinity);
        Array.Fill(minZ, float.PositiveInfinity);

        // 排除垂臂（上臂/前臂位于躯干外侧 |X| > 0.48），腰段躯干宽度 <= 0.45。
        float armGuardX = rig.WaistWidth + 0.08f;
        for (int i = 0; i < pos.Count; i++)
        {
            var p = pos.GetVector3(i);
            if (MathF.Abs(p.X) > armGuardX) continue;
            for (int r = 0; r < ringYs.Length; r++)
            {
                if (MathF.Abs(p.Y - ringYs[r]) <= 0.008f)
                {
                    maxX[r] = MathF.Max(maxX[r], MathF.Abs(p.X));
                    maxZ[r] = MathF.Max(maxZ[r], p.Z);
                    minZ[r] = MathF.Min(minZ[r], p.Z);
                }
            }
        }

        // 检查相邻段的一阶斜率变化（二阶折角），禁止在腰部衔接处出现水平截断折痕。
        float maxFrontSlopeJump = 0f, maxBackSlopeJump = 0f, maxSideSlopeJump = 0f;
        for (int r = 1; r < ringYs.Length - 1; r++)
        {
            float dy0 = ringYs[r] - ringYs[r - 1];
            float dy1 = ringYs[r + 1] - ringYs[r];
            float fJump = MathF.Abs((maxZ[r + 1] - maxZ[r]) / dy1 - (maxZ[r] - maxZ[r - 1]) / dy0);
            float bJump = MathF.Abs((minZ[r + 1] - minZ[r]) / dy1 - (minZ[r] - minZ[r - 1]) / dy0);
            float sJump = MathF.Abs((maxX[r + 1] - maxX[r]) / dy1 - (maxX[r] - maxX[r - 1]) / dy0);
            maxFrontSlopeJump = MathF.Max(maxFrontSlopeJump, fJump);
            maxBackSlopeJump = MathF.Max(maxBackSlopeJump, bJump);
            maxSideSlopeJump = MathF.Max(maxSideSlopeJump, sJump);
        }

        TestContext.WriteLine(
            $"[Waist] maxSlopeJump: front={maxFrontSlopeJump:F3}, back={maxBackSlopeJump:F3}, side={maxSideSlopeJump:F3}");

        Assert.IsLessThan(0.18f, maxFrontSlopeJump, $"Waist anterior contour has abrupt slope kink: {maxFrontSlopeJump:F3}");
        Assert.IsLessThan(0.20f, maxBackSlopeJump, $"Waist posterior contour has abrupt slope kink: {maxBackSlopeJump:F3}");
        Assert.IsLessThan(0.30f, maxSideSlopeJump, $"Waist lateral contour has abrupt slope kink: {maxSideSlopeJump:F3}");
    }

    [TestMethod]
    public void AxillaLateralEnvelope_HasNoUnderarmBulgeWhenEnlargingChestWidthOrBustSize()
    {
        var cases = new (string Label, Character Actor)[]
        {
            ("default", _pack.Character),
            ("wide-chest", _pack.Character.Resize("chestWidth", 1.17)),
            ("large-bust", _pack.Character.Resize("bustSize", 1.50)),
            ("wide-chest-and-large-bust", _pack.Character.Resize("chestWidth", 1.17).Resize("bustSize", 1.50)),
        };

        foreach (var (label, actor) in cases)
        {
            using var fig = Build(actor);
            var rig = new CharacterRig(actor);
            var pos = MeshOf(fig, "body").Geometry.GetAttribute(BufferGeometry.Position)!;

            // 肩孔基准侧缘 socket = rig.Shoulder - 0.105；腋下过渡带取 ChestSections 胸廓环 y ∈ [Waist + Torso*0.43, Waist + Torso*0.61]。
            float socket = rig.Shoulder - 0.105f;
            float[] ribYs =
            [
                rig.Waist + rig.Torso * 0.43f,
                rig.Waist + rig.Torso * 0.54f,
                rig.Waist + rig.Torso * 0.58f,
                rig.Waist + rig.Torso * 0.61f,
            ];

            // 垂臂上臂中心位于 |X| ≈ rig.Shoulder（~0.526），半径 ~0.10，内侧缘在 ~0.43+；
            // 取每条躯干环（按 exact Y 容差 <= 0.003 且排除垂臂外侧 |X| > socket + 0.06）的最大侧缘 |X|。
            float axillaMaxX = 0f;
            for (int i = 0; i < pos.Count; i++)
            {
                var p = pos.GetVector3(i);
                if (MathF.Abs(p.Z) > 0.08f) continue;
                if (MathF.Abs(p.X) > socket + 0.06f) continue;
                for (int r = 0; r < ribYs.Length; r++)
                {
                    if (MathF.Abs(p.Y - ribYs[r]) <= 0.003f)
                    {
                        axillaMaxX = MathF.Max(axillaMaxX, MathF.Abs(p.X));
                        break;
                    }
                }
            }

            TestContext.WriteLine($"[Axilla:{label}] socket={socket:F4}, axillaMaxX={axillaMaxX:F4} (diff={axillaMaxX - socket:+0.0000;-0.0000})");
            Assert.IsGreaterThan(0.35f, axillaMaxX, $"[{label}] Failed to sample torso ribcage rings.");
            Assert.IsLessThanOrEqualTo(socket + 0.010f, axillaMaxX,
                $"[{label}] Underarm ribcage bulges beyond shoulder socket envelope: axillaMaxX={axillaMaxX:F4}, socket={socket:F4}");
        }
    }
}

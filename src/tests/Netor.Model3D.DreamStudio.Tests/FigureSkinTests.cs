using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Rendering;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class FigureSkinTests
{
    private const float Tolerance = 1e-5f;

    private static (FigureBone Root, FigureBone Mid, FigureBone Tip, FigureBone Branch) CreateRig()
    {
        var g0 = new Group { Position = new Vector3(0f, 0f, 0f) };
        var g1 = new Group { Position = new Vector3(0f, 1f, 0f) };
        var g2 = new Group { Position = new Vector3(0f, 1f, 0f) };
        var g3 = new Group { Position = new Vector3(0.5f, 0.5f, 0f) };
        g0.Add(g1);
        g1.Add(g2);
        g1.Add(g3);

        var b0 = new FigureBone(g0);
        var b1 = new FigureBone(g1, b0);
        var b2 = new FigureBone(g2, b1);
        var b3 = new FigureBone(g3, b1);
        return (b0, b1, b2, b3);
    }

    private static void UpdateRig(params FigureBone[] bones)
    {
        foreach (var bone in bones)
            bone.Update();
    }

    private static FigureSurface CreateQuadSurface(out int[] indices, out Vector3[] rest)
    {
        rest =
        [
            new Vector3(-0.5f, 0.2f, 0f),
            new Vector3(0.5f, 0.2f, 0f),
            new Vector3(0.5f, 1.8f, 0.1f),
            new Vector3(-0.5f, 1.8f, -0.1f),
        ];

        var surface = new FigureSurface();
        int[] bottom = [surface.Point(rest[0]), surface.Point(rest[1])];
        int[] top = [surface.Point(rest[3]), surface.Point(rest[2])];
        surface.Join(bottom, top, closed: false);
        indices = [bottom[0], bottom[1], top[1], top[0]];
        return surface;
    }

    private static Vector3[] ReadAttribute(BufferGeometry geometry, string name)
    {
        var attr = geometry.GetAttribute(name)!;
        var result = new Vector3[attr.Count];
        for (int i = 0; i < attr.Count; i++)
            result[i] = attr.GetVector3(i);
        return result;
    }

    private static void AssertVectorAlmostEqual(Vector3 expected, Vector3 actual, float tolerance = Tolerance)
    {
        Assert.AreEqual(expected.X, actual.X, tolerance, $"X mismatch: expected {expected}, actual {actual}");
        Assert.AreEqual(expected.Y, actual.Y, tolerance, $"Y mismatch: expected {expected}, actual {actual}");
        Assert.AreEqual(expected.Z, actual.Z, tolerance, $"Z mismatch: expected {expected}, actual {actual}");
    }

    [TestMethod]
    public void Build_WithoutBindOrInfluence_ReturnsNullSkin()
    {
        var surface = CreateQuadSurface(out _, out _);
        using var geometry = surface.Build(out var skin);
        Assert.IsNull(skin);
    }

    [TestMethod]
    public void Influence_OneToFourBones_MatchesLinearBlendFormula()
    {
        var (b0, b1, b2, b3) = CreateRig();
        var surface = CreateQuadSurface(out int[] idx, out Vector3[] rest);

        // 顶点 0：1 骨（非单位输入，自动归一化）
        surface.Influence(idx[0], b0, 2.5f);

        // 顶点 1：2 骨
        surface.Influence(idx[1], b0, 0.3f);
        surface.Influence(idx[1], b1, 0.7f);

        // 顶点 2：3 骨（非单位输入，归一化为 0.2 / 0.3 / 0.5）
        surface.Influence(idx[2], b0, 2f);
        surface.Influence(idx[2], b1, 3f);
        surface.Influence(idx[2], b2, 5f);

        // 顶点 3：4 骨
        surface.Influence(idx[3], b0, 0.1f);
        surface.Influence(idx[3], b1, 0.2f);
        surface.Influence(idx[3], b2, 0.3f);
        surface.Influence(idx[3], b3, 0.4f);

        using var geometry = surface.Build(out var skin);
        Assert.IsNotNull(skin);

        // 施加组合姿态（平移 + 旋转）
        b0.Joint.Position = new Vector3(0.2f, 0.1f, -0.3f);
        b0.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        b1.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f);
        b2.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.5f);
        b3.Joint.Rotation = Quaternion.CreateFromYawPitchRoll(0.3f, -0.4f, 0.2f);
        UpdateRig(b0, b1, b2, b3);

        skin.Update();

        Vector3[] actual = ReadAttribute(geometry, BufferGeometry.Position);

        Vector3 expected0 = Vector3.Transform(rest[0], b0.Skin);
        Vector3 expected1 =
            Vector3.Transform(rest[1], b0.Skin) * 0.3f +
            Vector3.Transform(rest[1], b1.Skin) * 0.7f;
        Vector3 expected2 =
            Vector3.Transform(rest[2], b0.Skin) * 0.2f +
            Vector3.Transform(rest[2], b1.Skin) * 0.3f +
            Vector3.Transform(rest[2], b2.Skin) * 0.5f;
        Vector3 expected3 =
            Vector3.Transform(rest[3], b0.Skin) * 0.1f +
            Vector3.Transform(rest[3], b1.Skin) * 0.2f +
            Vector3.Transform(rest[3], b2.Skin) * 0.3f +
            Vector3.Transform(rest[3], b3.Skin) * 0.4f;

        AssertVectorAlmostEqual(expected0, actual[idx[0]]);
        AssertVectorAlmostEqual(expected1, actual[idx[1]]);
        AssertVectorAlmostEqual(expected2, actual[idx[2]]);
        AssertVectorAlmostEqual(expected3, actual[idx[3]]);
    }

    [TestMethod]
    public void Influence_DuplicateSameBone_MergesWeightsAndStaysWithinFourBones()
    {
        var (b0, b1, b2, b3) = CreateRig();
        var surface = CreateQuadSurface(out int[] idx, out Vector3[] rest);

        // 对同一顶点调用 6 次 Influence，其中重复骨骼合并后仅 4 根不同骨
        surface.Influence(idx[0], b0, 0.1f);
        surface.Influence(idx[0], b1, 0.2f);
        surface.Influence(idx[0], b0, 0.15f); // b0 合并为 0.25
        surface.Influence(idx[0], b2, 0.15f);
        surface.Influence(idx[0], b3, 0.25f);
        surface.Influence(idx[0], b2, 0.15f); // b2 合并为 0.30

        using var geometry = surface.Build(out var skin);
        Assert.IsNotNull(skin);

        b0.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
        b1.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.5f);
        b2.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f);
        b3.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.25f);
        UpdateRig(b0, b1, b2, b3);

        skin.Update();

        Vector3[] actual = ReadAttribute(geometry, BufferGeometry.Position);
        Vector3 expected =
            Vector3.Transform(rest[0], b0.Skin) * 0.25f +
            Vector3.Transform(rest[0], b1.Skin) * 0.20f +
            Vector3.Transform(rest[0], b2.Skin) * 0.30f +
            Vector3.Transform(rest[0], b3.Skin) * 0.25f;

        AssertVectorAlmostEqual(expected, actual[idx[0]]);
    }

    [TestMethod]
    public void Update_RepeatedPoseSwitchingAndReturn_ProducesBitExactPositionsAndNormals()
    {
        var (b0, b1, b2, b3) = CreateRig();
        var surface = CreateQuadSurface(out int[] idx, out _);

        surface.Influence(idx[0], b0, 0.6f);
        surface.Influence(idx[0], b1, 0.4f);
        surface.Influence(idx[1], b1, 0.5f);
        surface.Influence(idx[1], b2, 0.5f);
        surface.Influence(idx[2], b1, 0.2f);
        surface.Influence(idx[2], b2, 0.5f);
        surface.Influence(idx[2], b3, 0.3f);
        surface.Influence(idx[3], b0, 0.25f);
        surface.Influence(idx[3], b1, 0.25f);
        surface.Influence(idx[3], b2, 0.25f);
        surface.Influence(idx[3], b3, 0.25f);

        using var geometry = surface.Build(out var skin);
        Assert.IsNotNull(skin);

        void ApplyTargetPose()
        {
            b0.Joint.Position = new Vector3(0.1f, -0.2f, 0.3f);
            b0.Joint.Rotation = Quaternion.CreateFromYawPitchRoll(0.35f, 0.2f, -0.15f);
            b1.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.85f);
            b2.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.75f);
            b3.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.65f);
            UpdateRig(b0, b1, b2, b3);
        }

        // 第一次切到目标姿态
        ApplyTargetPose();
        skin.Update();
        Vector3[] firstPositions = ReadAttribute(geometry, BufferGeometry.Position);
        Vector3[] firstNormals = ReadAttribute(geometry, BufferGeometry.Normal);

        // 反复切换到大幅度极端姿态，验证不从上一帧顶点累积
        for (int i = 0; i < 10; i++)
        {
            float angle = (i + 1) * 0.7f;
            b0.Joint.Position = new Vector3(i * 0.3f, -i * 0.2f, 0.5f);
            b0.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle);
            b1.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle * 1.3f);
            b2.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle * 0.9f);
            b3.Joint.Rotation = Quaternion.CreateFromYawPitchRoll(angle, -angle, angle * 0.5f);
            UpdateRig(b0, b1, b2, b3);
            skin.Update();
        }

        // 切回原目标姿态
        ApplyTargetPose();
        skin.Update();
        Vector3[] secondPositions = ReadAttribute(geometry, BufferGeometry.Position);
        Vector3[] secondNormals = ReadAttribute(geometry, BufferGeometry.Normal);

        // 同姿态再次 Update
        skin.Update();
        Vector3[] thirdPositions = ReadAttribute(geometry, BufferGeometry.Position);
        Vector3[] thirdNormals = ReadAttribute(geometry, BufferGeometry.Normal);

        CollectionAssert.AreEqual(firstPositions, secondPositions);
        CollectionAssert.AreEqual(firstNormals, secondNormals);
        CollectionAssert.AreEqual(firstPositions, thirdPositions);
        CollectionAssert.AreEqual(firstNormals, thirdNormals);
    }

    [TestMethod]
    public void Build_BindAndInfluenceOnDifferentVertices_CoexistCorrectly()
    {
        var (b0, b1, b2, _) = CreateRig();
        var surface = new FigureSurface();
        int p0 = surface.Point(new Vector3(0f, 0f, 0f));
        int p1 = surface.Point(new Vector3(1f, 0f, 0f));
        surface.Bind(p0, b1, 0.5f); // 覆盖 [0, 2)

        int p2 = surface.Point(new Vector3(1f, 1f, 0f));
        int p3 = surface.Point(new Vector3(0f, 1f, 0f));
        surface.Influence(p2, b1, 0.4f);
        surface.Influence(p2, b2, 0.6f);
        surface.Influence(p3, b2, 1f);
        surface.Join([p0, p1], [p3, p2], closed: false);

        using var geometry = surface.Build(out var skin);
        Assert.IsNotNull(skin);

        b1.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        b2.Joint.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f);
        UpdateRig(b0, b1, b2);

        skin.Update();
        Vector3[] actual = ReadAttribute(geometry, BufferGeometry.Position);

        var blendMatrix = Matrix4x4.Lerp(b1.ParentSkin, b1.Skin, 0.5f);
        AssertVectorAlmostEqual(Vector3.Transform(new Vector3(0f, 0f, 0f), blendMatrix), actual[p0]);
        AssertVectorAlmostEqual(Vector3.Transform(new Vector3(1f, 0f, 0f), blendMatrix), actual[p1]);
        AssertVectorAlmostEqual(
            Vector3.Transform(new Vector3(1f, 1f, 0f), b1.Skin) * 0.4f +
            Vector3.Transform(new Vector3(1f, 1f, 0f), b2.Skin) * 0.6f,
            actual[p2]);
        AssertVectorAlmostEqual(Vector3.Transform(new Vector3(0f, 1f, 0f), b2.Skin), actual[p3]);
    }

    [TestMethod]
    public void Build_MoreThanFourDistinctBones_Throws()
    {
        var (b0, b1, b2, b3) = CreateRig();
        var g4 = new Group { Position = new Vector3(-0.5f, 0.5f, 0f) };
        b1.Joint.Add(g4);
        var b4 = new FigureBone(g4, b1);

        var surface = CreateQuadSurface(out int[] idx, out _);
        surface.Influence(idx[0], b0, 0.2f);
        surface.Influence(idx[0], b1, 0.2f);
        surface.Influence(idx[0], b2, 0.2f);
        surface.Influence(idx[0], b3, 0.2f);
        surface.Influence(idx[0], b4, 0.2f);

        Assert.ThrowsExactly<InvalidOperationException>(() => surface.Build(out _));
    }

    [TestMethod]
    public void Build_ZeroWeightSum_Throws()
    {
        var (b0, b1, _, _) = CreateRig();
        var surface = CreateQuadSurface(out int[] idx, out _);
        surface.Influence(idx[0], b0, 0f);
        surface.Influence(idx[0], b1, 0f);

        Assert.ThrowsExactly<InvalidOperationException>(() => surface.Build(out _));
    }

    [TestMethod]
    [DataRow(float.NaN)]
    [DataRow(float.PositiveInfinity)]
    [DataRow(float.NegativeInfinity)]
    [DataRow(-0.01f)]
    public void Build_InvalidWeightValues_Throws(float badWeight)
    {
        var (b0, b1, _, _) = CreateRig();
        var surface = CreateQuadSurface(out int[] idx, out _);
        surface.Influence(idx[0], b0, 0.5f);
        surface.Influence(idx[0], b1, badWeight);

        Assert.ThrowsExactly<InvalidOperationException>(() => surface.Build(out _));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(4)]
    [DataRow(99)]
    public void Build_OutOfRangeVertexIndex_Throws(int badIndex)
    {
        var (b0, _, _, _) = CreateRig();
        var surface = CreateQuadSurface(out _, out _);
        surface.Influence(badIndex, b0, 1f);

        Assert.ThrowsExactly<InvalidOperationException>(() => surface.Build(out _));
    }

    [TestMethod]
    public void Build_OverlapBetweenBindAndInfluence_ThrowsWithVertexIndex()
    {
        var (b0, b1, _, _) = CreateRig();
        var surface = CreateQuadSurface(out int[] idx, out _);
        surface.Bind(0, b0, 1f); // 覆盖全部 4 个顶点
        surface.Influence(idx[2], b1, 1f);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => surface.Build(out _));
        StringAssert.Contains(ex.Message, idx[2].ToString());
    }
}

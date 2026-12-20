using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceMeshGeometryTests
{
    [TestMethod]
    public void Geometry_SplitsFaceNormalsButSharesWireEdges()
    {
        const string text = """
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 0 0 1
            vn 0 0 1
            vn 0 1 0
            f 1//1 2//1 3//1
            f 1//2 4//2 2//2
            """;
        var mesh = ObjMeshReader.Parse(new StringReader(text), "corner");
        using var geometry = new ReferenceMeshGeometry(mesh);
        Assert.AreEqual(5, geometry.EdgeCount);
        var normals = geometry.Surface.GetAttribute(BufferGeometry.Normal)!;
        Assert.AreEqual(Vector3.UnitZ, normals.GetVector3(0));
        Assert.AreEqual(Vector3.UnitY, normals.GetVector3(3));
        Assert.AreEqual(4, mesh.Positions.Count);
        Assert.AreEqual(6, normals.Count);
    }

    [TestMethod]
    public void Pick_ReturnsClosestTriangleAndSourceCoordinatesFromEitherSide()
    {
        const string text = """
            v -1 -1 0
            v 1 -1 0
            v 0 1 0
            v -1 -1 1
            v 1 -1 1
            v 0 1 1
            vn 0 0 1
            f 1//1 2//1 3//1
            f 4//1 5//1 6//1
            """;
        using var geometry = new ReferenceMeshGeometry(ObjMeshReader.Parse(new StringReader(text), "parallel"));
        var front = geometry.Pick(new(0, 2, 16), -Vector3.UnitZ);
        Assert.AreEqual(2, front?.Triangle.FaceId);
        Assert.AreEqual(6, front?.VertexId);
        Assert.AreEqual(new Vector3(0, 1, 1), front?.Position);
        Assert.AreEqual(1, geometry.Pick(new(0, 2, -16), Vector3.UnitZ)?.Triangle.FaceId);
        Assert.IsNull(geometry.Pick(new(6, 2, 16), -Vector3.UnitZ));
    }

    [TestMethod]
    public void FrameReference_ProjectsAndPicksAfterRotatingAndPanning()
    {
        const string text = """
            v -1 -1 0
            v 1 -1 0
            v 0 1 0
            vn 0 0 1
            f 1//1 2//1 3//1
            """;
        using var geometry = new ReferenceMeshGeometry(ObjMeshReader.Parse(new StringReader(text), "triangle"));
        var camera = new WorkbenchCamera();
        camera.FrameReference(800, 650, .72f, .18f, 1.4f, new Vector3(.15f, .6f, .1f));
        var point = camera.Project(new Vector3(.1f, 1.7f, 0));
        var target = camera.Unproject(new Vector3(point.X, point.Y, .5f));
        var pick = geometry.Pick(camera.Position, Vector3.Normalize(target - camera.Position));
        Assert.AreEqual(3, pick?.VertexId);
    }
}

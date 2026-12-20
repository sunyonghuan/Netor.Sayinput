using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ObjMeshReaderTests
{
    private const string Points = "v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 0 1\n";

    [TestMethod]
    public void Read_ResolvesRelativeIndicesAndIgnoresMaterialReferences()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.OBJ");
        try
        {
            File.WriteAllText(path, "\uFEFFmtllib never-read.mtl\r\n" + Points +
                "vt 0.5 0.7\nusemtl demo\nf\t-3/-1/1 2/1/-1 3//1 # triangle");
            var mesh = ObjMeshReader.Read(path);
            Assert.AreEqual(Path.GetFileName(path), mesh.Name);
            Assert.AreEqual(Vector3.Zero, mesh.Bounds.Min);
            Assert.AreEqual(new Vector3(1, 1, 0), mesh.Bounds.Max);
            Assert.AreEqual(1, mesh.Triangles.Single().FaceId);
            Assert.AreEqual(1, mesh.Triangles[0].A.VertexId);
            Assert.AreEqual(1, mesh.Triangles[0].B.NormalId);
            Assert.AreEqual(3, mesh.Triangles[0].C.VertexId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow("v NaN 1 0")]
    [DataRow("v 1e1000 2 3")]
    [DataRow("vn 0 0 0")]
    [DataRow("f 1 2 3")]
    [DataRow("f 1//1 2//1 3//1 1//1")]
    [DataRow("f 0//1 2//1 3//1")]
    [DataRow("f 1//1 2//1 -4//1")]
    [DataRow("f 1//1 2//1 3//2")]
    [DataRow("f 1//1 2//1 3/1/1")]
    [DataRow("f 1//1 2//1 2//1")]
    [DataRow("call other.obj")]
    public void Parse_InvalidRecordIncludesLineNumber(string record)
    {
        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            ObjMeshReader.Parse(new StringReader(Points + record), "bad"));
        StringAssert.Contains(error.Message, "line 5:");
    }

    [TestMethod]
    public void Parse_RejectsEmptyAndOversizedLines()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => ObjMeshReader.Parse(new StringReader(Points), "empty"));
        string invalid = new string(' ', 4097) + "\n" + Points + "f 1//1 2//1 3//1";
        Assert.ThrowsExactly<InvalidDataException>(() => ObjMeshReader.Parse(new StringReader(invalid), "long"));
    }

    [TestMethod]
    public void Read_CancellationIsObservedBeforeOpening()
    {
        Assert.ThrowsExactly<OperationCanceledException>(() => ObjMeshReader.Read("missing.obj", new CancellationToken(true)));
    }
}

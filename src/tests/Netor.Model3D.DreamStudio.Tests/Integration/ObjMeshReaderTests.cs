using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests.Integration;

[TestClass]
[TestCategory("Integration")]
public sealed class ObjMeshReaderTests
{
    [TestMethod]
    public void ReadWithHash_MultipleBuffers_IncludesBomLineEndingsAndComments()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.obj");
        string comments = string.Concat(Enumerable.Repeat("# " + new string('x', 1000) + "\r\n", 80));
        byte[] bytes = Encoding.UTF8.GetBytes("\uFEFF# 网格\r\n" + comments +
            "v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 0 1\nf 1//1 2//1 3//1\r\n# end");
        try
        {
            File.WriteAllBytes(path, bytes);
            var (mesh, hash) = ObjMeshReader.ReadWithHash(path, CancellationToken.None);
            var plain = ObjMeshReader.Read(path);

            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(bytes)), hash);
            Assert.AreEqual(plain.Name, mesh.Name);
            Assert.AreEqual(plain.Bounds, mesh.Bounds);
            Assert.AreEqual(plain.Triangles.Single(), mesh.Triangles.Single());
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task ReadWithHash_OnlyCommentChanges_RejectsPreviousPreset()
    {
        const string triangle = "v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 0 1\nf 1//1 2//1 3//1\n";
        var folder = Directory.CreateTempSubdirectory();
        string obj = Path.Combine(folder.FullName, "model.obj");
        string preset = Path.Combine(folder.FullName, "model.shape.json");
        var actor = new Character("test", "test", []);
        try
        {
            File.WriteAllText(obj, triangle);
            var original = ObjMeshReader.ReadWithHash(obj, CancellationToken.None);
            await ReferenceShapePresetStore.SaveAsAsync(preset, original.SourceSha256, actor, CancellationToken.None);

            File.AppendAllText(obj, "# revision");
            var changed = ObjMeshReader.ReadWithHash(obj, CancellationToken.None);
            Assert.AreEqual(original.Mesh.Bounds, changed.Mesh.Bounds);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                ReferenceShapePresetStore.LoadAsync(preset, changed.SourceSha256, actor, CancellationToken.None));
            Assert.AreEqual(triangle + "# revision", File.ReadAllText(obj));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void ReadWithHash_Canceled_DoesNotOpenFile()
    {
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            ObjMeshReader.ReadWithHash("missing.obj", new CancellationToken(true)));
    }
}

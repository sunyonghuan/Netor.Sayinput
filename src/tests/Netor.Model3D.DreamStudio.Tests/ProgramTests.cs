using Microsoft.VisualStudio.TestTools.UnitTesting;
using StudioProgram = Netor.Model3D.DreamStudio.Program;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ProgramTests
{
    [TestMethod]
    public void ResolveStudioMesh_ExistingLaunches_DoNotEnterReferenceMode()
    {
        Assert.IsNull(StudioProgram.ResolveStudioMesh(null));
        Assert.IsNull(StudioProgram.ResolveStudioMesh([]));
        Assert.IsNull(StudioProgram.ResolveStudioMesh(["local workspace"]));
        Assert.IsNull(StudioProgram.ResolveStudioMesh(["--mesh", "one.obj", "two.obj"]));
    }

    [TestMethod]
    public void ResolveStudioMesh_SinglePath_PreservesUnicodeAndSpaces()
    {
        const string path = "样例 02/去装饰.obj";
        Assert.AreEqual(path, StudioProgram.ResolveStudioMesh(["--studio-mesh", path]));
    }

    [TestMethod]
    public void ResolveStudioMesh_InvalidArguments_NeverFallBackToEditableWorkspace()
    {
        Assert.AreEqual(string.Empty, StudioProgram.ResolveStudioMesh(["--studio-mesh"]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveStudioMesh(["--studio-mesh", "--mesh"]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveStudioMesh(["--studio-mesh", "   "]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveStudioMesh(["--studio-mesh", "a.obj", "b.obj"]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveStudioMesh(["workspace", "--studio-mesh", "a.obj"]));
    }

    [TestMethod]
    public void ResolveShapeMesh_OnlyExplicitSingleFile_LeavesReadOnlyRoutesAlone()
    {
        Assert.IsNull(StudioProgram.ResolveShapeMesh([]));
        Assert.IsNull(StudioProgram.ResolveShapeMesh(["--studio-mesh", "single.obj"]));
        Assert.IsNull(StudioProgram.ResolveShapeMesh(["--mesh", "single.obj"]));
        Assert.IsNull(StudioProgram.ResolveStudioMesh(["--shape-mesh", "single.obj"]));
        Assert.AreEqual("站姿 02.obj", StudioProgram.ResolveShapeMesh(["--shape-mesh", "站姿 02.obj"]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveShapeMesh(["--shape-mesh"]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveShapeMesh(["--mesh", "--shape-mesh", "file.obj"]));
        Assert.AreEqual(string.Empty, StudioProgram.ResolveShapeMesh(["--shape-mesh", "a.obj", "b.obj"]));
    }

    [TestMethod]
    public void ResolveShapeLaunch_EmptyLaunchNeverFallsBackToOldWorkspace()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string expected = Path.Combine(root.FullName, "models", "02-Hairless.obj");
            Assert.AreEqual(expected, StudioProgram.ResolveShapeLaunch([], root.FullName));
            string path = Path.Combine(root.CreateSubdirectory("models").FullName, "02-Hairless.obj");
            Assert.AreEqual(path, StudioProgram.ResolveShapeLaunch(null, root.FullName));
            // 即使文件损坏也应走调参窗口报错，不打开工作包。
            File.WriteAllText(path, "invalid");
            Assert.AreEqual(path, StudioProgram.ResolveShapeLaunch([], root.FullName));
            Assert.AreEqual(path, StudioProgram.ResolveShapeLaunch(null, root.FullName));
            Assert.IsNull(StudioProgram.ResolveShapeLaunch(["--workspace"], root.FullName));
            Assert.IsNull(StudioProgram.ResolveShapeLaunch([root.FullName], root.FullName));
            Assert.IsNull(StudioProgram.ResolveShapeLaunch(["--mesh", "a.obj"], root.FullName));
            Assert.IsNull(StudioProgram.ResolveShapeLaunch(["--studio-mesh", "b.obj"], root.FullName));
            Assert.AreEqual("c.obj", StudioProgram.ResolveShapeLaunch(["--shape-mesh", "c.obj"], root.FullName));
            Assert.AreEqual(string.Empty, StudioProgram.ResolveShapeLaunch(["--shape-mesh"], root.FullName));
        }
        finally { root.Delete(true); }
    }
}

using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Rendering;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class UvMappingTests
{
    [TestMethod]
    public void FigureSurface_Build_GeneratesUvForEveryVertex()
    {
        var surface = new FigureSurface();
        surface.Point(new(0, 0, 1));
        surface.Point(new(1, 1, 0));
        surface.Point(new(0, 2, -1));
        surface.Join([0, 1, 2], [0, 1, 2]);

        using BufferGeometry geometry = surface.Build(out _);
        VertexAttribute? uv = geometry.GetAttribute(BufferGeometry.Uv);
        Assert.IsNotNull(uv);
        Assert.AreEqual(surface.Count * 2, uv.FloatData.Length);
        for (int i = 0; i < uv.FloatData.Length; i++)
            Assert.IsTrue(float.IsFinite(uv.FloatData[i]) && uv.FloatData[i] >= 0f && uv.FloatData[i] <= 1f);
    }

    [TestMethod]
    public void FigureSurface_UvUsesLocalVerticalRange()
    {
        var surface = new FigureSurface();
        surface.Point(new(0, 10, 1));
        surface.Point(new(0, 20, 1));
        surface.Point(new(0, 30, 1));
        surface.Join([0, 1, 2], [0, 1, 2]);

        using BufferGeometry geometry = surface.Build(out _);
        VertexAttribute uv = geometry.GetAttribute(BufferGeometry.Uv)!;
        Assert.AreEqual(0f, uv.FloatData[1], 1e-6f);
        Assert.AreEqual(1f, uv.FloatData[5], 1e-6f);
    }
}

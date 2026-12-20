using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Rendering;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class FigureSurfaceTests
{
    [TestMethod]
    [DataRow(false, 1f)]
    [DataRow(true, -1f)]
    public void FairRings_UsesNonUniformHeightWithoutMovingEndsOrFeedingBack(bool depthOnly, float direction)
    {
        var surface = new FigureSurface();
        int[]? previous = null;
        foreach (var (height, radius) in new[] { (0f, 1f), (1f, 3f), (4f, 2f), (5f, 1f) })
        {
            var row = surface.Loop(4, a => new Vector3(MathF.Sin(a) * radius, direction * height, MathF.Cos(a) * radius));
            if (previous is not null) surface.Join(previous, row);
            previous = row;
        }

        surface.FairRings(0, 4, 4, .5f, depthOnly);
        using var geometry = surface.Build(out _);
        var points = geometry.GetAttribute(BufferGeometry.Position)!;
        Assert.AreEqual(16, points.Count);
        Assert.AreEqual(Vector3.UnitZ, points.GetVector3(0));
        Assert.AreEqual(new Vector3(0, direction * 5, 1), points.GetVector3(12));
        Assert.AreEqual(direction, points.GetVector3(4).Y);
        Assert.AreEqual(2.125f, points.GetVector3(4).Z, 1e-6f);
        Assert.AreEqual(1.75f, points.GetVector3(8).Z, 1e-6f);
        Assert.AreEqual(depthOnly ? 3f : 2.125f, points.GetVector3(5).X, 1e-6f);
    }
}

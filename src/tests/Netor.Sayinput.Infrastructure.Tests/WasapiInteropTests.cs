using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class WasapiInteropTests
{
    [TestMethod]
    public void PropVariant_MatchesWindows64BitLayout()
    {
        Assert.AreEqual(24, Marshal.SizeOf<PropVariant>());
        Assert.AreEqual(0, (int)Marshal.OffsetOf<PropVariant>(nameof(PropVariant.VariantType)));
        Assert.AreEqual(8, (int)Marshal.OffsetOf<PropVariant>(nameof(PropVariant.Pointer)));
    }
}

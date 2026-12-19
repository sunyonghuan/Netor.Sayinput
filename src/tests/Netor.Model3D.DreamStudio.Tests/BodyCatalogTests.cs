using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class BodyCatalogTests
{
    // DS-03 08 §2: keep the oracle independent of the implementation's whitelist and fallback range.
    private static readonly (string Key, double Min, double Max)[] Legacy =
    [
        ("height", .88, 1.10), ("headScale", .86, 1.22), ("headWidth", .88, 1.12),
        ("faceWidth", .88, 1.12), ("faceLength", .88, 1.12), ("eyeSpacing", .83, 1.17),
        ("eyeSize", .70, 1.30), ("noseHeight", .70, 1.30), ("mouthWidth", .70, 1.30),
        ("neckLength", .83, 1.17), ("shoulderWidth", .83, 1.17), ("chestWidth", .83, 1.17),
        ("torsoLength", .83, 1.17), ("waistWidth", .83, 1.17), ("upperArmLength", .83, 1.17),
        ("forearmLength", .83, 1.17), ("palmWidth", .70, 1.30), ("fingerLength", .70, 1.30),
        ("legSpacing", .83, 1.17), ("thighLength", .83, 1.17), ("calfLength", .83, 1.17),
        ("footLength", .83, 1.17), ("footWidth", .83, 1.17)
    ];

    private static readonly (string Key, double Min, double Max)[] Added =
    [
        ("shoulderSlope", .80, 1.20), ("chestDepth", .88, 1.12), ("waistDepth", .88, 1.12),
        ("hipWidth", .88, 1.12), ("hipDepth", .88, 1.12),
        ("upperArmWidth", .88, 1.12), ("forearmWidth", .88, 1.12),
        ("thighWidth", .88, 1.12), ("calfWidth", .88, 1.12),
        ("foreheadHeight", .88, 1.12), ("foreheadDepth", .88, 1.12),
        ("cheekWidth", .88, 1.12), ("cheekDepth", .88, 1.12),
        ("jawWidth", .88, 1.12), ("chinLength", .88, 1.12), ("chinDepth", .88, 1.12),
        ("earHeight", .88, 1.12), ("earSpread", .88, 1.12),
        ("eyeTilt", .80, 1.20), ("eyeDepth", .80, 1.20), ("lidHeight", .80, 1.20), ("irisSize", .80, 1.20),
        ("browHeight", .80, 1.20), ("browArch", .80, 1.20), ("browLength", .80, 1.20),
        ("noseBridge", .80, 1.20), ("noseWing", .80, 1.20), ("noseTip", .80, 1.20),
        ("upperLip", .80, 1.20), ("lowerLip", .80, 1.20), ("lipCurve", .80, 1.20), ("lipDepth", .80, 1.20),
        ("skinR", 0, 1.30), ("skinG", 0, 1.30), ("skinB", 0, 1.30),
        ("skinLight", .70, 1.30), ("skinWarmth", .80, 1.20), ("skinGloss", 0, 2),
        ("browR", 0, 1.30), ("browG", 0, 1.30), ("browB", 0, 1.30),
        ("irisR", 0, 1.30), ("irisG", 0, 1.30), ("irisB", 0, 1.30),
        ("lipR", 0, 1.30), ("lipG", 0, 1.30), ("lipB", 0, 1.30)
    ];

    private readonly StudioPackage _pack = PackageCodec.Defaults();

    public static IEnumerable<(string Key, double Min, double Max)> Bounds() => Legacy.Concat(Added);

    [TestMethod]
    public void Defaults_EmbeddedV1_KeepsSparseBodiesAndEmptyWear()
    {
        var bytes = PackageCodec.Encode(_pack);
        var read = PackageCodec.Decode(bytes);

        Assert.AreEqual(1, read.SchemaVersion);
        Assert.AreEqual("q-v1", read.Rig);
        Assert.AreEqual("jiangxue", read.StartCharacter);
        Assert.HasCount(2, read.Characters);
        AssertBody(read.Characters[0], new() { ["height"] = 1, ["headScale"] = 1, ["faceWidth"] = 1 });
        Assert.AreEqual("xiaoyue", read.Characters[1].Id);
        AssertBody(read.Characters[1], new()
        {
            ["headScale"] = 1.02, ["faceWidth"] = .93, ["height"] = 1.04,
            ["calfLength"] = 1.1, ["faceLength"] = 1.05, ["eyeSize"] = .9
        });
        foreach (var actor in read.Characters)
        {
            Assert.IsEmpty(actor.Wear);
            foreach (var spec in Added) Assert.AreEqual(1f, actor.Size(spec.Key), spec.Key);
        }
        CollectionAssert.AreEqual(bytes, PackageCodec.Encode(read));
    }

    [TestMethod]
    public void Decode_MissingAndSparseBody_PreservesExplicitWearWithoutFillingDefaults()
    {
        var bare = _pack.Characters[0] with { Body = null };
        var dressed = _pack.Characters[1] with
        {
            Body = new() { ["headScale"] = 1.12, ["calfLength"] = .97123 },
            Wear = ["moon-dress", "wide-r", "bell-l"]
        };
        byte[] source = FixtureBytes(_pack with { Characters = [bare, dressed] });
        byte[] input = [.. source];

        var editor = new StudioSession(PackageCodec.Decode(input));
        var second = editor.Package.Characters[1];

        Assert.IsFalse(editor.Dirty);
        Assert.IsEmpty(editor.Actor.Wear);
        foreach (var spec in Bounds()) Assert.AreEqual(1f, editor.Actor.Size(spec.Key), spec.Key);
        Assert.IsNull(editor.Actor.Body);
        Assert.AreEqual(1f, second.Size("height"));
        foreach (var spec in Added) Assert.AreEqual(1f, second.Size(spec.Key), spec.Key);
        AssertBody(second, dressed.Body);
        CollectionAssert.AreEqual(dressed.Wear, second.Wear);
        Assert.AreEqual("wide-r", Wardrobe.Bind(editor.Package.Parts, second.Wear)["arm.sleeve.R"].Id);
        CollectionAssert.AreEqual(source, input);
        CollectionAssert.AreEqual(source, PackageCodec.Encode(editor.Package));
    }

    [TestMethod]
    public void Dimensions_V1_AppendsExactlyTheNewKeysInOrder()
    {
        string[] expected = Bounds().Select(spec => spec.Key).ToArray();

        Assert.HasCount(23, Legacy);
        Assert.HasCount(47, Added);
        Assert.HasCount(70, expected.Distinct(StringComparer.Ordinal).ToArray());
        CollectionAssert.AreEqual(expected, PackageRules.Dimensions);
    }

    [TestMethod]
    [DynamicData(nameof(Bounds))]
    public void RoundTrip_ClosedBounds_PreservesBothEndpoints(string key, double min, double max)
    {
        var low = _pack.Characters[0].Resize(key, min);
        var high = _pack.Characters[1].Resize(key, max);
        var candidate = _pack with { Characters = [low, high] };

        var read = PackageCodec.Decode(PackageCodec.Encode(candidate));

        Assert.AreEqual(min, read.Characters[0].Body![key], key);
        Assert.AreEqual(max, read.Characters[1].Body![key], key);
        Assert.AreEqual((min, max), PackageRules.Range(key), key);
    }

    [TestMethod]
    public void Resize_SingleNewKey_RoundTripsWithoutMutatingSource()
    {
        byte[] original = PackageCodec.Encode(_pack);
        var changed = _pack.Characters[0].Resize("shoulderSlope", 1.0625);
        var copy = _pack with { Characters = [changed, _pack.Characters[1]] };

        var read = PackageCodec.Decode(PackageCodec.Encode(copy));

        Assert.AreNotSame(_pack.Characters[0].Body, changed.Body);
        Assert.AreEqual(1.0625, read.Characters[0].Body!["shoulderSlope"]);
        CollectionAssert.AreEqual(original, PackageCodec.Encode(_pack));
    }

    [TestMethod]
    public void Decode_AllNewKeys_PreservesOffStepValuesAndWear()
    {
        var actor = _pack.Characters[1];
        var values = new Dictionary<string, double>(actor.Body!);
        for (int i = 0; i < Added.Length; i++) values.Add(Added[i].Key, 1.000123 + i * .001);
        var dressed = actor with { Body = values, Wear = ["night", "red-top", "slim-l"] };
        byte[] source = FixtureBytes(_pack with { Characters = [_pack.Characters[0], dressed] });

        var decoded = PackageCodec.Decode(source);
        var read = PackageCodec.Decode(PackageCodec.Encode(decoded));

        Assert.AreEqual(1, read.SchemaVersion);
        Assert.AreEqual("q-v1", read.Rig);
        AssertBody(read.Characters[1], values);
        CollectionAssert.AreEqual(dressed.Wear, read.Characters[1].Wear);
        CollectionAssert.AreEqual(source, PackageCodec.Encode(read));
    }

    [TestMethod]
    [DataRow("skin")]
    [DataRow("brow")]
    [DataRow("iris")]
    [DataRow("lip")]
    public void RoundTrip_BlackRgb_KeepsAllThreeZeros(string prefix)
    {
        var actor = _pack.Characters[0].Resize(prefix + "R", 0).Resize(prefix + "G", 0).Resize(prefix + "B", 0);
        var candidate = _pack with { Characters = [actor, _pack.Characters[1]] };

        var read = PackageCodec.Decode(PackageCodec.Encode(candidate)).Characters[0];

        foreach (char channel in "RGB")
        {
            string key = prefix + channel;
            Assert.AreEqual(0d, read.Body![key], key);
            Assert.AreEqual(0f, read.Size(key), key);
        }
        Assert.HasCount(_pack.Characters[0].Body!.Count + 3, read.Body!);
    }

    [TestMethod]
    [DataRow("unknownShape")]
    [DataRow("Height")]
    [DataRow("ShoulderSlope")]
    [DataRow("irisr")]
    [DataRow("legLength")]
    public void Validate_ForbiddenKey_RejectsWholePackageAtField(string key)
    {
        AssertRejected(key, 1d);
    }

    [TestMethod]
    [DynamicData(nameof(Bounds))]
    public void Validate_JustOutsideBounds_RejectsWithoutClamping(string key, double min, double max)
    {
        AssertRejected(key, Math.BitDecrement(min));
        AssertRejected(key, Math.BitIncrement(max));
    }

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(double.NegativeInfinity)]
    public void Validate_NonFinite_RejectsBeforeJsonSerialization(double value)
    {
        AssertRejected("height", value);
        AssertRejected("skinGloss", value);
    }

    [TestMethod]
    public void Resize_LegLength_StoresOnlyProportionalSegments()
    {
        var actor = _pack.Characters[0].Resize("thighLength", 1).Resize("calfLength", .9);
        var resized = actor.Resize("legLength", 1.05);
        var candidate = _pack with { Characters = [resized, _pack.Characters[1]] };

        byte[] bytes = PackageCodec.Encode(candidate);
        using var json = JsonDocument.Parse(bytes);
        var read = PackageCodec.Decode(bytes).Characters[0];

        Assert.DoesNotContain("legLength", PackageRules.Dimensions);
        Assert.IsFalse(json.RootElement.GetProperty("characters")[0].GetProperty("body").TryGetProperty("legLength", out _));
        Assert.DoesNotContain("legLength", read.Body!.Keys);
        Assert.AreEqual(1.10526, read.Body["thighLength"]);
        Assert.AreEqual(.99474, read.Body["calfLength"]);
        Assert.AreEqual(.9, actor.Body!["calfLength"]);
    }

    private static void AssertBody(Character actor, Dictionary<string, double> expected)
    {
        Assert.IsNotNull(actor.Body);
        Assert.HasCount(expected.Count, actor.Body);
        foreach (var (key, value) in expected)
        {
            Assert.AreEqual(value, actor.Body[key], key);
            Assert.AreEqual((float)value, actor.Size(key), key);
        }
    }

    // Construct external input without passing through the writer's validation first.
    private static byte[] FixtureBytes(StudioPackage pack) =>
        JsonSerializer.SerializeToUtf8Bytes(pack, StudioJsonContext.Strict.StudioPackage);

    private void AssertRejected(string key, double value)
    {
        var second = _pack.Characters[1] with { Body = new() { [key] = value } };
        var candidate = _pack with { Characters = [_pack.Characters[0], second] };

        AssertField(() => PackageRules.Validate(candidate));
        AssertField(() => PackageCodec.Encode(candidate));
        if (double.IsFinite(value))
        {
            byte[] input = FixtureBytes(candidate);
            AssertField(() => PackageCodec.Decode(input));
        }

        void AssertField(Action action)
        {
            var error = Assert.Throws<InvalidDataException>(action, $"{key} = {value:R}");
            Assert.Contains("characters[1]", error.Message);
            Assert.Contains($".body.{key}", error.Message);
        }
    }
}

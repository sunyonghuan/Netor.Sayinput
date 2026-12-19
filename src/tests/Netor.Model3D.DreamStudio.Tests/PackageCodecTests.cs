using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class PackageCodecTests
{
    [TestMethod]
    public void EmbeddedLibrary_RoundTripsWithoutReflectionOrPlayerState()
    {
        var pack = PackageCodec.Defaults();
        var bytes = PackageCodec.Encode(pack);
        var read = PackageCodec.Decode(bytes);

        Assert.IsFalse(JsonSerializer.IsReflectionEnabledByDefault);
        CollectionAssert.AreEqual(bytes, PackageCodec.Encode(read));
        Assert.AreEqual(1.0, read.Characters[0].Body!["headScale"]);
        Assert.AreEqual(.93, read.Characters[1].Body!["faceWidth"]);
        Assert.AreEqual(.65, read.Clips[0].Tracks[1].Keys[1][1]);
        Assert.IsFalse(Encoding.UTF8.GetString(bytes).Contains("position", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void MinimalExternalPackage_DoesNotMergeBuiltins()
    {
        var data = """
            {"schemaVersion":1,"rig":"q-v1","startCharacter":"cat","characters":[{"id":"cat","name":"猫","wear":[]}],
            "parts":[],"outfits":[],"clips":[]}
            """;
        var read = PackageCodec.Decode(Encoding.UTF8.GetBytes("\uFEFF" + data));

        Assert.AreEqual(1, read.Characters.Length);
        Assert.AreEqual(1f, read.Characters[0].Size("headScale"));
        Assert.IsEmpty(read.Parts);
        Assert.IsEmpty(read.Clips);
    }

    [TestMethod]
    [DataRow("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1")]
    [DataRow("\"rig\": \"q-v1\"", "\"unknown\": 3")]
    [DataRow("\"rig\": \"q-v1\"", "\"rig\": null")]
    [DataRow("\"headScale\": 1", "\"headScale\": 1, \"headScale\": 0.95")]
    [DataRow("\"characters\": [", "\"characters\": null, \"ignored\": [")]
    public void InvalidJsonMember_RejectsWholePackage(string from, string to)
    {
        string json = Encoding.UTF8.GetString(PackageCodec.Encode(PackageCodec.Defaults()));
        byte[] bytes = Encoding.UTF8.GetBytes(json.Replace(from, to));

        Assert.AreNotEqual(json, Encoding.UTF8.GetString(bytes));
        Assert.Throws<JsonException>(() => PackageCodec.Decode(bytes));
    }

    [TestMethod]
    [DataRow("version")]
    [DataRow("start")]
    [DataRow("rig")]
    [DataRow("slot")]
    [DataRow("width")]
    [DataRow("color")]
    [DataRow("body")]
    [DataRow("wear")]
    [DataRow("overlap")]
    [DataRow("duplicates")]
    [DataRow("nullItem")]
    public void InvalidData_RejectsEvenUnequippedParts(string field)
    {
        var p = PackageCodec.Defaults();
        var invalid = field switch
        {
            "version" => p with { SchemaVersion = 2 },
            "start" => p with { StartCharacter = "JiangXue" },
            "rig" => p with { Rig = "q-v2" },
            "slot" => p with { Parts = [.. p.Parts, new Part("u", ["shoe.R"], "sleeve", "#123ABC")] },
            "width" => p with { Parts = [.. p.Parts, new Part("u", ["arm.sleeve.L"], "sleeve", "#123ABC", double.NaN)] },
            "color" => p with { Parts = [.. p.Parts, new Part("u", ["head.hair"], "buns", "#12ZABC")] },
            "body" => p with { Characters = [p.Characters[0].Resize("palmWidth", .02)] },
            "wear" => p with { Characters = [p.Characters[0] with { Wear = ["missing"] }] },
            "overlap" => p with { Outfits = [new Outfit("bad", ["moon-dress", "red-top"])] },
            "duplicates" => p with { Clips = [.. p.Clips, p.Clips[0]] },
            _ => p with { Parts = [null!] }
        };

        Assert.Throws<InvalidDataException>(() => PackageCodec.Encode(invalid));
    }
}

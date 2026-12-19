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
        var decoded = PackageCodec.Decode(bytes);
        var read = decoded.Package;

        Assert.IsFalse(JsonSerializer.IsReflectionEnabledByDefault);
        CollectionAssert.AreEqual(bytes, PackageCodec.Encode(read));
        Assert.AreEqual(3, decoded.SourceVersion);
        Assert.AreEqual(3, read.SchemaVersion);
        Assert.AreEqual("q-v2", read.Rig);
        Assert.AreEqual("jiangxue", read.Character.Id);
        Assert.AreEqual(1.0, read.Character.Body!["headScale"]);
        Assert.AreEqual(.65, read.Clips[0].Tracks[1].Keys[1][1]);
        Assert.IsFalse(Encoding.UTF8.GetString(bytes).Contains("position", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void MinimalExternalPackage_DoesNotMergeBuiltins()
    {
        var data = """
            {"schemaVersion":3,"rig":"q-v2","character":{"id":"cat","name":"猫","wear":[]},
            "parts":[],"outfits":[],"clips":[]}
            """;
        var decoded = PackageCodec.Decode(Encoding.UTF8.GetBytes("\uFEFF" + data));
        var read = decoded.Package;

        Assert.AreEqual(3, decoded.SourceVersion);
        Assert.AreEqual(3, read.SchemaVersion);
        Assert.AreEqual("q-v2", read.Rig);
        Assert.AreEqual("cat", read.Character.Id);
        Assert.AreEqual(1f, read.Character.Size("headScale"));
        Assert.IsEmpty(read.Parts);
        Assert.IsEmpty(read.Clips);
    }

    [TestMethod]
    [DataRow("q-v1")]
    [DataRow("q-v2")]
    public void LegacyV2Package_ReadsAndConvertsToV3InMemory(string rig)
    {
        string json = $$"""
            {"schemaVersion":2,"rig":"{{rig}}","character":{"id":"cat","name":"猫","wear":[]},
            "parts":[],"outfits":[],"clips":[]}
            """;
        var decoded = PackageCodec.Decode(Encoding.UTF8.GetBytes(json));

        Assert.AreEqual(2, decoded.SourceVersion);
        Assert.AreEqual(3, decoded.Package.SchemaVersion);
        Assert.AreEqual("q-v2", decoded.Package.Rig);
        Assert.AreEqual("cat", decoded.Package.Character.Id);
        Assert.IsEmpty(decoded.Discarded);

        var reencoded = PackageCodec.Decode(PackageCodec.Encode(decoded.Package));
        Assert.AreEqual(3, reencoded.SourceVersion);
        Assert.AreEqual(3, reencoded.Package.SchemaVersion);
        Assert.AreEqual("q-v2", reencoded.Package.Rig);
    }

    [TestMethod]
    public void LegacySingleCharacterPackage_ReadsWithoutDiscard()
    {
        const string json = """
            {"schemaVersion":1,"rig":"q-v1","startCharacter":"cat","characters":[{"id":"cat","name":"猫","wear":[]}],
            "parts":[],"outfits":[],"clips":[]}
            """;
        var decoded = PackageCodec.Decode(Encoding.UTF8.GetBytes(json));

        Assert.AreEqual(1, decoded.SourceVersion);
        Assert.AreEqual(3, decoded.Package.SchemaVersion);
        Assert.AreEqual("q-v2", decoded.Package.Rig);
        Assert.AreEqual("cat", decoded.Package.Character.Id);
        Assert.IsEmpty(decoded.Discarded);
    }

    [TestMethod]
    public void LegacyMultiCharacterPackage_KeepsStartCharacterAndReportsDiscarded()
    {
        const string json = """
            {"schemaVersion":1,"rig":"q-v1","startCharacter":"b","characters":[
              {"id":"a","name":"甲","wear":[]},{"id":"b","name":"乙","wear":[]},{"id":"c","name":"丙","wear":[]}],
            "parts":[],"outfits":[],"clips":[]}
            """;
        var decoded = PackageCodec.Decode(Encoding.UTF8.GetBytes(json));

        Assert.AreEqual(1, decoded.SourceVersion);
        Assert.AreEqual(3, decoded.Package.SchemaVersion);
        Assert.AreEqual("q-v2", decoded.Package.Rig);
        Assert.AreEqual("b", decoded.Package.Character.Id);
        CollectionAssert.AreEqual(new[] { "甲", "丙" }, decoded.Discarded);
    }

    [TestMethod]
    public void Decode_ReportsTheVersionWrittenInTheFile()
    {
        // 来源版本用于“保存前确认升级”：v1、v2 均会触发升级为 v3 的确认提示。
        const string legacyV1 = """"{"schemaVersion":1,"rig":"q-v1","startCharacter":"cat","characters":[{"id":"cat","name":"猫","wear":[]}],"parts":[],"outfits":[],"clips":[]}"""";
        Assert.AreEqual(1, PackageCodec.Decode(Encoding.UTF8.GetBytes(legacyV1)).SourceVersion);

        const string legacyV2 = """"{"schemaVersion":2,"rig":"q-v1","character":{"id":"cat","name":"猫","wear":[]},"parts":[],"outfits":[],"clips":[]}"""";
        Assert.AreEqual(2, PackageCodec.Decode(Encoding.UTF8.GetBytes(legacyV2)).SourceVersion);

        byte[] current = PackageCodec.Encode(PackageCodec.Defaults());
        Assert.AreEqual(3, PackageCodec.Decode(current).SourceVersion);
    }

    [TestMethod]
    public void UpgradedPackage_EncodesAsVersion3()
    {
        const string legacy = """"{"schemaVersion":1,"rig":"q-v1","startCharacter":"cat","characters":[{"id":"cat","name":"猫","wear":[]}],"parts":[],"outfits":[],"clips":[]}"""";
        var decoded = PackageCodec.Decode(Encoding.UTF8.GetBytes(legacy));

        var saved = PackageCodec.Decode(PackageCodec.Encode(decoded.Package));

        Assert.AreEqual(3, saved.SourceVersion);
        Assert.AreEqual(3, saved.Package.SchemaVersion);
        Assert.AreEqual("q-v2", saved.Package.Rig);
        Assert.AreEqual("cat", saved.Package.Character.Id);
    }

    [TestMethod]
    [DataRow("{\"schemaVersion\":1,\"rig\":\"q-v1\",\"startCharacter\":\"missing\",\"characters\":[{\"id\":\"a\",\"name\":\"甲\",\"wear\":[]}],\"parts\":[],\"outfits\":[],\"clips\":[]}", "startCharacter")]
    [DataRow("{\"schemaVersion\":1,\"rig\":\"q-v1\",\"startCharacter\":\"a\",\"characters\":[],\"parts\":[],\"outfits\":[],\"clips\":[]}", "characters")]
    [DataRow("{\"schemaVersion\":0,\"rig\":\"q-v2\",\"character\":{\"id\":\"a\",\"name\":\"甲\",\"wear\":[]},\"parts\":[],\"outfits\":[],\"clips\":[]}", "schemaVersion")]
    [DataRow("{\"schemaVersion\":4,\"rig\":\"q-v2\",\"character\":{\"id\":\"a\",\"name\":\"甲\",\"wear\":[]},\"parts\":[],\"outfits\":[],\"clips\":[]}", "schemaVersion")]
    [DataRow("{\"schemaVersion\":3,\"rig\":\"q-v1\",\"character\":{\"id\":\"a\",\"name\":\"甲\",\"wear\":[]},\"parts\":[],\"outfits\":[],\"clips\":[]}", "rig")]
    [DataRow("{\"schemaVersion\":2,\"rig\":\"q-v3\",\"character\":{\"id\":\"a\",\"name\":\"甲\",\"wear\":[]},\"parts\":[],\"outfits\":[],\"clips\":[]}", "rig")]
    [DataRow("{\"schemaVersion\":3,\"rig\":\"q-v2\",\"parts\":[],\"outfits\":[],\"clips\":[]}", "character", "json")]
    public void InvalidPackage_LocatesTheOffendingField(string json, string field, string kind = "data")
    {
        // 缺少 character 时在反序列化阶段即被拒绝（JsonException）；其余由校验定位（InvalidDataException）。
        if (kind == "json")
        {
            Assert.Throws<JsonException>(() => PackageCodec.Decode(Encoding.UTF8.GetBytes(json)));
            return;
        }
        var error = Assert.Throws<InvalidDataException>(() => PackageCodec.Decode(Encoding.UTF8.GetBytes(json)));
        StringAssert.Contains(error.Message, field);
    }

    [TestMethod]
    public void NewPackage_StillRejectsLegacyCharactersField()
    {
        const string json = """
            {"schemaVersion":3,"rig":"q-v2","character":{"id":"a","name":"甲","wear":[]},"characters":[],
            "parts":[],"outfits":[],"clips":[]}
            """;
        Assert.Throws<JsonException>(() => PackageCodec.Decode(Encoding.UTF8.GetBytes(json)).Package);
    }

    [TestMethod]
    [DataRow("\"schemaVersion\": 3", "\"schemaVersion\": 3, \"schemaVersion\": 3")]
    [DataRow("\"rig\": \"q-v2\"", "\"unknown\": 3")]
    [DataRow("\"rig\": \"q-v2\"", "\"rig\": null")]
    [DataRow("\"headScale\": 1", "\"headScale\": 1, \"headScale\": 0.95")]
    [DataRow("\"character\": {", "\"character\": null, \"ignored\": [")]
    public void InvalidJsonMember_RejectsWholePackage(string from, string to)
    {
        string json = Encoding.UTF8.GetString(PackageCodec.Encode(PackageCodec.Defaults()));
        byte[] bytes = Encoding.UTF8.GetBytes(json.Replace(from, to));

        Assert.AreNotEqual(json, Encoding.UTF8.GetString(bytes));
        Assert.Throws<JsonException>(() => PackageCodec.Decode(bytes).Package);
    }

    [TestMethod]
    [DataRow("version")]
    [DataRow("version2")]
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
            "version" => p with { SchemaVersion = 1 },
            "version2" => p with { SchemaVersion = 2 },
            "start" => p with { Character = p.Character with { Id = "Jiang\u0001xue" } },
            "rig" => p with { Rig = "q-v1" },
            "slot" => p with { Parts = [.. p.Parts, new Part("u", ["shoe.R"], "sleeve", "#123ABC")] },
            "width" => p with { Parts = [.. p.Parts, new Part("u", ["arm.sleeve.L"], "sleeve", "#123ABC", double.NaN)] },
            "color" => p with { Parts = [.. p.Parts, new Part("u", ["head.hair"], "buns", "#12ZABC")] },
            "body" => p with { Character = p.Character.Resize("palmWidth", .02) },
            "wear" => p with { Character = p.Character with { Wear = ["missing"] } },
            "overlap" => p with { Outfits = [new Outfit("bad", ["moon-dress", "red-top"])] },
            "duplicates" => p with { Clips = [.. p.Clips, p.Clips[0]] },
            _ => p with { Parts = [null!] }
        };

        Assert.Throws<InvalidDataException>(() => PackageCodec.Encode(invalid));
    }
}

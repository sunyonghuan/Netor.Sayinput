using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests.Integration;

[TestClass]
[TestCategory("Integration")]
public sealed class ReferenceShapePresetStoreTests
{
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Valid = "{\"version\":1,\"sourceSha256\":\"" + Hash + "\",\"parameters\":{\"height\":1.03}}";
    private readonly Character _actor = new("target", "existing", ["hat"], new() { ["hipWidth"] = .95 });
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    private string Preset => Path.Combine(_folder.FullName, "local.shape.json");

    [TestCleanup]
    public void Cleanup() => _folder.Delete(recursive: true);

    [TestMethod]
    public async Task RoundTrip_SparseParameters_ReplacesOnlyBody()
    {
        var source = new Character("source", "private", ["coat"]).Resize("height", 1.023456789);
        await ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, source, CancellationToken.None);
        var result = await ReferenceShapePresetStore.LoadAsync(Preset, Hash.ToLowerInvariant(), _actor, CancellationToken.None);

        using var document = JsonDocument.Parse(File.ReadAllBytes(Preset));
        var root = document.RootElement;
        Assert.AreEqual(3, root.EnumerateObject().Count());
        Assert.AreEqual(1, root.GetProperty("version").GetInt32());
        Assert.AreEqual(Hash, root.GetProperty("sourceSha256").GetString());
        Assert.AreEqual("height", root.GetProperty("parameters").EnumerateObject().Single().Name);
        Assert.AreEqual(_actor.Id, result.Id);
        Assert.AreEqual(_actor.Name, result.Name);
        Assert.AreSame(_actor.Wear, result.Wear);
        Assert.AreEqual(source.Body!.Single(), result.Body!.Single());
        Assert.AreEqual("hipWidth", _actor.Body!.Single().Key);
    }

    [TestMethod]
    public async Task RoundTrip_AllSupportedLimitsAndReset_OverwritesOnlyPreset()
    {
        var specs = BodyCatalog.All.Where(spec => ReferenceMeshShape.Supports(spec.Key));
        foreach (bool maximum in new[] { false, true })
        {
            var body = specs.ToDictionary(spec => spec.Key, spec => maximum ? spec.Max : spec.Min);
            await ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, _actor with { Body = body }, CancellationToken.None);
            var loaded = await ReferenceShapePresetStore.LoadAsync(Preset, Hash, _actor, CancellationToken.None);
            CollectionAssert.AreEquivalent(body.ToArray(), loaded.Body!.ToArray());
        }

        await ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, _actor with { Body = null }, CancellationToken.None);
        var reset = await ReferenceShapePresetStore.LoadAsync(Preset, Hash, _actor, CancellationToken.None);
        Assert.IsNull(reset.Body);
        Assert.AreEqual(Preset, _folder.GetFiles().Single().FullName);
    }

    [TestMethod]
    [DataRow("\"version\":1", "\"version\":2")]
    [DataRow("\"version\":1", "\"version\":2,\"version\":1")]
    [DataRow("\"version\":1", "\"version\":1,\"path\":\"x.obj\"")]
    [DataRow("\"version\":1,", "")]
    [DataRow("\"sourceSha256\"", "\"SourceSha256\"")]
    [DataRow(Hash, "abc")]
    [DataRow(Hash, "F123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [DataRow("\"parameters\"", "\"parameters\":{},\"parameters\"")]
    [DataRow(",\"parameters\":{\"height\":1.03}", "")]
    [DataRow("{\"height\":1.03}", "null")]
    [DataRow("height", "unknown")]
    [DataRow("height", "irisSize")]
    [DataRow("height", "legLength")]
    [DataRow("height", "Height")]
    [DataRow("height", "height\":1,\"height")]
    [DataRow("height", "height\":1,\"h\\u0065ight")]
    [DataRow("1.03", "1.100001")]
    [DataRow("1.03", "0.87999")]
    [DataRow("1.03", "1e999")]
    [DataRow("1.03", "\"1.03\"")]
    [DataRow("1.03", "null")]
    [DataRow("1.03", "NaN")]
    [DataRow("1.03", "1.03,")]
    public async Task LoadAsync_InvalidPreset_RejectsEntireFile(string search, string replacement)
    {
        string text = Valid.Replace(search, replacement, StringComparison.Ordinal);
        File.WriteAllText(Preset, text);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.LoadAsync(Preset, Hash, _actor, CancellationToken.None));
        Assert.AreEqual("hipWidth", _actor.Body!.Single().Key);
        Assert.AreEqual(text, File.ReadAllText(Preset));
    }

    [TestMethod]
    public async Task LoadAsync_InvalidUtf8_RejectsUndecodableBytes()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Valid);
        bytes[Valid.IndexOf("height", StringComparison.Ordinal)] = 0xFF;
        File.WriteAllBytes(Preset, bytes);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.LoadAsync(Preset, Hash, _actor, CancellationToken.None));
    }

    [TestMethod]
    public async Task LoadAsync_OversizedValidJson_RejectsBeforeParsing()
    {
        File.WriteAllText(Preset, Valid.PadRight(16 * 1024 + 1));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.LoadAsync(Preset, Hash, _actor, CancellationToken.None));
    }

    [TestMethod]
    [DataRow("height", double.NaN)]
    [DataRow("height", double.PositiveInfinity)]
    [DataRow("height", .87)]
    [DataRow("irisSize", 1d)]
    [DataRow("unknown", 1d)]
    public async Task SaveAsAsync_InvalidBody_PreservesPreviousFile(string key, double value)
    {
        File.WriteAllText(Preset, Valid);
        var invalid = _actor.Resize(key, value);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, invalid, CancellationToken.None));
        Assert.AreEqual(Valid, File.ReadAllText(Preset));
        Assert.AreEqual(Preset, _folder.GetFiles().Single().FullName);
    }

    [TestMethod]
    public async Task SaveAndLoad_MatchingNonHexFingerprints_RejectsBoth()
    {
        string bad = new('z', Hash.Length);
        string text = Valid.Replace(Hash, bad, StringComparison.Ordinal);
        File.WriteAllText(Preset, text);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.SaveAsAsync(Preset, bad, _actor, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.LoadAsync(Preset, bad, _actor, CancellationToken.None));
        Assert.AreEqual(text, File.ReadAllText(Preset));
    }

    [TestMethod]
    [DataRow("studio.json")]
    [DataRow("body.json")]
    [DataRow("model.OBJ")]
    [DataRow("model.shape.json.obj")]
    [DataRow("catalog/parts/model.shape.json")]
    [DataRow(".shape.json")]
    public async Task SaveAndLoad_WrongPath_DoesNotTouchFile(string relative)
    {
        string target = Path.Combine(_folder.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, Valid);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.SaveAsAsync(target, Hash, _actor, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReferenceShapePresetStore.LoadAsync(target, Hash, _actor, CancellationToken.None));
        Assert.AreEqual(Valid, File.ReadAllText(target));
    }

    [TestMethod]
    public async Task SaveAndLoad_Canceled_KeepsExistingPreset()
    {
        var canceled = new CancellationToken(true);
        File.WriteAllText(Preset, Valid);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, _actor, canceled));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ReferenceShapePresetStore.LoadAsync(Preset, Hash, _actor, canceled));
        Assert.AreEqual(Valid, File.ReadAllText(Preset));
        Assert.AreEqual(Preset, _folder.GetFiles().Single().FullName);
    }

    [TestMethod]
    public async Task SaveAsAsync_NewDestinationAppears_DoesNotOverwriteOtherFile()
    {
        File.WriteAllText(Preset, "other");
        await Assert.ThrowsAsync<IOException>(() =>
            ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, _actor, CancellationToken.None, overwrite: false));
        Assert.AreEqual("other", File.ReadAllText(Preset));
        Assert.AreEqual(Preset, _folder.GetFiles().Single().FullName);
    }

    [TestMethod]
    public async Task SaveAsAsync_RenameFails_RemovesStagingFile()
    {
        Directory.CreateDirectory(Preset);

        try
        {
            await ReferenceShapePresetStore.SaveAsAsync(Preset, Hash, _actor, CancellationToken.None);
            Assert.Fail("Cannot replace a directory with a preset.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.IsTrue(Directory.Exists(Preset));
            Assert.AreEqual(0, _folder.GetFiles().Length);
        }
    }
}

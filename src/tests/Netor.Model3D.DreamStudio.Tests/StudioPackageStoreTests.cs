using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class StudioPackageStoreTests
{
    [TestMethod]
    public void Constructor_UsesDefaultOrCustomFolderAndSubfolders()
    {
        var defaultStore = new StudioPackageStore();
        string expectedDefault = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "data")));

        Assert.AreEqual(expectedDefault, defaultStore.Folder);
        Assert.AreEqual(Path.Combine(expectedDefault, "studio.json"), defaultStore.FileName);
        Assert.AreEqual("data", defaultStore.DisplayName);
        Assert.AreEqual(Path.Combine(expectedDefault, "catalog"), defaultStore.CatalogFolder);
        Assert.AreEqual(Path.Combine(expectedDefault, "textures"), defaultStore.TexturesFolder);
        Assert.AreEqual(Path.Combine(expectedDefault, "exports"), defaultStore.ExportsFolder);

        string custom = CreateTempDir();
        try
        {
            var customStore = new StudioPackageStore(custom + Path.DirectorySeparatorChar);
            string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(custom));

            Assert.AreEqual(normalized, customStore.Folder);
            Assert.AreEqual(Path.Combine(normalized, "studio.json"), customStore.FileName);
            Assert.AreEqual(Path.GetFileName(normalized), customStore.DisplayName);
            Assert.AreEqual(Path.Combine(normalized, "catalog"), customStore.CatalogFolder);
            Assert.AreEqual(Path.Combine(normalized, "textures"), customStore.TexturesFolder);
            Assert.AreEqual(Path.Combine(normalized, "exports"), customStore.ExportsFolder);
        }
        finally
        {
            DeleteTempDir(custom);
        }
    }

    [TestMethod]
    public void EnsureWorkspaceSeeded_AtDirectoryLimitDoesNotAddThirteenthTexture()
    {
        string dir = CreateTempDir();
        try
        {
            var store = new StudioPackageStore(dir);
            Directory.CreateDirectory(store.TexturesFolder);
            for (int i = 0; i < TextureStore.MaxTextureCount; i++)
                File.WriteAllBytes(Path.Combine(store.TexturesFolder, $"custom_{i}.png"), []);
            store.EnsureWorkspaceSeeded(PackageCodec.Defaults());
            Assert.IsFalse(File.Exists(Path.Combine(store.TexturesFolder, "skin.png")));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void EnsureWorkspaceSeeded_WritesEmbeddedSkinOnceAndPreservesCustomSkin()
    {
        string dir = CreateTempDir();
        try
        {
            var store = new StudioPackageStore(dir);
            var seed = PackageCodec.Defaults();
            string path = Path.Combine(store.TexturesFolder, "skin.png");
            store.EnsureWorkspaceSeeded(seed);
            var embedded = DefaultSkin.Png;
            Assert.IsNotNull(embedded);
            CollectionAssert.AreEqual(embedded, File.ReadAllBytes(path));
            byte[] custom = UvLayout.ExportOrientationTestPng(512);
            File.WriteAllBytes(path, custom);
            Assert.IsFalse(store.EnsureWorkspaceSeeded(seed));
            CollectionAssert.AreEqual(custom, File.ReadAllBytes(path));
            using var preview = Figure.CreateTextures(store.TexturesFolder);
            var skin = preview.Get("skin");
            Assert.IsNotNull(skin);
            Assert.AreEqual(512, skin.Width);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void EnsureWorkspaceSeeded_CreatesStudioJsonSkeletonAndAllCatalogFiles()
    {
        string dir = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dir);

            Assert.IsTrue(store.EnsureWorkspaceSeeded(seed));
            Assert.IsTrue(File.Exists(store.FileName));

            string partsDir = Path.Combine(store.CatalogFolder, "parts");
            string outfitsDir = Path.Combine(store.CatalogFolder, "outfits");
            string clipsDir = Path.Combine(store.CatalogFolder, "clips");

            Assert.IsTrue(Directory.Exists(partsDir));
            Assert.IsTrue(Directory.Exists(outfitsDir));
            Assert.IsTrue(Directory.Exists(clipsDir));
            Assert.IsTrue(Directory.Exists(store.TexturesFolder));
            Assert.IsTrue(Directory.Exists(store.ExportsFolder));

            Assert.AreEqual(seed.Parts.Length, Directory.GetFiles(partsDir, "*.json").Length);
            Assert.AreEqual(seed.Outfits.Length, Directory.GetFiles(outfitsDir, "*.json").Length);
            Assert.AreEqual(seed.Clips.Length, Directory.GetFiles(clipsDir, "*.json").Length);

            foreach (var part in seed.Parts)
            {
                string partFile = Path.Combine(partsDir, $"{part.Id}.json");
                Assert.IsTrue(File.Exists(partFile), $"缺少独立部件文件：{partFile}");
                byte[] raw = File.ReadAllBytes(partFile);
                Assert.IsFalse(raw.AsSpan().StartsWith("\uFEFF"u8), "独立 JSON 文件不应带 UTF-8 BOM");
            }
            foreach (var outfit in seed.Outfits)
                Assert.IsTrue(File.Exists(Path.Combine(outfitsDir, $"{outfit.Id}.json")));
            foreach (var clip in seed.Clips)
                Assert.IsTrue(File.Exists(Path.Combine(clipsDir, $"{clip.Id}.json")));

            // 再次调用不得重复覆盖或报错。
            Assert.IsFalse(store.EnsureWorkspaceSeeded(seed));

            var decoded = store.Read();
            Assert.AreEqual(PackageCodec.CurrentSchemaVersion, decoded.SourceVersion);
            Assert.AreEqual(PackageCodec.CurrentSchemaVersion, decoded.Package.SchemaVersion);
            Assert.AreEqual(PackageCodec.CurrentRig, decoded.Package.Rig);
            Assert.AreEqual("jiangxue", decoded.Package.Character.Id);
            Assert.AreEqual(seed.Parts.Length, decoded.Package.Parts.Length);
            Assert.AreEqual(seed.Outfits.Length, decoded.Package.Outfits.Length);
            Assert.AreEqual(seed.Clips.Length, decoded.Package.Clips.Length);
            Assert.AreEqual(0, store.LastWarnings.Count);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void EnsureWorkspaceSeeded_BackfillsEmptyCatalogWithoutOverwritingExistingStudioJson()
    {
        string dir = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dir);
            byte[] originalBytes = PackageCodec.Encode(CreatePackage("custom", "自定义角色"));
            File.WriteAllBytes(store.FileName, originalBytes);

            Assert.IsTrue(store.EnsureWorkspaceSeeded(seed));
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(store.FileName));

            string partsDir = Path.Combine(store.CatalogFolder, "parts");
            string outfitsDir = Path.Combine(store.CatalogFolder, "outfits");
            string clipsDir = Path.Combine(store.CatalogFolder, "clips");

            Assert.AreEqual(seed.Parts.Length, Directory.GetFiles(partsDir, "*.json").Length);
            Assert.AreEqual(seed.Outfits.Length, Directory.GetFiles(outfitsDir, "*.json").Length);
            Assert.AreEqual(seed.Clips.Length, Directory.GetFiles(clipsDir, "*.json").Length);
            Assert.IsTrue(Directory.Exists(store.TexturesFolder));
            Assert.IsTrue(Directory.Exists(store.ExportsFolder));

            // 修改一个部件文件后再次调用，绝不覆盖。
            string firstPartFile = Path.Combine(partsDir, $"{seed.Parts[0].Id}.json");
            byte[] modifiedPartBytes = Encoding.UTF8.GetBytes("{\"id\":\"pin-camellia-l\",\"slots\":[\"head.pin.L\"],\"shape\":\"camellia\",\"color\":\"#112233\",\"name\":\"用户改色\"}");
            File.WriteAllBytes(firstPartFile, modifiedPartBytes);

            Assert.IsFalse(store.EnsureWorkspaceSeeded(seed));
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(store.FileName));
            CollectionAssert.AreEqual(modifiedPartBytes, File.ReadAllBytes(firstPartFile));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void Read_AndSwitchFolder_MergesModifiedAndAddedCatalogPartsWithoutBreakingNeedsConfirmation()
    {
        string dirA = CreateTempDir();
        string dirB = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dirA);
            store.EnsureWorkspaceSeeded(seed);

            string partsDir = Path.Combine(store.CatalogFolder, "parts");
            var editedTop = new Part("red-top", ["upper.body"], "bodice", "#2266AA", Name: "海蓝交领");
            var addedTop = new Part("emerald-top", ["upper.body"], "bodice", "#1E8E68", Name: "翠微新衣");

            File.WriteAllBytes(
                Path.Combine(partsDir, "red-top.json"),
                JsonSerializer.SerializeToUtf8Bytes(editedTop, StudioJsonContext.Strict.Part));
            File.WriteAllBytes(
                Path.Combine(partsDir, "emerald-top.json"),
                JsonSerializer.SerializeToUtf8Bytes(addedTop, StudioJsonContext.Strict.Part));

            var decoded = store.Read();
            Assert.AreEqual(0, store.LastWarnings.Count);
            Assert.IsFalse(store.NeedsConfirmation());

            var loadedEdited = decoded.Package.Parts.Single(p => p.Id == "red-top");
            Assert.AreEqual("#2266AA", loadedEdited.Color);
            Assert.AreEqual("海蓝交领", loadedEdited.Name);

            var loadedAdded = decoded.Package.Parts.Single(p => p.Id == "emerald-top");
            Assert.AreEqual("#1E8E68", loadedAdded.Color);
            Assert.AreEqual("翠微新衣", loadedAdded.Name);
            Assert.AreEqual(seed.Parts.Length + 1, decoded.Package.Parts.Length);

            // 验证 SwitchFolder 同样加载并合并目标工作区的 catalog/。
            var storeB = new StudioPackageStore(dirB);
            storeB.EnsureWorkspaceSeeded(seed);
            var addedInB = new Part("lotus-belt", ["waist.belt"], "belt", "#E07A5F", Name: "莲纹腰封");
            File.WriteAllBytes(
                Path.Combine(storeB.CatalogFolder, "parts", "lotus-belt.json"),
                JsonSerializer.SerializeToUtf8Bytes(addedInB, StudioJsonContext.Strict.Part));

            var switched = store.SwitchFolder(dirB);
            Assert.AreEqual(0, store.LastWarnings.Count);
            Assert.IsFalse(store.NeedsConfirmation());
            Assert.IsTrue(switched.Package.Parts.Any(p => p.Id == "lotus-belt" && p.Name == "莲纹腰封"));
        }
        finally
        {
            DeleteTempDir(dirA);
            DeleteTempDir(dirB);
        }
    }

    [TestMethod]
    public void Read_WithCorruptCatalogFile_SkipsBadFileLoadsValidPartsAndReportsWarning()
    {
        string dir = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dir);
            store.EnsureWorkspaceSeeded(seed);

            string partsDir = Path.Combine(store.CatalogFolder, "parts");
            File.WriteAllText(Path.Combine(partsDir, "broken-part.json"), "{ invalid json !!!", Encoding.UTF8);

            var validNew = new Part("jade-belt", ["waist.belt"], "belt", "#2E9E8B", Name: "新翠腰带");
            File.WriteAllBytes(
                Path.Combine(partsDir, "jade-belt.json"),
                JsonSerializer.SerializeToUtf8Bytes(validNew, StudioJsonContext.Strict.Part));

            var decoded = store.Read();
            Assert.IsTrue(decoded.Package.Parts.Any(p => p.Id == "jade-belt" && p.Name == "新翠腰带"));
            Assert.AreEqual(seed.Parts.Length + 1, decoded.Package.Parts.Length);
            Assert.AreEqual(1, store.LastWarnings.Count);
            StringAssert.Contains(store.LastWarnings[0], "catalog/parts/broken-part.json");
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void Read_LegacyV1AndV2Files_DoesNotModifyDiskFile()
    {
        string dirV1 = CreateTempDir();
        string dirV2 = CreateTempDir();
        try
        {
            byte[] v1Bytes = Encoding.UTF8.GetBytes("""
                {"schemaVersion":1,"rig":"q-v1","startCharacter":"cat","characters":[{"id":"cat","name":"猫","wear":[]}],"parts":[],"outfits":[],"clips":[]}
                """);
            var storeV1 = new StudioPackageStore(dirV1);
            File.WriteAllBytes(storeV1.FileName, v1Bytes);

            var decodedV1 = storeV1.Read();
            Assert.AreEqual(1, decodedV1.SourceVersion);
            Assert.AreEqual(3, decodedV1.Package.SchemaVersion);
            Assert.AreEqual("q-v2", decodedV1.Package.Rig);
            CollectionAssert.AreEqual(v1Bytes, File.ReadAllBytes(storeV1.FileName));

            byte[] v2Bytes = Encoding.UTF8.GetBytes("""
                {"schemaVersion":2,"rig":"q-v1","character":{"id":"cat","name":"猫","wear":[]},"parts":[],"outfits":[],"clips":[]}
                """);
            var storeV2 = new StudioPackageStore(dirV2);
            File.WriteAllBytes(storeV2.FileName, v2Bytes);

            var decodedV2 = storeV2.Read();
            Assert.AreEqual(2, decodedV2.SourceVersion);
            Assert.AreEqual(3, decodedV2.Package.SchemaVersion);
            Assert.AreEqual("q-v2", decodedV2.Package.Rig);
            CollectionAssert.AreEqual(v2Bytes, File.ReadAllBytes(storeV2.FileName));
        }
        finally
        {
            DeleteTempDir(dirV1);
            DeleteTempDir(dirV2);
        }
    }

    [TestMethod]
    public void SwitchFolder_ReadsTargetAndSaveOnlyWritesToCurrentFolder()
    {
        string dirA = CreateTempDir();
        string dirB = CreateTempDir();
        try
        {
            var packA = CreatePackage("alpha", "角色甲");
            var packB = CreatePackage("beta", "角色乙");
            var packBUpdated = CreatePackage("beta", "角色乙改");

            var store = new StudioPackageStore(dirA);
            store.Save(packA, force: false);
            var readA = store.Read();
            Assert.AreEqual("alpha", readA.Package.Character.Id);
            Assert.AreEqual("角色甲", readA.Package.Character.Name);

            File.WriteAllBytes(Path.Combine(dirB, "studio.json"), PackageCodec.Encode(packB));

            var switched = store.SwitchFolder(dirB);
            Assert.AreEqual("beta", switched.Package.Character.Id);
            Assert.AreEqual("角色乙", switched.Package.Character.Name);
            Assert.AreEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirB)), store.Folder);
            Assert.AreEqual(Path.Combine(store.Folder, "studio.json"), store.FileName);
            Assert.IsFalse(store.NeedsConfirmation());

            byte[] originalABytes = File.ReadAllBytes(Path.Combine(dirA, "studio.json"));
            store.Save(packBUpdated, force: false);

            CollectionAssert.AreEqual(originalABytes, File.ReadAllBytes(Path.Combine(dirA, "studio.json")));
            var rereadB = store.Read();
            Assert.AreEqual("角色乙改", rereadB.Package.Character.Name);
        }
        finally
        {
            DeleteTempDir(dirA);
            DeleteTempDir(dirB);
        }
    }

    [TestMethod]
    public void SwitchFolder_OnMissingEmptyOrCorruptTarget_ThrowsAndPreservesOriginalState()
    {
        string dirA = CreateTempDir();
        string emptyDir = CreateTempDir();
        string corruptDir = CreateTempDir();
        string missingDir = Path.Combine(Path.GetTempPath(), $"dreamstudio-missing-{Guid.NewGuid():N}");
        try
        {
            var packA = CreatePackage("alpha", "角色甲");
            var store = new StudioPackageStore(dirA);
            store.Save(packA, force: false);
            _ = store.Read();

            string originalFolder = store.Folder;
            string originalFile = store.FileName;
            Assert.IsFalse(store.NeedsConfirmation());

            Assert.ThrowsExactly<DirectoryNotFoundException>(() => store.SwitchFolder(missingDir));
            Assert.AreEqual(originalFolder, store.Folder);
            Assert.AreEqual(originalFile, store.FileName);
            Assert.IsFalse(store.NeedsConfirmation());

            Assert.ThrowsExactly<FileNotFoundException>(() => store.SwitchFolder(emptyDir));
            Assert.AreEqual(originalFolder, store.Folder);
            Assert.AreEqual(originalFile, store.FileName);
            Assert.IsFalse(store.NeedsConfirmation());

            File.WriteAllText(Path.Combine(corruptDir, "studio.json"), "{ not valid json", Encoding.UTF8);
            Assert.Throws<JsonException>(() => store.SwitchFolder(corruptDir));
            Assert.AreEqual(originalFolder, store.Folder);
            Assert.AreEqual(originalFile, store.FileName);
            Assert.IsFalse(store.NeedsConfirmation());
        }
        finally
        {
            DeleteTempDir(dirA);
            DeleteTempDir(emptyDir);
            DeleteTempDir(corruptDir);
            DeleteTempDir(missingDir);
        }
    }

    [TestMethod]
    public void NeedsConfirmation_ReturnsTrueAfterExternalModification()
    {
        string dir = CreateTempDir();
        try
        {
            var store = new StudioPackageStore(dir);
            store.Save(CreatePackage("alpha", "角色甲"), force: false);
            Assert.IsFalse(store.NeedsConfirmation());

            var externalPack = CreatePackage("alpha", "外部修改后");
            File.WriteAllBytes(store.FileName, PackageCodec.Encode(externalPack));

            Assert.IsTrue(store.NeedsConfirmation());
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    private static StudioPackage CreatePackage(string id, string name) =>
        new(PackageCodec.CurrentSchemaVersion, PackageCodec.CurrentRig, new Character(id, name, []), [], [], []);

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"dreamstudio-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}

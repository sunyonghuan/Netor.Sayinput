using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Rendering;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class TextureMaterialTests
{
    private string _tempDir = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sayinput_tex_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
                // 忽略临时目录清理竞争
            }
        }
    }

    // ==================== UvLayout Tests ====================

    [TestMethod]
    public void UvLayout_ExportOrientationTestPng_TopRedBottomBlueAndCenterLines()
    {
        byte[] png = UvLayout.ExportOrientationTestPng(512);
        Assert.IsTrue(Png.IsPng(png));

        TextureImage decoded = Png.Decode(png);
        Assert.AreEqual(512, decoded.Width);
        Assert.AreEqual(512, decoded.Height);

        ReadOnlySpan<byte> pixels = decoded.AsBytes();

        // 上半部远离中线的点应为红色（R >> B）
        var topPixel = ReadRgba(pixels, 512, 64, 64);
        Assert.IsGreaterThan(200, topPixel.R);
        Assert.IsLessThan(80, topPixel.B);
        Assert.AreEqual(255, topPixel.A);

        // 下半部远离中线的点应为蓝色（B >> R）
        var bottomPixel = ReadRgba(pixels, 512, 64, 448);
        Assert.IsGreaterThan(200, bottomPixel.B);
        Assert.IsLessThan(80, bottomPixel.R);
        Assert.AreEqual(255, bottomPixel.A);

        // u = 0.5 垂直中线应为纯白
        var centerVertical = ReadRgba(pixels, 512, 256, 64);
        Assert.AreEqual(255, centerVertical.R);
        Assert.AreEqual(255, centerVertical.G);
        Assert.AreEqual(255, centerVertical.B);

        // v = 0.5 水平中线（远离垂直中线处）应为亮黄
        var centerHorizontal = ReadRgba(pixels, 512, 64, 256);
        Assert.IsGreaterThan(220, centerHorizontal.R);
        Assert.IsGreaterThan(200, centerHorizontal.G);
        Assert.IsLessThan(100, centerHorizontal.B);
    }

    [TestMethod]
    public void UvLayout_ExportReferencePng_MarksCenterLineAndVerticalDirectionBands()
    {
        byte[] png = UvLayout.ExportReferencePng(512);
        Assert.IsTrue(Png.IsPng(png));

        TextureImage decoded = Png.Decode(png);
        Assert.AreEqual(512, decoded.Width);
        Assert.AreEqual(512, decoded.Height);

        ReadOnlySpan<byte> pixels = decoded.AsBytes();

        // 顶部 v=1 标记带偏红
        var topBand = ReadRgba(pixels, 512, 72, 4);
        Assert.IsGreaterThan(topBand.B + 80, topBand.R);

        // 底部 v=0 标记带偏蓝
        var bottomBand = ReadRgba(pixels, 512, 72, 507);
        Assert.IsGreaterThan(bottomBand.R + 80, bottomBand.B);

        // u = 0.5 中线为品红（R 高、B 中高、G 低）
        var midLine = ReadRgba(pixels, 512, 256, 200);
        Assert.IsGreaterThan(180, midLine.R);
        Assert.IsLessThan(80, midLine.G);
        Assert.IsGreaterThan(100, midLine.B);
    }

    [TestMethod]
    public void UvLayout_ExportDefaultSkinPng_ProducesWarmSkinWithLipAndCheekTones()
    {
        byte[] png = UvLayout.ExportDefaultSkinPng(512);
        Assert.IsTrue(Png.IsPng(png));
        Assert.IsLessThanOrEqualTo(TextureStore.MaxFileBytes, png.Length);

        TextureImage decoded = Png.Decode(png);
        Assert.AreEqual(512, decoded.Width);
        Assert.AreEqual(512, decoded.Height);

        ReadOnlySpan<byte> pixels = decoded.AsBytes();

        // 额头/脸部基准肤色（暖象牙：R > G > B）
        var forehead = ReadRgba(pixels, 512, 256, (int)((1f - 0.72f) * 512));
        Assert.IsGreaterThan(forehead.G, forehead.R);
        Assert.IsGreaterThan(forehead.B, forehead.G);
        Assert.AreEqual(255, forehead.A);

        // 唇部中心（u=0.50, v=0.275）应比基准肤色更偏红粉（R-G 差值显著增大）
        var lip = ReadRgba(pixels, 512, 256, (int)((1f - 0.275f) * 512));
        Assert.IsGreaterThan(forehead.R - forehead.G + 20, lip.R - lip.G);

        // 脸颊红晕（u=0.39, v=0.41）应比基准肤色略偏暖红
        var cheek = ReadRgba(pixels, 512, (int)(0.39f * 512), (int)((1f - 0.41f) * 512));
        Assert.IsGreaterThan(forehead.R - forehead.G + 5, cheek.R - cheek.G);
    }

    [TestMethod]
    public void UvLayout_RejectsDisallowedSize()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => UvLayout.ExportReferencePng(256));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => UvLayout.ExportOrientationTestPng(4096));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => UvLayout.ExportDefaultSkinPng(300));
    }

    [TestMethod]
    public void WorkspaceSkin_MissingAndLegacyUseMicrotextureWithoutChangingDiskOrRawImports()
    {
        string path = Path.Combine(_tempDir, "skin.png");
        using var missing = Figure.CreateTextures(_tempDir);
        var fallback = missing.Get("skin");
        Assert.IsNotNull(fallback);
        Assert.AreEqual(1024, fallback.Width);
        Assert.AreEqual(TextureColorSpace.Srgb, fallback.ColorSpace);
        Assert.IsFalse(File.Exists(path));

        byte[] legacy = UvLayout.ExportDefaultSkinPng(512);
        File.WriteAllBytes(path, legacy);
        using var preview = Figure.CreateTextures(_tempDir);
        var current = preview.Get("skin");
        Assert.IsNotNull(current);
        Assert.AreEqual(1024, current.Width);
        CollectionAssert.AreEqual(legacy, File.ReadAllBytes(path));
        using var raw = new TextureStore(_tempDir);
        var original = raw.Get("skin");
        Assert.IsNotNull(original);
        Assert.AreEqual(512, original.Width);
    }

    // ==================== TextureStore Tests ====================

    [TestMethod]
    public void TextureStore_LazyLoadsValid512Png_CachesInstance_AndSetsFlipYAndSrgb()
    {
        byte[] skinPng = UvLayout.ExportDefaultSkinPng(512);
        File.WriteAllBytes(Path.Combine(_tempDir, "skin.png"), skinPng);

        using var store = new TextureStore(_tempDir);
        Assert.AreEqual(0, store.LoadedCount);

        Texture? first = store.Get("skin");
        Assert.IsNotNull(first);
        Assert.AreEqual(1, store.LoadedCount);
        Assert.AreEqual(512, first.Width);
        Assert.AreEqual(512, first.Height);
        Assert.IsTrue(first.FlipY);
        Assert.AreEqual(TextureColorSpace.Srgb, first.ColorSpace);
        Assert.IsEmpty(store.Diagnostics);

        Texture? second = store.Get("skin");
        Assert.AreSame(first, second);
        Assert.AreEqual(1, store.LoadedCount);
    }

    [TestMethod]
    public void TextureStore_MissingFile_ReturnsNullSilentlyWithoutDiagnostics()
    {
        using var store = new TextureStore(_tempDir);

        Assert.IsNull(store.Get("skin"));
        Assert.IsNull(store.Get("cloth_jade"));
        Assert.AreEqual(0, store.LoadedCount);
        Assert.IsEmpty(store.Diagnostics);
    }

    [TestMethod]
    public void TextureStore_InvalidIds_RejectedWithClearDiagnostics()
    {
        using var store = new TextureStore(_tempDir);

        Assert.IsFalse(TextureStore.IsValidId(""));
        Assert.IsFalse(TextureStore.IsValidId("Skin"));
        Assert.IsFalse(TextureStore.IsValidId("cloth-jade"));
        Assert.IsFalse(TextureStore.IsValidId("../skin"));
        Assert.IsFalse(TextureStore.IsValidId(new string('a', 41)));
        Assert.IsTrue(TextureStore.IsValidId(new string('a', 40)));
        Assert.IsTrue(TextureStore.IsValidId("cloth_jade_01"));

        Assert.IsNull(store.Get("BadName"));
        Assert.IsNull(store.Get("cloth-dash"));
        Assert.AreEqual(2, store.Diagnostics.Count);
        StringAssert.Contains(store.Diagnostics[0].FileName, "BadName.png");
    }

    [TestMethod]
    public void TextureStore_NonPngAndCorruptPng_RecordDiagnosticAndDoNotThrow()
    {
        File.WriteAllText(Path.Combine(_tempDir, "not_png.png"), "this is plain text");

        byte[] corrupt = UvLayout.ExportOrientationTestPng(512);
        // 保留 PNG 头但截断破坏内容
        byte[] truncated = corrupt[..32];
        File.WriteAllBytes(Path.Combine(_tempDir, "corrupt.png"), truncated);

        using var store = new TextureStore(_tempDir);

        Assert.IsNull(store.Get("not_png"));
        Assert.IsNull(store.Get("corrupt"));
        Assert.AreEqual(0, store.LoadedCount);
        Assert.AreEqual(2, store.Diagnostics.Count);
        Assert.AreEqual("not_png.png", store.Diagnostics[0].FileName);
        Assert.AreEqual("corrupt.png", store.Diagnostics[1].FileName);
    }

    [TestMethod]
    public void TextureStore_DisallowedDimensionsAndOversizeFile_RejectedWithDiagnostics()
    {
        // 非法尺寸：256x256
        byte[] smallRgba = new byte[256 * 256 * 4];
        byte[] smallPng = Png.Encode(256, 256, smallRgba);
        File.WriteAllBytes(Path.Combine(_tempDir, "too_small.png"), smallPng);

        // 非正方形：512x1024
        byte[] rectRgba = new byte[512 * 1024 * 4];
        byte[] rectPng = Png.Encode(512, 1024, rectRgba);
        File.WriteAllBytes(Path.Combine(_tempDir, "rect_tex.png"), rectPng);

        // 超单张 1.5 MiB 限制
        byte[] oversized = new byte[TextureStore.MaxFileBytes + 64];
        File.WriteAllBytes(Path.Combine(_tempDir, "huge_tex.png"), oversized);

        using var store = new TextureStore(_tempDir);

        Assert.IsNull(store.Get("too_small"));
        Assert.IsNull(store.Get("rect_tex"));
        Assert.IsNull(store.Get("huge_tex"));
        Assert.AreEqual(0, store.LoadedCount);
        Assert.AreEqual(3, store.Diagnostics.Count);
        StringAssert.Contains(store.Diagnostics[0].Reason, "256x256");
        StringAssert.Contains(store.Diagnostics[1].Reason, "512x1024");
        StringAssert.Contains(store.Diagnostics[2].Reason, "1.5 MiB");
    }

    [TestMethod]
    public void TextureStore_Exceeding12PngFilesInDirectory_RejectedWithDiagnostic()
    {
        byte[] validPng = UvLayout.ExportOrientationTestPng(512);
        for (int i = 0; i < 13; i++)
        {
            File.WriteAllBytes(Path.Combine(_tempDir, $"tex_{i:D2}.png"), validPng);
        }

        using var store = new TextureStore(_tempDir);

        Assert.IsNull(store.Get("tex_00"));
        Assert.AreEqual(0, store.LoadedCount);
        Assert.IsNotEmpty(store.Diagnostics);
        StringAssert.Contains(store.Diagnostics[0].Reason, "12");
    }

    [TestMethod]
    public void TextureStore_LoadFromBytesAndDisposeIdempotent()
    {
        byte[] png = UvLayout.ExportDefaultSkinPng(512);
        Texture? loaded;

        var store = new TextureStore();
        loaded = store.LoadFromBytes("skin", png);
        Assert.IsNotNull(loaded);
        Assert.AreSame(loaded, store.Get("skin"));
        Assert.IsFalse(loaded.IsDisposed);

        store.Dispose();
        Assert.IsTrue(store.IsDisposed);
        Assert.IsTrue(loaded.IsDisposed);

        // 重复 Dispose 安全无异常
        store.Dispose();
    }

    // ==================== MaterialCatalog Tests ====================

    [TestMethod]
    public void MaterialCatalog_AllSixRoles_MatchContractPbrParameters()
    {
        byte[] samplePng = UvLayout.ExportDefaultSkinPng(512);
        using var store = new TextureStore();
        Assert.IsTrue(store.RegisterMemoryPng("skin", samplePng));
        Assert.IsTrue(store.RegisterMemoryPng("eye", samplePng));
        Assert.IsTrue(store.RegisterMemoryPng("cloth_jade", samplePng));
        Assert.IsTrue(store.RegisterMemoryPng("hair", samplePng));
        Assert.IsTrue(store.RegisterMemoryPng("lip", samplePng));
        Assert.IsTrue(store.RegisterMemoryPng("brow", samplePng));

        using var catalog = new MaterialCatalog(store);

        StandardMaterial? skin = catalog.TryGet(MaterialRole.Skin);
        Assert.IsNotNull(skin);
        Assert.AreEqual(0.62f, skin.Roughness, 1e-5f);
        Assert.AreEqual(0f, skin.Metalness, 1e-5f);
        Assert.AreEqual(Side.Double, skin.Side);
        Assert.IsNotNull(skin.Map);

        StandardMaterial? eye = catalog.TryGet(MaterialRole.Eye);
        Assert.IsNotNull(eye);
        Assert.AreEqual(0.22f, eye.Roughness, 1e-5f);
        Assert.AreEqual(0f, eye.Metalness, 1e-5f);
        Assert.IsNotNull(eye.Map);

        StandardMaterial? cloth = catalog.TryGet(MaterialRole.Cloth, "jade");
        Assert.IsNotNull(cloth);
        Assert.AreEqual(0.78f, cloth.Roughness, 1e-5f);
        Assert.IsTrue(cloth.VertexColors);
        Assert.AreEqual(Side.Double, cloth.Side);
        Assert.IsNotNull(cloth.Map);

        StandardMaterial? hair = catalog.TryGet(MaterialRole.Hair);
        Assert.IsNotNull(hair);
        Assert.AreEqual(0.55f, hair.Roughness, 1e-5f);
        Assert.IsNotNull(hair.Map);

        StandardMaterial? lip = catalog.TryGet(MaterialRole.Lip);
        Assert.IsNotNull(lip);
        Assert.AreEqual(0.35f, lip.Roughness, 1e-5f);
        Assert.IsNotNull(lip.Map);

        StandardMaterial? brow = catalog.TryGet(MaterialRole.Brow);
        Assert.IsNotNull(brow);
        Assert.AreEqual(0.70f, brow.Roughness, 1e-5f);
        Assert.IsNotNull(brow.Map);

        // 缓存命中返回同一实例
        Assert.AreSame(skin, catalog.TryGet(MaterialRole.Skin));
        Assert.AreEqual(6, catalog.OwnedCount);
    }

    [TestMethod]
    public void MaterialCatalog_MissingTexture_ReturnsNullOrPhongFallback_AndToneOptionsApply()
    {
        var tone = new MaterialToneOptions
        {
            SkinTint = ColorF.FromHex(0xF6D8C6),
            SkinRoughness = 0.58f,
            LipTint = ColorF.FromHex(0xE07088),
            BrowTint = ColorF.FromHex(0x4A3830),
            EyeTint = ColorF.FromHex(0x6688AA),
        };

        using var store = new TextureStore(_tempDir);
        using var catalog = new MaterialCatalog(store, tone);

        // 缺图时 TryGet 返回 null，允许调用方走既有素模路径
        Assert.IsNull(catalog.TryGet(MaterialRole.Skin));

        // GetOrFallback 创建独立 PhongMaterial，不修改任何外部共享材质
        Material fallback = catalog.GetOrFallback(MaterialRole.Skin, ColorF.White);
        Assert.IsInstanceOfType<PhongMaterial>(fallback);
        var phong = (PhongMaterial)fallback;
        Assert.AreEqual(tone.SkinTint.R, phong.Color.R, 1e-4f);
        Assert.AreEqual(tone.SkinTint.G, phong.Color.G, 1e-4f);
        Assert.AreEqual(tone.SkinTint.B, phong.Color.B, 1e-4f);
        Assert.AreEqual(Side.Double, phong.Side);

        // 半透明件材质（如面纱）
        Material veil = catalog.CreateTranslucent(MaterialRole.Cloth, ColorF.FromHex(0xFFFFFF), 0.45f, "veil");
        Assert.IsTrue(veil.Transparent);
        Assert.AreEqual(0.45f, veil.Opacity, 1e-5f);
        Assert.IsFalse(veil.DepthWrite);
        Assert.AreEqual(Side.Double, veil.Side);

        // 注入皮肤贴图后，PBR 材质应应用肤色 tint 与自定义粗糙度
        byte[] skinPng = UvLayout.ExportDefaultSkinPng(512);
        Assert.IsNotNull(store.LoadFromBytes("skin", skinPng));
        StandardMaterial? skinPbr = catalog.TryGet(MaterialRole.Skin);
        Assert.IsNotNull(skinPbr);
        Assert.AreEqual(0.58f, skinPbr.Roughness, 1e-5f);
        Assert.AreEqual(tone.SkinTint.R, skinPbr.Color.R, 1e-4f);
    }

    [TestMethod]
    public void MaterialCatalog_DisposeReleasesAllOwnedMaterialsOnce_AndDoesNotDisposeTextureStore()
    {
        byte[] samplePng = UvLayout.ExportDefaultSkinPng(512);
        using var store = new TextureStore();
        Texture? tex = store.LoadFromBytes("skin", samplePng);
        Assert.IsNotNull(tex);

        var catalog = new MaterialCatalog(store);
        StandardMaterial? skin = catalog.TryGet(MaterialRole.Skin);
        Material fallback = catalog.GetOrFallback(MaterialRole.Lip, ColorF.FromHex(0xD86078));
        Assert.IsNotNull(skin);

        catalog.Dispose();
        Assert.IsTrue(catalog.IsDisposed);
        Assert.IsTrue(skin.IsDisposed);
        Assert.IsTrue(fallback.IsDisposed);
        // MaterialCatalog 不负责释放 TextureStore
        Assert.IsFalse(tex.IsDisposed);

        // 二次释放安全无异常
        catalog.Dispose();
    }

    private static (byte R, byte G, byte B, byte A) ReadRgba(ReadOnlySpan<byte> rgba, int width, int x, int y)
    {
        int i = (y * width + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
    }
}

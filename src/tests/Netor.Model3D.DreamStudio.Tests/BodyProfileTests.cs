using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class BodyProfileTests
{
    [TestMethod]
    public void Defaults_PassesValidateAndRoundTripsThroughStrictJsonContext()
    {
        var defaults = BodyProfile.Defaults();
        BodyProfile.Validate(defaults);

        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(defaults, StudioJsonContext.Strict.BodyProfile);
        Assert.IsFalse(utf8.AsSpan().StartsWith("\uFEFF"u8), "body.json 不应带 UTF-8 BOM");

        string json = Encoding.UTF8.GetString(utf8);
        StringAssert.Contains(json, "\"schemaVersion\": 1");
        StringAssert.Contains(json, "\"proportions\"");
        StringAssert.Contains(json, "\"skull\"");
        StringAssert.Contains(json, "\"sculpt\"");

        var roundTripped = JsonSerializer.Deserialize(utf8, StudioJsonContext.Strict.BodyProfile);
        Assert.IsNotNull(roundTripped);
        BodyProfile.Validate(roundTripped);
        Assert.IsTrue(defaults.ContentEquals(roundTripped), "往返后所有字段应逐一相等");
        Assert.AreEqual(defaults.SchemaVersion, roundTripped.SchemaVersion);
        Assert.AreEqual(defaults.Proportions, roundTripped.Proportions);
        Assert.AreEqual(defaults.Sculpt, roundTripped.Sculpt);
        CollectionAssert.AreEqual(defaults.Skull, roundTripped.Skull);
    }

    [TestMethod]
    public void Validate_RejectsInvalidSchemaVersionNonPositiveProportionsAndNonMonotonicSkull()
    {
        var defaults = BodyProfile.Defaults();

        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with { SchemaVersion = 2 }));

        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with
            {
                Proportions = defaults.Proportions with { BaseHeightCm = 0 }
            }));

        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with
            {
                Proportions = defaults.Proportions with { Shoulder = -0.5f }
            }));

        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with
            {
                Proportions = defaults.Proportions with { Torso = float.NaN }
            }));

        // Skull 数量不足 8
        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with { Skull = defaults.Skull[..7] }));

        // Skull Y 非严格单调递增（相等）
        var equalY = defaults.Skull.ToArray();
        equalY[3] = equalY[3] with { Y = equalY[2].Y };
        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with { Skull = equalY }));

        // Skull Y 倒退
        var decreasedY = defaults.Skull.ToArray();
        decreasedY[4] = decreasedY[4] with { Y = decreasedY[3].Y - 0.01f };
        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with { Skull = decreasedY }));

        // Sculpt 超出安全范围
        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with
            {
                Sculpt = defaults.Sculpt with { BustFullness = -0.1f }
            }));

        Assert.ThrowsExactly<InvalidDataException>(() =>
            BodyProfile.Validate(defaults with
            {
                Sculpt = defaults.Sculpt with { EarScale = float.PositiveInfinity }
            }));
    }

    [TestMethod]
    public void EnsureWorkspaceSeeded_WritesBodyJsonAndDoesNotOverwriteExisting()
    {
        string dir = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dir);

            Assert.IsTrue(store.EnsureWorkspaceSeeded(seed));
            Assert.IsTrue(File.Exists(store.BodyFileName));

            var customBody = BodyProfile.Defaults() with
            {
                Proportions = BodyProfile.Defaults().Proportions with { BaseHeightCm = 175f }
            };
            byte[] customBytes = JsonSerializer.SerializeToUtf8Bytes(customBody, StudioJsonContext.Strict.BodyProfile);
            File.WriteAllBytes(store.BodyFileName, customBytes);

            Assert.IsFalse(store.EnsureWorkspaceSeeded(seed), "全部文件已存在时不应重写");
            byte[] afterBytes = File.ReadAllBytes(store.BodyFileName);
            CollectionAssert.AreEqual(customBytes, afterBytes, "已有 body.json 不得被覆盖");
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void ReadAndSwitchFolder_LoadsModifiedBodyJsonAndDrivesCharacterRigAndFigure()
    {
        string dir = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dir);
            store.EnsureWorkspaceSeeded(seed);

            var defaults = BodyProfile.Defaults();
            var modified = defaults with
            {
                Proportions = defaults.Proportions with
                {
                    BaseHeightCm = 180f,
                    Shoulder = 0.62f
                }
            };
            File.WriteAllBytes(
                store.BodyFileName,
                JsonSerializer.SerializeToUtf8Bytes(modified, StudioJsonContext.Strict.BodyProfile));

            var decoded = store.Read();
            Assert.AreEqual(0, store.LastWarnings.Count);
            Assert.IsTrue(modified.ContentEquals(store.CurrentBody));

            var actor = decoded.Package.Character;
            var defaultRig = new CharacterRig(actor);
            var modifiedRig = new CharacterRig(actor, store.CurrentBody);

            Assert.AreEqual(180f / CharacterRig.CentimetersPerUnit, modifiedRig.BaseHeightUnits, 1e-5f);
            Assert.AreNotEqual(defaultRig.BaseHeightUnits, modifiedRig.BaseHeightUnits);
            Assert.AreEqual(0.62f * actor.Size("shoulderWidth"), modifiedRig.Shoulder, 1e-5f);
            Assert.AreNotEqual(defaultRig.Shoulder, modifiedRig.Shoulder);

            // 验证 TrySleeves 检测到 body 变更时返回 false 以触发 Figure 重建
            var slots = Wardrobe.Bind(decoded.Package.Parts, actor.Wear);
            using var figure = new Figure(actor, slots, defaults);
            Assert.IsTrue(figure.TrySleeves(actor, slots, defaults));
            Assert.IsFalse(figure.TrySleeves(actor, slots, store.CurrentBody), "body 变化时应触发 Figure 重建");

            // 验证 SwitchFolder 同步读取目标目录的 body.json（无 body.json 时静默回退 Defaults）
            string legacyDir = CreateTempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(legacyDir, "studio.json"), PackageCodec.Encode(seed));
                store.SwitchFolder(legacyDir);
                Assert.AreEqual(0, store.LastWarnings.Count);
                Assert.IsTrue(defaults.ContentEquals(store.CurrentBody));

                store.SwitchFolder(dir);
                Assert.AreEqual(0, store.LastWarnings.Count);
                Assert.IsTrue(modified.ContentEquals(store.CurrentBody));
            }
            finally
            {
                DeleteTempDir(legacyDir);
            }
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [TestMethod]
    public void Read_CorruptedBodyJsonLogsWarningAndFallsBackToDefaults()
    {
        string dir = CreateTempDir();
        try
        {
            var seed = PackageCodec.Defaults();
            var store = new StudioPackageStore(dir);
            store.EnsureWorkspaceSeeded(seed);

            // 先写入合法自定义值，验证损坏时会回退到 Defaults
            var custom = BodyProfile.Defaults() with
            {
                Proportions = BodyProfile.Defaults().Proportions with { BaseHeightCm = 176f }
            };
            File.WriteAllBytes(
                store.BodyFileName,
                JsonSerializer.SerializeToUtf8Bytes(custom, StudioJsonContext.Strict.BodyProfile));
            store.Read();
            Assert.IsTrue(custom.ContentEquals(store.CurrentBody));

            // 写入损坏 JSON
            File.WriteAllText(store.BodyFileName, "{ not valid json", Encoding.UTF8);
            var decoded = store.Read();
            Assert.IsNotNull(decoded);
            Assert.IsTrue(BodyProfile.Defaults().ContentEquals(store.CurrentBody), "损坏的 body.json 应回退 Defaults");
            Assert.IsTrue(store.LastWarnings.Any(w => w.StartsWith("body.json:", StringComparison.Ordinal)),
                $"期望记录 body.json 告警，实际：{string.Join("; ", store.LastWarnings)}");
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dreamstudio-body-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}

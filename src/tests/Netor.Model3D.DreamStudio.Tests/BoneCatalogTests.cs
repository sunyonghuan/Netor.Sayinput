using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class BoneCatalogTests
{
    [TestMethod]
    public void All_HasExact76BonesAndGroupBreakdown()
    {
        Assert.AreEqual(76, BoneCatalog.All.Count);
        Assert.AreEqual(BoneCatalog.Count, BoneCatalog.All.Count);

        Assert.AreEqual(9, BoneCatalog.All.Count(b => b.Group == BoneGroup.Spine));
        Assert.AreEqual(16, BoneCatalog.All.Count(b => b.Group == BoneGroup.UpperLimb));
        Assert.AreEqual(30, BoneCatalog.All.Count(b => b.Group == BoneGroup.Hand));
        Assert.AreEqual(8, BoneCatalog.All.Count(b => b.Group == BoneGroup.LowerLimb));
        Assert.AreEqual(10, BoneCatalog.All.Count(b => b.Group == BoneGroup.Foot));
        Assert.AreEqual(3, BoneCatalog.All.Count(b => b.Group == BoneGroup.Head));
    }

    [TestMethod]
    public void All_NamesAreUniqueNonEmptyAndIndexedConsistently()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < BoneCatalog.All.Count; i++)
        {
            var bone = BoneCatalog.All[i];
            Assert.IsFalse(string.IsNullOrWhiteSpace(bone.Name), $"index {i} has empty name");
            Assert.IsTrue(seen.Add(bone.Name), $"duplicate bone name: {bone.Name}");
            Assert.AreEqual(i, bone.Index, $"bone {bone.Name} index mismatch");
            Assert.IsTrue(BoneCatalog.Contains(bone.Name), $"Contains returned false for {bone.Name}");
            Assert.IsTrue(BoneCatalog.TryGetIndex(bone.Name, out int found), $"TryGetIndex failed for {bone.Name}");
            Assert.AreEqual(i, found, $"TryGetIndex mismatch for {bone.Name}");
            Assert.AreEqual(bone, BoneCatalog.Get(bone.Name));
        }

        Assert.IsFalse(BoneCatalog.Contains(string.Empty));
        Assert.IsFalse(BoneCatalog.Contains("unknown.bone"));
        Assert.IsFalse(BoneCatalog.TryGetIndex("unknown.bone", out _));
        Assert.ThrowsExactly<InvalidDataException>(() => BoneCatalog.Get("unknown.bone"));
    }

    [TestMethod]
    public void All_FollowsParentBeforeChildTopologicalOrder()
    {
        BoneCatalog.Validate(BoneCatalog.All);

        for (int i = 0; i < BoneCatalog.All.Count; i++)
        {
            var bone = BoneCatalog.All[i];
            if (bone.Name == "root")
            {
                Assert.IsNull(bone.Parent);
                Assert.AreEqual(-1, bone.ParentIndex);
            }
            else
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(bone.Parent), $"{bone.Name} missing parent");
                Assert.IsTrue(bone.ParentIndex >= 0 && bone.ParentIndex < bone.Index,
                    $"{bone.Name} parent index {bone.ParentIndex} must be in [0, {bone.Index})");
                Assert.AreEqual(bone.Parent, BoneCatalog.All[bone.ParentIndex].Name);
            }
        }
    }

    [TestMethod]
    public void All_LeftAndRightBonesAreSymmetricWithSymmetricParents()
    {
        var leftBones = BoneCatalog.All.Where(b => b.Name.EndsWith(".L", StringComparison.Ordinal)).ToArray();
        var rightBones = BoneCatalog.All.Where(b => b.Name.EndsWith(".R", StringComparison.Ordinal)).ToArray();

        // 上肢 8 + 手 15 + 下肢 4 + 足 5 + 眼 1 = 33 根 / 侧
        Assert.AreEqual(33, leftBones.Length);
        Assert.AreEqual(leftBones.Length, rightBones.Length);

        foreach (var left in leftBones)
        {
            string rightName = left.Name[..^2] + ".R";
            Assert.IsTrue(BoneCatalog.Contains(rightName), $"missing symmetric bone for {left.Name}");

            var right = BoneCatalog.Get(rightName);
            Assert.AreEqual(left.Group, right.Group, $"group mismatch between {left.Name} and {right.Name}");

            string? expectedRightParent = left.Parent is not null && left.Parent.EndsWith(".L", StringComparison.Ordinal)
                ? left.Parent[..^2] + ".R"
                : left.Parent;
            Assert.AreEqual(expectedRightParent, right.Parent,
                $"parent symmetry mismatch for {left.Name} / {right.Name}");
        }
    }

    [TestMethod]
    public void Validate_RejectsMissingBone()
    {
        var list = BoneCatalog.All.Take(BoneCatalog.Count - 1).ToArray();
        Assert.ThrowsExactly<InvalidDataException>(() => BoneCatalog.Validate(list));
    }

    [TestMethod]
    public void Validate_RejectsDuplicateBoneName()
    {
        var list = BoneCatalog.All.ToArray();
        int last = list.Length - 1;
        list[last] = list[last] with { Name = "head" };
        Assert.ThrowsExactly<InvalidDataException>(() => BoneCatalog.Validate(list));
    }

    [TestMethod]
    public void Validate_RejectsUnknownParent()
    {
        var list = BoneCatalog.All.ToArray();
        int target = BoneCatalog.Get("jaw").Index;
        list[target] = list[target] with { Parent = "nonexistent" };
        Assert.ThrowsExactly<InvalidDataException>(() => BoneCatalog.Validate(list));
    }

    [TestMethod]
    public void Validate_RejectsChildBeforeParent()
    {
        var list = BoneCatalog.All.ToArray();
        int neck1 = BoneCatalog.Get("neck.01").Index;
        int neck2 = BoneCatalog.Get("neck.02").Index;
        // 交换 neck.01 与 neck.02，使子骨 neck.02 出现在父骨 neck.01 之前
        list[neck1] = new BoneDefinition(neck1, "neck.02", "neck.01", neck2, BoneGroup.Spine);
        list[neck2] = new BoneDefinition(neck2, "neck.01", "chest", BoneCatalog.Get("chest").Index, BoneGroup.Spine);
        Assert.ThrowsExactly<InvalidDataException>(() => BoneCatalog.Validate(list));
    }
}

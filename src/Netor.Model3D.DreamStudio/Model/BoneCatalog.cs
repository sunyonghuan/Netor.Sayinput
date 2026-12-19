namespace Netor.Model3D.DreamStudio.Model;

internal enum BoneGroup
{
    Spine,
    UpperLimb,
    Hand,
    LowerLimb,
    Foot,
    Head
}

internal readonly record struct BoneDefinition(
    int Index,
    string Name,
    string? Parent,
    int ParentIndex,
    BoneGroup Group);

// 第二阶段 76 骨标准骨架目录（q-v2），父先子后注册，作为骨架、蒙皮与骨骼采样的唯一顺序源。
internal static class BoneCatalog
{
    public const int Count = 76;

    private static readonly BoneDefinition[] Definitions = Build();
    private static readonly Dictionary<string, int> IndexByName = BuildIndex(Definitions);

    public static IReadOnlyList<BoneDefinition> All => Definitions;

    public static bool Contains(string name) =>
        !string.IsNullOrEmpty(name) && IndexByName.ContainsKey(name);

    public static bool TryGetIndex(string name, out int index)
    {
        if (string.IsNullOrEmpty(name))
        {
            index = -1;
            return false;
        }
        return IndexByName.TryGetValue(name, out index);
    }

    public static BoneDefinition Get(string name)
    {
        if (!TryGetIndex(name, out int index))
            throw new InvalidDataException($"bone: unknown '{name}'");
        return Definitions[index];
    }

    public static void Validate(IReadOnlyList<BoneDefinition> bones)
    {
        if (bones is null)
            throw new InvalidDataException("bones: null");
        if (bones.Count != Count)
            throw new InvalidDataException($"bones.count: expected {Count}, actual {bones.Count}");

        var positionByName = new Dictionary<string, int>(bones.Count, StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++)
        {
            string name = bones[i].Name;
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException($"bones[{i}].name: empty");
            if (!positionByName.TryAdd(name, i))
                throw new InvalidDataException($"bones[{i}].name: duplicate '{name}'");
        }

        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            if (bone.Name == "root")
            {
                if (bone.Parent is not null)
                    throw new InvalidDataException($"bones[{i}] (root): root bone must not have parent '{bone.Parent}'");
                if (bone.ParentIndex != -1)
                    throw new InvalidDataException($"bones[{i}] (root): root bone ParentIndex must be -1, actual {bone.ParentIndex}");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(bone.Parent))
                    throw new InvalidDataException($"bones[{i}] ({bone.Name}): non-root bone must specify parent");
                if (!positionByName.TryGetValue(bone.Parent, out int parentPos))
                    throw new InvalidDataException($"bones[{i}] ({bone.Name}): parent '{bone.Parent}' does not exist");
                if (parentPos >= i)
                    throw new InvalidDataException($"bones[{i}] ({bone.Name}): parent '{bone.Parent}' (at {parentPos}) must appear before child (at {i})");
                if (bone.ParentIndex != parentPos)
                    throw new InvalidDataException($"bones[{i}] ({bone.Name}): ParentIndex {bone.ParentIndex} does not match parent '{bone.Parent}' at {parentPos}");
            }

            if (bone.Index != i)
                throw new InvalidDataException($"bones[{i}] ({bone.Name}): Index {bone.Index} does not match position {i}");
        }
    }

    private static BoneDefinition[] Build()
    {
        (string Name, string? Parent, BoneGroup Group)[] specs =
        [
            // 脊柱链（9）
            ("root", null, BoneGroup.Spine),
            ("pelvis", "root", BoneGroup.Spine),
            ("waist", "pelvis", BoneGroup.Spine),
            ("spine.01", "waist", BoneGroup.Spine),
            ("spine.02", "spine.01", BoneGroup.Spine),
            ("chest", "spine.02", BoneGroup.Spine),
            ("neck.01", "chest", BoneGroup.Spine),
            ("neck.02", "neck.01", BoneGroup.Spine),
            ("head", "neck.02", BoneGroup.Spine),

            // 上肢左（8）
            ("scapula.L", "chest", BoneGroup.UpperLimb),
            ("clavicle.L", "chest", BoneGroup.UpperLimb),
            ("shoulder.L", "clavicle.L", BoneGroup.UpperLimb),
            ("upperTwist.L", "shoulder.L", BoneGroup.UpperLimb),
            ("elbow.L", "shoulder.L", BoneGroup.UpperLimb),
            ("foreTwist.L", "elbow.L", BoneGroup.UpperLimb),
            ("wrist.L", "elbow.L", BoneGroup.UpperLimb),
            ("palm.L", "wrist.L", BoneGroup.UpperLimb),

            // 手左（15）
            ("thumb.1.L", "palm.L", BoneGroup.Hand),
            ("thumb.2.L", "thumb.1.L", BoneGroup.Hand),
            ("thumb.3.L", "thumb.2.L", BoneGroup.Hand),
            ("index.1.L", "palm.L", BoneGroup.Hand),
            ("index.2.L", "index.1.L", BoneGroup.Hand),
            ("index.3.L", "index.2.L", BoneGroup.Hand),
            ("middle.1.L", "palm.L", BoneGroup.Hand),
            ("middle.2.L", "middle.1.L", BoneGroup.Hand),
            ("middle.3.L", "middle.2.L", BoneGroup.Hand),
            ("ring.1.L", "palm.L", BoneGroup.Hand),
            ("ring.2.L", "ring.1.L", BoneGroup.Hand),
            ("ring.3.L", "ring.2.L", BoneGroup.Hand),
            ("little.1.L", "palm.L", BoneGroup.Hand),
            ("little.2.L", "little.1.L", BoneGroup.Hand),
            ("little.3.L", "little.2.L", BoneGroup.Hand),

            // 上肢右（8）
            ("scapula.R", "chest", BoneGroup.UpperLimb),
            ("clavicle.R", "chest", BoneGroup.UpperLimb),
            ("shoulder.R", "clavicle.R", BoneGroup.UpperLimb),
            ("upperTwist.R", "shoulder.R", BoneGroup.UpperLimb),
            ("elbow.R", "shoulder.R", BoneGroup.UpperLimb),
            ("foreTwist.R", "elbow.R", BoneGroup.UpperLimb),
            ("wrist.R", "elbow.R", BoneGroup.UpperLimb),
            ("palm.R", "wrist.R", BoneGroup.UpperLimb),

            // 手右（15）
            ("thumb.1.R", "palm.R", BoneGroup.Hand),
            ("thumb.2.R", "thumb.1.R", BoneGroup.Hand),
            ("thumb.3.R", "thumb.2.R", BoneGroup.Hand),
            ("index.1.R", "palm.R", BoneGroup.Hand),
            ("index.2.R", "index.1.R", BoneGroup.Hand),
            ("index.3.R", "index.2.R", BoneGroup.Hand),
            ("middle.1.R", "palm.R", BoneGroup.Hand),
            ("middle.2.R", "middle.1.R", BoneGroup.Hand),
            ("middle.3.R", "middle.2.R", BoneGroup.Hand),
            ("ring.1.R", "palm.R", BoneGroup.Hand),
            ("ring.2.R", "ring.1.R", BoneGroup.Hand),
            ("ring.3.R", "ring.2.R", BoneGroup.Hand),
            ("little.1.R", "palm.R", BoneGroup.Hand),
            ("little.2.R", "little.1.R", BoneGroup.Hand),
            ("little.3.R", "little.2.R", BoneGroup.Hand),

            // 下肢左（4）
            ("hip.L", "pelvis", BoneGroup.LowerLimb),
            ("knee.L", "hip.L", BoneGroup.LowerLimb),
            ("ankle.L", "knee.L", BoneGroup.LowerLimb),
            ("ball.L", "ankle.L", BoneGroup.LowerLimb),

            // 足左（5）
            ("toe.0.L", "ball.L", BoneGroup.Foot),
            ("toe.1.L", "ball.L", BoneGroup.Foot),
            ("toe.2.L", "ball.L", BoneGroup.Foot),
            ("toe.3.L", "ball.L", BoneGroup.Foot),
            ("toe.4.L", "ball.L", BoneGroup.Foot),

            // 下肢右（4）
            ("hip.R", "pelvis", BoneGroup.LowerLimb),
            ("knee.R", "hip.R", BoneGroup.LowerLimb),
            ("ankle.R", "knee.R", BoneGroup.LowerLimb),
            ("ball.R", "ankle.R", BoneGroup.LowerLimb),

            // 足右（5）
            ("toe.0.R", "ball.R", BoneGroup.Foot),
            ("toe.1.R", "ball.R", BoneGroup.Foot),
            ("toe.2.R", "ball.R", BoneGroup.Foot),
            ("toe.3.R", "ball.R", BoneGroup.Foot),
            ("toe.4.R", "ball.R", BoneGroup.Foot),

            // 头部（3）
            ("eye.L", "head", BoneGroup.Head),
            ("eye.R", "head", BoneGroup.Head),
            ("jaw", "head", BoneGroup.Head)
        ];

        var result = new BoneDefinition[specs.Length];
        var indexByName = new Dictionary<string, int>(specs.Length, StringComparer.Ordinal);
        for (int i = 0; i < specs.Length; i++)
        {
            var (name, parent, group) = specs[i];
            int parentIndex = parent is null ? -1 : indexByName[parent];
            result[i] = new BoneDefinition(i, name, parent, parentIndex, group);
            indexByName.Add(name, i);
        }

        Validate(result);
        return result;
    }

    private static Dictionary<string, int> BuildIndex(BoneDefinition[] bones)
    {
        var map = new Dictionary<string, int>(bones.Length, StringComparer.Ordinal);
        for (int i = 0; i < bones.Length; i++)
            map.Add(bones[i].Name, i);
        return map;
    }
}

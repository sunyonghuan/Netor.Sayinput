namespace Netor.Model3D.DreamStudio.Model;

internal sealed record BodyProfile(
    int SchemaVersion,
    BodyProportions Proportions,
    BodyContourSection[] Skull,
    BodySculptParams Sculpt)
{
    public const int CurrentSchemaVersion = 1;

    public static BodyProfile Defaults()
    {
        float pole = CharacterRig.HeadHeight / 2;
        return new BodyProfile(
            SchemaVersion: CurrentSchemaVersion,
            Proportions: BodyProportions.Defaults(),
            Skull:
            [
                new(-pole, 0, 0, .148f),
                new(-.362f, .061f, .066f, .145f),
                new(-.339f, .098f, .125f, .106f),
                new(-.302f, .142f, .173f, .062f),
                new(-.251f, .179f, .204f, .028f),
                new(-.19f, .204f, .24f, -.004f),
                new(-.125f, .22f, .281f, -.034f),
                new(-.069f, .228f, .295f, -.042f),
                new(.005f, .231f, .301f, -.049f),
                new(.079f, .236f, .31f, -.047f),
                new(.143f, .24f, .301f, -.048f),
                new(.214f, .231f, .275f, -.054f),
                new(.277f, .203f, .233f, -.057f),
                new(.327f, .152f, .171f, -.055f),
                new(.359f, .092f, .103f, -.052f),
                new(pole, 0, 0, -.05f)
            ],
            Sculpt: BodySculptParams.Defaults());
    }

    public static void Validate(BodyProfile profile)
    {
        if (profile is null)
            throw new InvalidDataException("body.json 为 null");
        if (profile.SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException($"body.json schemaVersion 仅支持 {CurrentSchemaVersion}，当前为 {profile.SchemaVersion}");
        if (profile.Proportions is null)
            throw new InvalidDataException("body.json 缺少 proportions");
        if (profile.Sculpt is null)
            throw new InvalidDataException("body.json 缺少 sculpt");

        ValidateProportions(profile.Proportions);
        ValidateSkull(profile.Skull);
        ValidateSculpt(profile.Sculpt);
    }

    private static void ValidateProportions(BodyProportions p)
    {
        RequirePositive(p.BaseHeightCm, nameof(p.BaseHeightCm));
        RequirePositive(p.HeadRatio, nameof(p.HeadRatio));
        RequirePositive(p.Ankle, nameof(p.Ankle));
        RequirePositive(p.PalmLength, nameof(p.PalmLength));
        RequirePositive(p.NeckBase, nameof(p.NeckBase));
        RequirePositive(p.Calf, nameof(p.Calf));
        RequirePositive(p.Thigh, nameof(p.Thigh));
        RequirePositive(p.HipToWaist, nameof(p.HipToWaist));
        RequirePositive(p.LegX, nameof(p.LegX));
        RequirePositive(p.HipWidth, nameof(p.HipWidth));
        RequirePositive(p.HipDepth, nameof(p.HipDepth));
        RequirePositive(p.WaistWidth, nameof(p.WaistWidth));
        RequirePositive(p.WaistDepth, nameof(p.WaistDepth));
        RequirePositive(p.ChestWidth, nameof(p.ChestWidth));
        RequirePositive(p.ChestDepth, nameof(p.ChestDepth));
        RequirePositive(p.Torso, nameof(p.Torso));
        RequirePositive(p.Shoulder, nameof(p.Shoulder));
        RequirePositive(p.ShoulderDrop, nameof(p.ShoulderDrop));
        RequirePositive(p.UpperArm, nameof(p.UpperArm));
        RequirePositive(p.Forearm, nameof(p.Forearm));
        RequirePositive(p.PalmWidth, nameof(p.PalmWidth));
        RequirePositive(p.FingerLength, nameof(p.FingerLength));
        RequirePositive(p.FootLength, nameof(p.FootLength));
        RequirePositive(p.FootWidth, nameof(p.FootWidth));

        // 保证默认颈长计算结果（BaseHeight - (Ankle + Calf + Thigh + HipToWaist + Torso) - HeadHeight）仍为正数。
        float baseHeight = p.BaseHeightCm / CharacterRig.CentimetersPerUnit;
        float headHeight = baseHeight / p.HeadRatio;
        float bodyBelowNeck = p.Ankle + p.Calf + p.Thigh + p.HipToWaist + p.Torso;
        if (!(baseHeight - bodyBelowNeck - headHeight > 0))
            throw new InvalidDataException("body.json proportions 导致默认颈长 <= 0");
    }

    private static void ValidateSkull(BodyContourSection[]? skull)
    {
        if (skull is null || skull.Length < 8)
            throw new InvalidDataException("body.json skull 截面数至少需要 8 项");

        float? previousY = null;
        for (int i = 0; i < skull.Length; i++)
        {
            var s = skull[i];
            if (!float.IsFinite(s.Y) || !float.IsFinite(s.Width) || !float.IsFinite(s.Depth) || !float.IsFinite(s.Z))
                throw new InvalidDataException($"body.json skull[{i}] 含非有限数值");
            if (s.Width < 0 || s.Depth < 0)
                throw new InvalidDataException($"body.json skull[{i}] 的 width/depth 不能为负数");
            if (previousY is { } prev && !(s.Y > prev))
                throw new InvalidDataException($"body.json skull[{i}].y ({s.Y}) 必须严格大于前一项 ({prev})");
            previousY = s.Y;
        }
    }

    private static void ValidateSculpt(BodySculptParams s)
    {
        RequireInRange(s.BustFullness, 0f, 3f, nameof(s.BustFullness));
        RequireInRange(s.BustSeparation, 0f, 2f, nameof(s.BustSeparation));
        RequireInRange(s.BustHeight, -1f, 1f, nameof(s.BustHeight));
        RequireInRange(s.ShoulderRoundness, 0f, 2f, nameof(s.ShoulderRoundness));
        RequireInRange(s.HipSmoothness, 0f, 2f, nameof(s.HipSmoothness));
        RequireInRange(s.GluteFullness, 0f, 3f, nameof(s.GluteFullness));
        RequireInRange(s.EarScale, 0.2f, 3f, nameof(s.EarScale));
        RequireInRange(s.EyeDepth, 0f, 0.2f, nameof(s.EyeDepth));
        RequireInRange(s.EyeRadius, 0.005f, 0.2f, nameof(s.EyeRadius));
        RequireInRange(s.FingerCurl, 0f, 1.5f, nameof(s.FingerCurl));
        RequireInRange(s.ElbowRelax, 0f, 1.5f, nameof(s.ElbowRelax));
    }

    private static void RequirePositive(float value, string name)
    {
        if (!float.IsFinite(value) || value <= 0)
            throw new InvalidDataException($"body.json {name} 必须为有限正数，当前为 {value}");
    }

    private static void RequireInRange(float value, float min, float max, string name)
    {
        if (!float.IsFinite(value) || value < min || value > max)
            throw new InvalidDataException($"body.json {name} 必须位于 [{min}, {max}]，当前为 {value}");
    }

    public bool ContentEquals(BodyProfile? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return SchemaVersion == other.SchemaVersion
            && Proportions == other.Proportions
            && Sculpt == other.Sculpt
            && Skull.AsSpan().SequenceEqual(other.Skull);
    }
}

internal sealed record BodyProportions(
    float BaseHeightCm,
    float HeadRatio,
    float Ankle,
    float PalmLength,
    float NeckBase,
    float Calf,
    float Thigh,
    float HipToWaist,
    float LegX,
    float HipWidth,
    float HipDepth,
    float WaistWidth,
    float WaistDepth,
    float ChestWidth,
    float ChestDepth,
    float Torso,
    float Shoulder,
    float ShoulderDrop,
    float UpperArm,
    float Forearm,
    float PalmWidth,
    float FingerLength,
    float FootLength,
    float FootWidth)
{
    public static BodyProportions Defaults() => new(
        BaseHeightCm: 168f,
        HeadRatio: 7.5f,
        Ankle: .24f,
        PalmLength: .32f,
        NeckBase: .145f,
        Calf: 1.35f,
        Thigh: 1.35f,
        HipToWaist: .46f,
        LegX: .295f,
        HipWidth: .572f,
        HipDepth: .345f,
        WaistWidth: .38f,
        WaistDepth: .29f,
        ChestWidth: .475f,
        ChestDepth: .365f,
        Torso: 1.14f,
        Shoulder: .526f,
        ShoulderDrop: .138f,
        UpperArm: .99f,
        Forearm: .827f,
        PalmWidth: .131f,
        FingerLength: .274f,
        FootLength: .71f,
        FootWidth: .148f);
}

internal readonly record struct BodyContourSection(float Y, float Width, float Depth, float Z);

internal sealed record BodySculptParams(
    float BustFullness,
    float BustSeparation,
    float BustHeight,
    float ShoulderRoundness,
    float HipSmoothness,
    float GluteFullness,
    float EarScale,
    float EyeDepth,
    float EyeRadius,
    bool DetailedEars,
    bool DetailedEyes,
    bool DetailedToes,
    float FingerCurl,
    float ElbowRelax)
{
    public static BodySculptParams Defaults() => new(
        BustFullness: 1.0f,
        BustSeparation: 1.0f,
        BustHeight: 0.0f,
        ShoulderRoundness: 1.0f,
        HipSmoothness: 1.0f,
        GluteFullness: 1.0f,
        EarScale: 1.0f,
        EyeDepth: 0.026f,
        EyeRadius: 0.044f,
        DetailedEars: true,
        DetailedEyes: true,
        DetailedToes: true,
        FingerCurl: 0.16f,
        ElbowRelax: 0.28f);
}

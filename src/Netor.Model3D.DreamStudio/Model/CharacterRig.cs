using System.Numerics;

namespace Netor.Model3D.DreamStudio.Model;

// q-v1 只标记包契约。+Z 为前，+X 为角色左侧；以下尺寸在绑定空间中，原点在双脚之间。
internal sealed class CharacterRig
{
    public const float CentimetersPerUnit = 30;
    public const float BaseHeight = 168 / CentimetersPerUnit;
    public const float HeadHeight = BaseHeight / 7.5f;
    public const float Ankle = .24f;
    public const float PalmLength = .32f;
    public const float NeckBase = .145f;

    // 足部最宽前后弧的中心为 .297，半长为 .5；踝的 Z 为 0。
    private const float AnkleFraction = .5f - .297f;

    private readonly float _defaultLegX;
    private readonly float _defaultHipWidth;
    private readonly float _defaultShoulderDrop;

    public CharacterRig(Character character, BodyProfile? body = null)
    {
        var p = (body ?? BodyProfile.Defaults()).Proportions;

        BaseHeightUnits = p.BaseHeightCm / CentimetersPerUnit;
        HeadHeightUnits = BaseHeightUnits / p.HeadRatio;
        AnkleHeight = p.Ankle;
        PalmLengthUnits = p.PalmLength;
        NeckBaseUnits = p.NeckBase;
        HipToWaist = p.HipToWaist;
        _defaultLegX = p.LegX;
        _defaultHipWidth = p.HipWidth;
        _defaultShoulderDrop = p.ShoulderDrop;

        Calf = p.Calf * character.Size("calfLength");
        Thigh = p.Thigh * character.Size("thighLength");
        LegX = p.LegX * character.Size("legSpacing");
        HipWidth = (p.HipWidth + .5f * (LegX - _defaultLegX)) * character.Size("hipWidth");
        HipDepth = p.HipDepth * character.Size("hipDepth");
        WaistWidth = p.WaistWidth * character.Size("waistWidth");
        WaistDepth = p.WaistDepth * character.Size("waistDepth");
        Chest = p.ChestWidth * character.Size("chestWidth");
        ChestDepth = p.ChestDepth * character.Size("chestDepth");
        Torso = p.Torso * character.Size("torsoLength");
        Shoulder = p.Shoulder * character.Size("shoulderWidth");
        ShoulderDrop = p.ShoulderDrop * character.Size("shoulderSlope");
        UpperArm = p.UpperArm * character.Size("upperArmLength");
        Forearm = p.Forearm * character.Size("forearmLength");
        PalmWidth = p.PalmWidth * character.Size("palmWidth");
        FingerLength = p.FingerLength * character.Size("fingerLength");
        FootLength = p.FootLength * character.Size("footLength");
        FootWidth = p.FootWidth * character.Size("footWidth");
        HeadScale = new Vector3(character.Size("headWidth"), character.Size("faceLength"), 1)
            * character.Size("headScale");
        float bodyBelowNeck = p.Ankle + p.Calf + p.Thigh + p.HipToWaist + p.Torso;
        Neck = (BaseHeightUnits - bodyBelowNeck - HeadHeightUnits) * character.Size("neckLength");
        _heightSize = character.Size("height");
    }

    private readonly float _heightSize;

    public float BaseHeightUnits { get; }
    public float HeadHeightUnits { get; }
    public float AnkleHeight { get; }
    public float PalmLengthUnits { get; }
    public float NeckBaseUnits { get; }
    public float HipToWaist { get; }

    public float Calf { get; }
    public float Thigh { get; }
    public float Knee => AnkleHeight + Calf;
    public float Hip => Knee + Thigh;
    public float Waist => Hip + HipToWaist;
    public float LegX { get; }
    public float HipWidth { get; }
    public float HipDepth { get; }
    public float WaistWidth { get; }
    public float WaistDepth { get; }
    public float Chest { get; }
    public float ChestDepth { get; }
    public float Torso { get; }
    public float Shoulder { get; }
    public float ShoulderDrop { get; }
    public float UpperArm { get; }
    public float Forearm { get; }
    public float PalmWidth { get; }
    public float FingerLength { get; }
    public float FootLength { get; }
    public float FootWidth { get; }
    public Vector3 HeadScale { get; }
    public float Neck { get; }
    public float HeadY => Torso + Neck + HeadHeightUnits * HeadScale.Y / 2;
    public float Crown => Waist + HeadY + HeadHeightUnits * HeadScale.Y / 2;

    // 局部参数改变各段占比，只有 height 改变标尺读数；整形以足底为中心做等比归一。
    public float Scale => _heightSize * BaseHeightUnits / Crown;

    // 最宽髋、最窄肩和最短上臂组合需要约 .435 的横向分量，给垂腕留出胯侧余量。
    public float RestAngle => MathF.Asin(Math.Clamp((HipWidth + .092f - Shoulder) / UpperArm, .095f, .45f));
    public Vector3 ShoulderOffset(int side) =>
        new(side * Shoulder, Torso + (_defaultShoulderDrop - ShoulderDrop), -.022f);
    public Vector3 ElbowOffset => new(0, -UpperArm, 0);
    public Vector3 WristOffset => new(0, -Forearm, 0);
    public Vector3 AnklePoint(int side) => new(side * LegX, AnkleHeight, 0);
    public Vector3 KneePoint(int side) => new(side * (LegX - .032f), Knee, .039f);
    public Vector3 HipPoint(int side) => new(side * (_defaultLegX + .001f + .45f * (LegX - _defaultLegX)), Hip, -.028f);

    public Vector3 BallPoint(int side) => new(side * LegX, .076f, (.72f - AnkleFraction) * FootLength);

    public Vector3 ToePoint(int side, int digit)
    {
        if (digit is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(digit));

        // 趾根对齐前掌包络（含脚掌前缘 +.095*z 外偏），五趾从内侧大趾向外侧小趾紧密排布、按足趾弧线后收。
        ReadOnlySpan<float> lateralNorm = [-.52f, -.13f, .20f, .50f, .77f];
        ReadOnlySpan<float> forwardShift = [.000f, .005f, -.018f, -.044f, -.074f];
        float forward = (.83f - AnkleFraction + forwardShift[digit]) * FootLength;
        float forefootShift = .095f * MathF.Max(0f, forward * .87f);
        float lateral = forefootShift + lateralNorm[digit] * FootWidth;
        return new(side * (LegX + lateral), .045f, forward);
    }
}

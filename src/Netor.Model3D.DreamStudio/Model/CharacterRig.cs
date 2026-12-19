using System.Numerics;

namespace Netor.Model3D.DreamStudio.Model;

// q-v1 只标记包契约。+Z 为前，+X 为角色左侧；以下尺寸在绑定空间中，原点在双脚之间。
internal sealed class CharacterRig(Character character)
{
    public const float CentimetersPerUnit = 30;
    public const float BaseHeight = 168 / CentimetersPerUnit;
    public const float HeadHeight = BaseHeight / 7.5f;
    public const float Ankle = .24f;
    public const float PalmLength = .32f;
    public const float NeckBase = .145f;

    // 原颈侧环在肩关节上方 .197，肩峰外沿在 -.105 + .194；只把落差的变化传给肩关节。
    private const float DefaultShoulderDrop = .197f - .089f;
    // 足部最宽前后弧的中心为 .297，半长为 .5；踝的 Z 为 0。
    private const float AnkleFraction = .5f - .297f;

    public float Calf { get; } = 1.35f * character.Size("calfLength");
    public float Thigh { get; } = 1.35f * character.Size("thighLength");
    public float Knee => Ankle + Calf;
    public float Hip => Knee + Thigh;
    public float Waist => Hip + .46f;
    public float LegX { get; } = .295f * character.Size("legSpacing");
    public float HipWidth => (.609f + .5f * (LegX - .295f)) * character.Size("hipWidth");
    public float HipDepth { get; } = .37f * character.Size("hipDepth");
    public float WaistWidth { get; } = .38f * character.Size("waistWidth");
    public float WaistDepth { get; } = .30f * character.Size("waistDepth");
    public float Chest { get; } = .484f * character.Size("chestWidth");
    public float ChestDepth { get; } = .39f * character.Size("chestDepth");
    public float Torso { get; } = 1.14f * character.Size("torsoLength");
    public float Shoulder { get; } = .536f * character.Size("shoulderWidth");
    public float ShoulderDrop { get; } = DefaultShoulderDrop * character.Size("shoulderSlope");
    public float UpperArm { get; } = .99f * character.Size("upperArmLength");
    public float Forearm { get; } = .827f * character.Size("forearmLength");
    public float PalmWidth { get; } = .131f * character.Size("palmWidth");
    public float FingerLength { get; } = .274f * character.Size("fingerLength");
    public float FootLength { get; } = .807f * character.Size("footLength");
    public float FootWidth { get; } = .158f * character.Size("footWidth");
    public Vector3 HeadScale { get; } = new Vector3(character.Size("headWidth"), character.Size("faceLength"), 1)
        * character.Size("headScale");
    public float Neck { get; } = (BaseHeight - 4.54f - HeadHeight) * character.Size("neckLength");
    public float HeadY => Torso + Neck + HeadHeight * HeadScale.Y / 2;
    public float Crown => Waist + HeadY + HeadHeight * HeadScale.Y / 2;

    // 局部参数改变各段占比，只有 height 改变标尺读数；整形以足底为中心做等比归一。
    public float Scale => character.Size("height") * BaseHeight / Crown;

    // 最宽髋、最窄肩和最短上臂组合需要约 .435 的横向分量，给垂腕留出胯侧余量。
    public float RestAngle => MathF.Asin(Math.Clamp((HipWidth + .092f - Shoulder) / UpperArm, .095f, .45f));
    public Vector3 ShoulderOffset(int side) =>
        new(side * Shoulder, Torso + (DefaultShoulderDrop - ShoulderDrop), -.022f);
    public Vector3 ElbowOffset => new(0, -UpperArm, 0);
    public Vector3 WristOffset => new(0, -Forearm, 0);
    public Vector3 AnklePoint(int side) => new(side * LegX, Ankle, 0);
    public Vector3 KneePoint(int side) => new(side * (LegX - .032f), Knee, .039f);
    public Vector3 HipPoint(int side) => new(side * (.296f + .45f * (LegX - .295f)), Hip, -.028f);

    public Vector3 BallPoint(int side) => new(side * LegX, .076f, (.72f - AnkleFraction) * FootLength);

    public Vector3 ToePoint(int side, int digit)
    {
        if (digit is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(digit));

        // 趾根从内侧大趾向外排布，小趾一侧逐渐后收。两侧沿足中线镜像。
        float lateral = (digit - 2) * .30f * FootWidth;
        float forward = (.86f - .01f * digit - AnkleFraction) * FootLength;
        return new(side * (LegX + lateral), .045f, forward);
    }
}

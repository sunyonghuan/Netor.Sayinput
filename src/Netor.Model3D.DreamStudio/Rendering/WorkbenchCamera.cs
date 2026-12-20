using System.Numerics;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

// 移动投影中心而不偏转光轴。视口仍铺满窗口，地网格也能透过右侧玻璃显示。
internal sealed class WorkbenchCamera() : PerspectiveCamera(30, 1, .1f, 90)
{
    public const float InitialPitch = .24f;
    public const float InitialYaw = -.24f;
    internal const float Distance = 16f;
    private const float FullHeight = 7.7f;
    private const float FullWidth = 4.9f;
    private const float FocusMargin = 1.12f;
    private float _shift;

    internal static bool ValidViewport(float width, float height) =>
        float.IsFinite(width) && float.IsFinite(height) && width >= 1 && height >= 1;

    internal static bool ValidSphere(Vector3 center, float radius) =>
        radius is > 0 and < Distance && float.IsFinite(center.X) && float.IsFinite(center.Y) && float.IsFinite(center.Z);

    internal static float ClampZoom(float zoom, bool local) =>
        local ? Math.Clamp(zoom, .6f, 1.6f) : Math.Clamp(zoom, .42f, 2.8f);

    internal static Vector3 FullBodyCenter(float zoom) => new(0, 3.02f + .92f * Math.Max(0, zoom - 1), 0);

    public void Frame(float width, float height, float inset, float yaw, float pitch, float zoom)
    {
        zoom = ClampZoom(zoom, local: false);
        Fit(width, height, inset, yaw, pitch, zoom, FullBodyCenter(zoom), FullWidth, FullHeight);
    }

    internal void FrameFocus(float width, float height, float inset, float yaw, float pitch, float zoom,
        Vector3 center, float radius)
    {
        if (!ValidSphere(center, radius))
        {
            Frame(width, height, inset, InitialYaw, InitialPitch, 1);
            return;
        }
        // 球的切线与过球心的成像平面相交，得到能包住轮廓的直径。
        float span = FocusMargin * 2 * radius * Distance / MathF.Sqrt(Distance * Distance - radius * radius);
        Fit(width, height, inset, yaw, pitch, ClampZoom(zoom, local: true), center, span, span);
    }

    internal void FrameReference(float width, float height, float yaw, float pitch, float zoom, Vector3 target) =>
        Fit(width, height, 0, yaw, pitch, zoom, target, 6.5f, 6.5f);

    private void Fit(float width, float height, float inset, float yaw, float pitch, float zoom,
        Vector3 target, float minWidth, float minHeight)
    {
        if (!ValidViewport(width, height) || !float.IsFinite(yaw) || !float.IsFinite(pitch)) return;
        inset = float.IsNaN(inset) ? 0 : Math.Clamp(inset, 0, width - 1);
        float available = Math.Max(1, width - inset);
        float span = Math.Max(minHeight, minWidth * height / available) / zoom;
        float fov = 360 / MathF.PI * MathF.Atan(span / (2 * Distance));
        if (fov is not (> 0 and < 180)) return;
        _shift = inset / width;
        Aspect = width / height;
        Fov = fov;
        InvalidateProjection();

        float horizontal = MathF.Cos(pitch);
        Position = target + Distance * new Vector3(-MathF.Sin(yaw) * horizontal,
            MathF.Sin(pitch), MathF.Cos(yaw) * horizontal);
        LookAt(target);
    }

    protected override Matrix4x4 ComputeProjection()
    {
        var projection = base.ComputeProjection();
        // Arc 采用行向量，裁剪空间 w = -z，透视除法后整体左移 inset / width。
        projection.M31 = _shift;
        return projection;
    }
}

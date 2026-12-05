namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 面板玻璃与胶囊的相对位置：玻璃水平居中于胶囊圆心，底边落在胶囊圆心上方一段距离，
/// 于是面板从胶囊正上方长出来，不遮挡胶囊本身。
/// <para>
/// 与原型的关系：<c>.panel-wrap { left:0; bottom: calc(var(--box)/2 + 20px); transform:translateX(-50%) }</c>。
/// 即玻璃底边距胶囊圆心 <c>box/2 + 20</c>，玻璃水平中心与圆心同一条竖线。
/// </para>
/// <para>
/// 面板窗口比玻璃大一圈：四周留阴影区，否则投影会被窗口边缘切掉，看起来像一块硬边矩形。
/// 这些留白不对称（下方投影更远），所以定位必须扣除，不能简单按窗口尺寸算。
/// </para>
/// </summary>
public static class PanelGeometry
{
    /// <summary>玻璃与窗口左缘的留白（逻辑像素），给投影留位置。</summary>
    public const int InsetLeft = 18;

    /// <summary>玻璃与窗口右缘的留白（逻辑像素）。</summary>
    public const int InsetRight = 18;

    /// <summary>玻璃与窗口上缘的留白（逻辑像素）。</summary>
    public const int InsetTop = 16;

    /// <summary>
    /// 玻璃与窗口下缘的留白（逻辑像素）。原型投影是 <c>0 10px 26px</c>：
    /// 向下偏 10、模糊半径 26，实际影响范围约 <c>10 + 26 = 36</c>，这里留 36 才不会把投影切出一条硬边。
    /// </summary>
    public const int InsetBottom = 36;

    /// <summary>玻璃底边到胶囊圆心的距离（逻辑像素），等于原型的 <c>box/2 + 20</c>。</summary>
    public const int GapBase = 20;

    /// <summary>玻璃底边到胶囊圆心的距离：胶囊越大，间距跟着长，视觉比例不变。</summary>
    public static int Gap(CapsuleMetrics metrics) =>
        (int)Math.Round(metrics.Box / 2 + GapBase);

    /// <summary>
    /// 求面板窗口左上角（物理像素）。
    /// <paramref name="anchorX"/> / <paramref name="anchorY"/> 是胶囊圆心的物理坐标，
    /// <paramref name="gap"/> 是玻璃底边到圆心的物理距离。
    /// 返回值里的两个 bool 表示是否被工作区边缘夹住，供调用方决定要不要改对齐方向。
    /// </summary>
    public static (int X, int Y, bool ClampedLeft, bool ClampedRight) Place(
        PixelSpan area,
        int anchorX,
        int anchorY,
        int gap,
        int windowWidth,
        int windowHeight,
        int insetLeft,
        int insetRight,
        int insetBottom)
    {
        var glassWidth = Math.Max(0, windowWidth - insetLeft - insetRight);
        var x = anchorX - insetLeft - glassWidth / 2;
        var y = anchorY - gap - windowHeight + insetBottom;

        var clampedX = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - windowWidth));
        var clampedY = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - windowHeight));
        return (clampedX, clampedY, clampedX > x, clampedX < x);
    }

    /// <summary>面板窗口应有的大小（逻辑像素）：玻璃内容宽高 + 四周阴影留白。</summary>
    public static (int Width, int Height) WindowSize(double glassWidth, double glassHeight) =>
        ((int)Math.Ceiling(glassWidth) + InsetLeft + InsetRight,
            (int)Math.Ceiling(glassHeight) + InsetTop + InsetBottom);
}

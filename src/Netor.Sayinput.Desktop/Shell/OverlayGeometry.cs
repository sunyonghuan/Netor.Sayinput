namespace Netor.Sayinput.Desktop.Shell;

/// <summary>工作区矩形，单位是物理像素。</summary>
public readonly record struct PixelSpan(int X, int Y, int Right, int Bottom)
{
    public int Width => Right - X;

    public int Height => Bottom - Y;

    public int CenterX => X + Width / 2;
}

/// <summary>
/// 悬浮胶囊的落位计算。
/// <para>
/// 位置模型是「工作区水平居中 + 距底边一段距离」：
/// 原型（<c>docs/界面原型/胶囊与面板动效.html</c>）的锚点是屏幕正中，
/// 胶囊圆心恒在水平中线、靠屏幕下方，面板从胶囊正上方生长。
/// 旧实现记的是「距右下角偏移」，居中放置下这个坐标没有意义，故一并改掉。
/// </para>
/// <para>
/// 传入的屏幕矩形是物理像素，偏移按逻辑像素记忆，换算统一走 <see cref="Physical"/>。
/// </para>
/// <para>
/// <paramref name="inset"/> 是窗口为容纳光晕而留的透明边（<see cref="CapsuleMetrics.AnchorInset"/>）。
/// 窗口比视觉本体大一圈，若把整块窗口当作「胶囊」来量，胶囊尺寸一变就会连带改变离底边的高度——
/// 用户看到的是「调大胶囊它自己往上跳」。这个参数让距底距离始终按视觉本体算。
/// </para>
/// </summary>
public static class OverlayGeometry
{
    /// <summary>默认距工作区底边的距离（逻辑像素）。</summary>
    public const int DefaultBottomMargin = 24;

    /// <summary>拖动后吸附到边缘的最小距离（逻辑像素）。</summary>
    public const int SnapPx = 12;

    /// <summary>居中靠下：水平居中，底边留 <see cref="DefaultBottomMargin"/>。</summary>
    public static (int X, int Y) Default(
        PixelSpan area,
        double scale,
        int logicalWidth,
        int logicalHeight,
        double inset = 0) =>
        CenterBottom(area, scale, logicalWidth, logicalHeight, 0, DefaultBottomMargin, inset);

    /// <summary>
    /// 按「水平偏移 + 距底距离」求左上角坐标。
    /// <paramref name="dx"/> 为正向右偏，<paramref name="dy"/> 为视觉本体距工作区底边的距离。
    /// 结果被夹进工作区，保证胶囊不会被放到屏幕外。
    /// </summary>
    public static (int X, int Y) CenterBottom(
        PixelSpan area,
        double scale,
        int logicalWidth,
        int logicalHeight,
        int dx,
        int dy,
        double inset = 0)
    {
        var width = Physical(logicalWidth, scale);
        var height = Physical(logicalHeight, scale);
        var x = area.CenterX - width / 2 + Physical(dx, scale);

        // 窗口底边比视觉本体低 inset，所以要把这段透明边加回去，
        // 视觉底边才真正落在「工作区底边上方 dy」。
        var y = area.Bottom - Physical(dy, scale) - height + Physical(inset, scale);
        return (
            Math.Clamp(x, area.X, Math.Max(area.X, area.Right - width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - height)));
    }

    /// <summary>
    /// 解析记忆里的偏移。<paramref name="offset"/> 形如 <c>"0,24"</c>。
    /// <para>
    /// 旧版本存的是「距右下角偏移」，量级是上千像素；新语义下水平偏移不可能超过工作区半宽。
    /// 因此一旦解析出的 dx 越界，就判定为旧格式并退回默认落位——
    /// 不这么做的话，老配置会把胶囊推到屏幕最右缘，用户会以为居中没生效。
    /// </para>
    /// </summary>
    public static (int X, int Y) Resolve(
        PixelSpan area,
        double scale,
        string? offset,
        int logicalWidth,
        int logicalHeight,
        double inset = 0)
    {
        if (!TryParse(offset, out var dx, out var dy))
        {
            return Default(area, scale, logicalWidth, logicalHeight, inset);
        }

        var halfWidth = Math.Max(1, area.Width / 2);
        if (Math.Abs(Physical(dx, scale)) > halfWidth || dy < 0)
        {
            return Default(area, scale, logicalWidth, logicalHeight, inset);
        }

        return CenterBottom(area, scale, logicalWidth, logicalHeight, dx, dy, inset);
    }

    /// <summary>把窗口位置写回「水平偏移 + 距底距离」。</summary>
    public static string Format(
        PixelSpan area,
        double scale,
        int x,
        int y,
        int logicalWidth,
        int logicalHeight,
        double inset = 0)
    {
        var factor = Scale(scale);
        var width = Physical(logicalWidth, scale);
        var height = Physical(logicalHeight, scale);
        var dx = (int)Math.Round((x + width / 2 - area.CenterX) / factor);

        // 与 CenterBottom 对称：先扣掉窗口底部的透明边，才是视觉本体的距底距离，
        // 否则每次记忆都把 inset 存成额外高度，位置会一轮一轮往上漂。
        var dy = (int)Math.Round((area.Bottom - y - height + Physical(inset, scale)) / factor);

        // 贴边吸附：手拖到极近边缘时把值归到 <see cref="SnapPx"/> 的整数倍，
        // 免得同一位置每次松手都存进不同的偏移，下次启动看起来像「跑了」。
        if (Math.Abs(dy) < SnapPx)
        {
            dy = SnapPx;
        }

        return dx + "," + dy;
    }

    public static int Physical(int logical, double scale) =>
        (int)Math.Round(logical * Scale(scale));

    public static int Physical(double logical, double scale) =>
        (int)Math.Round(logical * Scale(scale));

    public static double Scale(double scale) => scale <= 0 ? 1 : scale;

    public static bool TryParse(string? offset, out int dx, out int dy)
    {
        dx = 0;
        dy = DefaultBottomMargin;
        if (string.IsNullOrWhiteSpace(offset))
        {
            return false;
        }

        var parts = offset.Split(',');
        return parts.Length == 2
            && int.TryParse(parts[0], out dx)
            && int.TryParse(parts[1], out dy);
    }
}

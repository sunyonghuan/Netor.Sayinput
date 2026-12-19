using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

/// <summary>
/// 按 11 §5 UV 约定生成 UV 线框参考图、方向测试图（上红下蓝）与默认程序化皮肤基底贴图。
/// 全部输出通过引擎内置 <see cref="Png.Encode(int, int, ReadOnlySpan{byte})"/> 生成，零第三方依赖、完全兼容 Native AOT。
/// 像素行序采用 PNG 标准自顶向下（row 0 = 顶部 v = 1；row H-1 = 底部 v = 0，与 <see cref="Texture.FlipY"/> = true 匹配）。
/// </summary>
internal static class UvLayout
{
    public const int DefaultReferenceSize = 1024;
    public const int DefaultSkinSize = 512;

    /// <summary>
    /// 生成 UV 线框参考图 PNG 字节：
    /// 标出 <c>u = 0.5</c> 正前中线、眼/鼻/口/眉/耳区域网格框、顶部（v = 1）与底部（v = 0）方向标记条。
    /// </summary>
    public static byte[] ExportReferencePng(int size = DefaultReferenceSize)
    {
        ValidateSize(size);
        byte[] rgba = new byte[size * size * 4];

        // 1. 浅灰棋盘背景，便于作画对齐像素与 UV 比例
        int tile = Math.Max(size / 32, 8);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool even = ((x / tile) + (y / tile)) % 2 == 0;
                byte bg = even ? (byte)242 : (byte)228;
                SetPixel(rgba, size, x, y, bg, bg, bg, 255);
            }
        }

        // 2. 顶部 v = 1（头顶，暖红条）与底部 v = 0（下颌/底边，靛蓝条）方向标记
        int bandHeight = Math.Max(size / 32, 8);
        FillRect(rgba, size, 0, 0, size, bandHeight, 210, 68, 68, 255);
        FillRect(rgba, size, 0, size - bandHeight, size, bandHeight, 56, 108, 214, 255);

        // 3. 16x16 主网格线（细灰）与 4x4 象限线（中灰）
        for (int i = 1; i < 16; i++)
        {
            int pos = i * size / 16;
            bool major = i % 4 == 0;
            byte c = major ? (byte)130 : (byte)185;
            DrawHLine(rgba, size, 0, size - 1, pos, c, c, c, 255, major ? 2 : 1);
            DrawVLine(rgba, size, pos, 0, size - 1, c, c, c, 255, major ? 2 : 1);
        }

        // 4. u = 0.5 正前中线（醒目品红，双像素宽）
        int centerX = size / 2;
        DrawVLine(rgba, size, centerX, 0, size - 1, 220, 36, 140, 255, Math.Max(size / 256, 2));

        // 5. 脸部区域框（UV 坐标：u in [0,1], v=0 在底行 → py = (1 - v) * size）
        // 正脸核心区（u: 0.30..0.70, v: 0.12..0.82）
        DrawUvRect(rgba, size, 0.30f, 0.12f, 0.70f, 0.82f, 70, 125, 190, 255, 2);

        // 左右眉区（v: 0.59..0.65）
        DrawUvRect(rgba, size, 0.35f, 0.59f, 0.47f, 0.65f, 120, 80, 45, 255, 2);
        DrawUvRect(rgba, size, 0.53f, 0.59f, 0.65f, 0.65f, 120, 80, 45, 255, 2);

        // 左右眼区（v: 0.48..0.57）
        DrawUvRect(rgba, size, 0.35f, 0.48f, 0.47f, 0.57f, 36, 150, 110, 255, 2);
        DrawUvRect(rgba, size, 0.53f, 0.48f, 0.65f, 0.57f, 36, 150, 110, 255, 2);

        // 鼻梁与鼻翼区（u: 0.46..0.54, v: 0.36..0.50）
        DrawUvRect(rgba, size, 0.46f, 0.36f, 0.54f, 0.50f, 200, 120, 40, 255, 2);

        // 唇部/口区（u: 0.43..0.57, v: 0.23..0.32）
        DrawUvRect(rgba, size, 0.43f, 0.23f, 0.57f, 0.32f, 210, 62, 92, 255, 2);

        // 左右耳区（侧脑 u: 0.16..0.24 与 0.76..0.84, v: 0.38..0.56）
        DrawUvRect(rgba, size, 0.16f, 0.38f, 0.24f, 0.56f, 130, 95, 170, 255, 2);
        DrawUvRect(rgba, size, 0.76f, 0.38f, 0.84f, 0.56f, 130, 95, 170, 255, 2);

        // 6. v 方向指示箭头（沿 u = 0.08 从底指向上方 v = 1）
        int arrowX = (int)(0.08f * size);
        int yBottom = (int)(0.88f * size);
        int yTop = (int)(0.12f * size);
        DrawVLine(rgba, size, arrowX, yTop, yBottom, 30, 30, 30, 255, Math.Max(size / 256, 2));
        int headLen = Math.Max(size / 32, 10);
        for (int i = 0; i <= headLen; i++)
        {
            SetPixelSafe(rgba, size, arrowX - i, yTop + i, 30, 30, 30, 255);
            SetPixelSafe(rgba, size, arrowX + i, yTop + i, 30, 30, 30, 255);
            SetPixelSafe(rgba, size, arrowX - i, yTop + i + 1, 30, 30, 30, 255);
            SetPixelSafe(rgba, size, arrowX + i, yTop + i + 1, 30, 30, 30, 255);
        }

        return Png.Encode(size, size, rgba);
    }

    /// <summary>
    /// 生成方向测试图 PNG 字节（11 §5 V18 验收用）：
    /// 上半部（v > 0.5，图像顶行）纯红，下半部（v &lt; 0.5，图像底行）纯蓝，
    /// 水平中线（v = 0.5）为亮黄，正前中线（u = 0.5）为纯白。
    /// </summary>
    public static byte[] ExportOrientationTestPng(int size = DefaultSkinSize)
    {
        ValidateSize(size);
        byte[] rgba = new byte[size * size * 4];
        int half = size / 2;

        for (int y = 0; y < size; y++)
        {
            bool topHalf = y < half;
            byte r = topHalf ? (byte)230 : (byte)36;
            byte g = topHalf ? (byte)42 : (byte)86;
            byte b = topHalf ? (byte)42 : (byte)228;

            for (int x = 0; x < size; x++)
            {
                SetPixel(rgba, size, x, y, r, g, b, 255);
            }
        }

        // 水平中线 v = 0.5（亮黄）
        int lineWidth = Math.Max(size / 128, 2);
        DrawHLine(rgba, size, 0, size - 1, half, 250, 232, 60, 255, lineWidth);

        // 垂直中线 u = 0.5（纯白）
        DrawVLine(rgba, size, half, 0, size - 1, 255, 255, 255, 255, lineWidth);

        return Png.Encode(size, size, rgba);
    }

    /// <summary>
    /// 生成默认程序化皮肤基底贴图 PNG 字节（默认 512×512）：
    /// 柔和均匀暖象牙肤色 + 轻微脸颊红晕、鼻尖暖红、唇部柔粉、耳廓与颈底微阴影，
    /// 可直接作为 <c>data/textures/skin.png</c> 初始底图或测试样本。
    /// </summary>
    public static byte[] ExportDefaultSkinPng(int size = DefaultSkinSize)
    {
        ValidateSize(size);
        byte[] rgba = new byte[size * size * 4];

        // 基础暖象牙肤色（sRGB 0..1）
        const float baseR = 0.965f;
        const float baseG = 0.845f;
        const float baseB = 0.768f;

        for (int y = 0; y < size; y++)
        {
            // PNG row 0 = 顶部 (v = 1)，row size-1 = 底部 (v = 0)
            float v = 1f - ((y + 0.5f) / size);
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size;

                float r = baseR;
                float g = baseG;
                float b = baseB;

                // 顶部额头与下颌微明暗过渡，增强立体柔和感
                float crownShade = SmoothStep(0.84f, 1.0f, v) * 0.045f;
                float chinShade = (1f - SmoothStep(0.0f, 0.16f, v)) * 0.055f;
                float shade = crownShade + chinShade;
                r -= shade * 0.7f;
                g -= shade * 1.0f;
                b -= shade * 1.1f;

                // 左右脸颊柔和红晕（u = 0.39 / 0.61, v = 0.41）
                float blushL = Gaussian2D(u, v, 0.39f, 0.41f, 0.060f, 0.048f);
                float blushR = Gaussian2D(u, v, 0.61f, 0.41f, 0.060f, 0.048f);
                float blush = MathF.Min(1f, blushL + blushR);
                r = Lerp(r, 0.975f, blush * 0.32f);
                g = Lerp(g, 0.715f, blush * 0.32f);
                b = Lerp(b, 0.695f, blush * 0.32f);

                // 鼻尖轻微暖色（u = 0.50, v = 0.42）
                float nose = Gaussian2D(u, v, 0.50f, 0.42f, 0.022f, 0.026f);
                r = Lerp(r, 0.970f, nose * 0.22f);
                g = Lerp(g, 0.760f, nose * 0.22f);
                b = Lerp(b, 0.710f, nose * 0.22f);

                // 唇部柔粉暖色（u = 0.50, v = 0.275）
                float lip = Gaussian2D(u, v, 0.50f, 0.275f, 0.042f, 0.020f);
                r = Lerp(r, 0.905f, lip * 0.58f);
                g = Lerp(g, 0.560f, lip * 0.58f);
                b = Lerp(b, 0.580f, lip * 0.58f);

                // 左右耳廓淡淡暖红（u = 0.20 / 0.80, v = 0.47）
                float earL = Gaussian2D(u, v, 0.20f, 0.47f, 0.035f, 0.060f);
                float earR = Gaussian2D(u, v, 0.80f, 0.47f, 0.035f, 0.060f);
                float ear = MathF.Min(1f, earL + earR);
                r = Lerp(r, 0.955f, ear * 0.24f);
                g = Lerp(g, 0.735f, ear * 0.24f);
                b = Lerp(b, 0.680f, ear * 0.24f);

                SetPixel(rgba, size, x, y, ToByte(r), ToByte(g), ToByte(b), 255);
            }
        }

        return Png.Encode(size, size, rgba);
    }

    private static void ValidateSize(int size)
    {
        if (!TextureStore.IsAllowedDimension(size))
        {
            throw new ArgumentOutOfRangeException(
                nameof(size),
                size,
                "UV 与程序化贴图尺寸须符合 11 §6 契约：512、1024 或 2048");
        }
    }

    private static void DrawUvRect(
        byte[] rgba,
        int size,
        float u0,
        float v0,
        float u1,
        float v1,
        byte r,
        byte g,
        byte b,
        byte a,
        int thickness)
    {
        int x0 = Math.Clamp((int)(u0 * size), 0, size - 1);
        int x1 = Math.Clamp((int)(u1 * size), 0, size - 1);
        // v = 0 对应底行 (size - 1)，v = 1 对应顶行 (0)
        int yTop = Math.Clamp((int)((1f - v1) * size), 0, size - 1);
        int yBottom = Math.Clamp((int)((1f - v0) * size), 0, size - 1);

        DrawHLine(rgba, size, x0, x1, yTop, r, g, b, a, thickness);
        DrawHLine(rgba, size, x0, x1, yBottom, r, g, b, a, thickness);
        DrawVLine(rgba, size, x0, yTop, yBottom, r, g, b, a, thickness);
        DrawVLine(rgba, size, x1, yTop, yBottom, r, g, b, a, thickness);
    }

    private static void FillRect(
        byte[] rgba,
        int size,
        int x0,
        int y0,
        int width,
        int height,
        byte r,
        byte g,
        byte b,
        byte a)
    {
        int xEnd = Math.Min(size, x0 + width);
        int yEnd = Math.Min(size, y0 + height);
        for (int y = Math.Max(0, y0); y < yEnd; y++)
        {
            for (int x = Math.Max(0, x0); x < xEnd; x++)
            {
                SetPixel(rgba, size, x, y, r, g, b, a);
            }
        }
    }

    private static void DrawHLine(
        byte[] rgba,
        int size,
        int x0,
        int x1,
        int y,
        byte r,
        byte g,
        byte b,
        byte a,
        int thickness)
    {
        int half = thickness / 2;
        for (int dy = -half; dy < thickness - half; dy++)
        {
            int py = y + dy;
            if (py < 0 || py >= size) continue;
            for (int x = Math.Max(0, x0); x <= Math.Min(size - 1, x1); x++)
            {
                SetPixel(rgba, size, x, py, r, g, b, a);
            }
        }
    }

    private static void DrawVLine(
        byte[] rgba,
        int size,
        int x,
        int y0,
        int y1,
        byte r,
        byte g,
        byte b,
        byte a,
        int thickness)
    {
        int half = thickness / 2;
        for (int dx = -half; dx < thickness - half; dx++)
        {
            int px = x + dx;
            if (px < 0 || px >= size) continue;
            for (int y = Math.Max(0, y0); y <= Math.Min(size - 1, y1); y++)
            {
                SetPixel(rgba, size, px, y, r, g, b, a);
            }
        }
    }

    private static void SetPixel(byte[] rgba, int size, int x, int y, byte r, byte g, byte b, byte a)
    {
        int idx = (y * size + x) * 4;
        rgba[idx] = r;
        rgba[idx + 1] = g;
        rgba[idx + 2] = b;
        rgba[idx + 3] = a;
    }

    private static void SetPixelSafe(byte[] rgba, int size, int x, int y, byte r, byte g, byte b, byte a)
    {
        if (x < 0 || x >= size || y < 0 || y >= size) return;
        SetPixel(rgba, size, x, y, r, g, b, a);
    }

    private static float Gaussian2D(float u, float v, float cu, float cv, float su, float sv)
    {
        float du = (u - cu) / su;
        float dv = (v - cv) / sv;
        return MathF.Exp(-0.5f * (du * du + dv * dv));
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
}

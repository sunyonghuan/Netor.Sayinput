using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

// 48 × 48 局部坐标；每种纸样只解析一次。颜色和组合取自工作包，不根据名称或 ID 猜测。
internal sealed class WardrobeThumbnail : Control
{
    private const double Canvas = 48;
    private static readonly Pen EdgePen = new(Brush.Parse("#B4F0F5FA"), 1.1);
    private static readonly Pen Stitch = new(Brush.Parse("#9B102135"), 1.3);
    private static readonly Pen Trim = new(Brush.Parse("#E8FFE5AB"), 1.6);
    private static readonly Geometry Form = StreamGeometry.Parse(
        "M21 5 Q24 0 27 5 L27 9 L36 14 L30 24 L34 43 H14 L18 24 L12 14 L21 9 Z");
    private static readonly Dictionary<string, Pattern> Patterns = new()
    {
        ["buns"] = new("双髻", "M10 19 C-4 14 8 -1 17 10 Q24 7 31 10 C40 -1 52 14 38 19 Q44 32 34 40 L32 24 Q22 24 18 17 L15 24 L13 40 Q4 31 10 19Z", "M10 18 Q10 10 17 10 M31 10 Q38 12 38 18"),
        ["longHair"] = new("披发", "M7 43 Q11 34 10 21 C9 -1 37 -2 38 19 Q38 38 42 43 L29 40 L32 20 Q22 20 19 13 L16 41 Z", "M14 15 Q17 7 24 9 M35 21 L36 34"),
        ["camellia"] = new("花钗", "M8 43 L22 20 Q13 14 22 11 Q21 1 30 7 Q38 2 38 12 Q48 14 40 21 Q43 31 32 26 Q26 33 23 24 Z", "M27 14 Q32 9 36 15 Q37 21 30 21 Q26 20 27 14 M22 28 L35 29 L35 40"),
        ["jadePin"] = new("玉簪", "M4 42 L26 15 Q25 5 36 6 C50 9 42 25 32 21 Z", "M27 15 L32 20 M36 21 V35 M32 24 V30"),
        ["earring"] = new("耳坠", "M21 11 Q17 3 24 3 Q31 3 27 11 L26 21 C52 44 0 50 22 21 Z", "M17 29 L31 29 M20 38 Q24 41 28 38"),
        ["pendant"] = new("项链", "M5 8 Q24 40 43 8 Q38 22 27 27 C44 48 4 48 21 27 Q11 22 5 8 Z", "M21 26 L27 26 M24 30 L24 36"),
        ["cape"] = new("披肩", "M4 34 L8 16 Q10 9 19 8 Q24 19 29 8 Q38 10 40 16 L44 34 L30 39 L24 18 L18 39 Z", "M6 30 L17 34 L23 16 L25 16 L31 34 L42 30"),
        ["sleeve"] = new("衣袖", "M10 6 Q19 1 27 8 L43 37 Q28 46 5 41 Z", "M6 35 Q27 40 40 32 M11 11 L28 11"),
        ["bangle"] = new("手镯", "F0 M4 24 A20 16 0 1 0 44 24 A20 16 0 1 0 4 24 Z M11 24 A13 10 0 1 0 37 24 A13 10 0 1 0 11 24 Z", "M10 16 Q14 11 22 11 M36 33 L39 29"),
        ["fan"] = new("团扇", "M22 34 C1 33 3 4 24 4 C45 4 47 33 26 34 L26 44 H22 Z", "M23 32 Q20 22 30 14 M23 24 L16 18 M22 28 L33 25"),
        ["bodice"] = new("上衣", "M16 5 L24 12 L32 5 L42 11 L38 22 L34 20 L36 42 H12 L14 20 L10 22 L6 11 Z", "M16 5 L23 14 M32 5 L14 26 M12 37 H36"),
        ["belt"] = new("腰封", "M4 14 Q24 19 44 14 L43 32 Q24 36 5 32 Z", "M5 19 Q24 23 43 19 M5 28 Q24 31 43 28 M20 24 L24 20 L28 24 L24 29 Z"),
        ["pleatedSkirt"] = new("褶裙", "M15 5 H33 Q35 23 44 39 Q24 46 4 39 Q13 23 15 5 Z", "M14 10 H34 M6 35 Q24 41 42 35"),
        ["shortSkirt"] = new("短裙", "M13 10 H35 L44 32 Q24 40 4 32 Z", "M11 15 H37 M6 28 Q24 35 42 28"),
        ["trousers"] = new("长裤", "M12 5 H36 L41 42 L27 44 L24 19 L21 44 L7 42 Z", "M12 10 H36 M8 37 L21 39 M27 39 L40 37"),
        ["dress"] = new("连衣裙", "M17 4 Q24 11 31 4 L39 8 L34 17 L31 15 L30 20 L43 41 Q24 46 5 41 L18 20 L17 15 L14 17 L9 8 Z", "M17 5 L27 15 L31 5 M18 19 H30 M7 37 Q24 41 41 37"),
        ["sock"] = new("短袜", "M13 13 H29 L30 27 L40 34 Q44 43 31 42 L13 36 Z", "M13 19 H29 M33 32 L29 41"),
        ["stocking"] = new("长袜", "M12 4 H29 L27 30 L39 36 Q44 43 30 43 L14 39 Z", "M13 9 H29 M13 12 H29 M31 33 L27 42"),
        ["slipper"] = new("绣鞋", "M5 19 Q19 28 28 19 C45 10 49 31 38 34 L6 35 Z", "M6 30 H41 M27 27 L34 19 M28 20 L34 26"),
        ["boot"] = new("长靴", "M8 5 H28 L25 25 Q28 30 37 30 Q45 32 42 41 H22 L17 38 L16 42 H9 Z", "M9 11 H27 M9 24 H25 M10 35 L41 37")
    };

    private readonly Layer[] _layers;

    public WardrobeThumbnail(Part[] parts)
    {
        Width = Height = Canvas;
        IsHitTestVisible = false;
        _layers = parts.Select(part => new Layer(part, parts.Length > 1)).OrderBy(layer => layer.Depth).ToArray();
    }

    public static string NameOf(Part part) => part.Name ?? $"{Patterns[part.Shape].Name} · {part.Id}";

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.DrawRectangle(Swatch, null, new Rect(Bounds.Size), 8, 8);
        if (_layers.Length == 0) context.DrawGeometry(Muted, EdgePen, Form);
        foreach (var layer in _layers)
        {
            using var transform = context.PushTransform(layer.Transform);
            context.DrawGeometry(layer.Dye, EdgePen, layer.Pattern.Cut);
            context.DrawGeometry(null, Trim, layer.Pattern.Seam);
            if (layer.Pleats == 0) continue;
            bool dress = layer.Shape == "dress", shortSkirt = layer.Shape == "shortSkirt";
            for (int i = 1; i < layer.Pleats; i++)
            {
                double dx = i * 2d / layer.Pleats - 1;
                context.DrawLine(Stitch, new Point(24 + dx * (dress ? 5 : 9), dress ? 21 : shortSkirt ? 16 : 11),
                    new Point(24 + dx * 17, shortSkirt ? 31 : 39));
            }
        }
    }

    private sealed class Pattern(string name, string cut, string seam)
    {
        public string Name { get; } = name;
        public Geometry Cut { get; } = StreamGeometry.Parse(cut);
        public Geometry Seam { get; } = StreamGeometry.Parse(seam);
    }

    private sealed class Layer
    {
        public string Shape { get; }
        public Pattern Pattern { get; }
        public int Pleats { get; }
        public IBrush Dye { get; }
        public Matrix Transform { get; }
        public int Depth { get; }

        public Layer(Part part, bool combined)
        {
            Shape = part.Shape;
            Pattern = Patterns[Shape];
            Dye = Brush.Parse(part.Color);
            Pleats = Shape is "pleatedSkirt" or "shortSkirt" or "dress" ? Math.Clamp(part.Pleats ?? 6, 4, 12) : 0;
            bool right = part.Slots[0].EndsWith(".R", StringComparison.Ordinal);
            var (x, y, w, h, depth) = combined ? Placement(Shape) : (0, 0, 48, 48, 0);
            Depth = depth;
            double fullness = Shape == "sleeve" ? .35 + (part.Width ?? .5) * .9 : 1;
            double sx = (right ? -1 : 1) * w / Canvas * fullness;
            Transform = Matrix.CreateScale(sx, h / Canvas) *
                Matrix.CreateTranslation((right ? Canvas - x : x) + (right ? -w : w) / 2d - sx * Canvas / 2, y);
        }

        // 套装按人体区域分层，角色左侧在正视图的右方。
        private static (int X, int Y, int W, int H, int Depth) Placement(string shape) => shape switch
        {
            "buns" or "longHair" => (15, 0, 18, 15, 0),
            "camellia" or "jadePin" => (27, 0, 10, 10, 4),
            "earring" => (30, 5, 9, 10, 4),
            "cape" => (5, 8, 38, 21, 2),
            "sleeve" => (29, 10, 17, 20, 1),
            "bodice" => (11, 9, 26, 15, 1),
            "pendant" => (17, 10, 14, 11, 4),
            "dress" => (7, 8, 34, 35, 1),
            "pleatedSkirt" or "trousers" or "shortSkirt" => (9, 19, 30, 24, 1),
            "belt" => (12, 16, 24, 10, 3),
            "bangle" => (32, 23, 11, 8, 4),
            "fan" => (29, 24, 18, 18, 5),
            "sock" or "stocking" => (24, 33, 10, 14, 0),
            "boot" or "slipper" => (23, 37, 14, 11, 3),
            _ => throw new InvalidDataException(shape)
        };
    }
}

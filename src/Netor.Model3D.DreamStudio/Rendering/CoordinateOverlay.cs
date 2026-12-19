using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Model3D.DreamStudio.Model;
using Vector = Avalonia.Vector;

namespace Netor.Model3D.DreamStudio.Rendering;

// 镜头变化时才重投影，文字保持逻辑像素大小。角标不受人体遮挡或近景裁剪。
internal sealed class CoordinateOverlay : Control
{
    private static readonly IBrush ScaleInk = Brush.Parse("#CEDAE4");
    private static readonly Pen Rule = new(ScaleInk, 1.5);
    private static readonly IBrush Plate = Brush.Parse("#D0000000");
    private readonly WorkbenchCamera _camera;
    private readonly Axis[] _axes =
    [
        new(Vector3.UnitX, "X", CoordinateGrid.XColor),
        new(Vector3.UnitY, "Y", CoordinateGrid.YColor),
        new(Vector3.UnitZ, "Z", CoordinateGrid.ZColor)
    ];
    private readonly FormattedText _zero = Caption("0", ScaleInk);
    private readonly FormattedText _scale = Caption($"{CharacterRig.CentimetersPerUnit:0} cm", ScaleInk);

    public CoordinateOverlay(WorkbenchCamera camera)
    {
        _camera = camera;
        IsHitTestVisible = false;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "坐标轴与地面比例尺");
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        var center = new Point(62, 92);
        foreach (var axis in _axes)
        {
            var view = Vector3.TransformNormal(axis.Direction, _camera.ViewMatrix);
            var direction = new Vector(view.X, -view.Y);
            var tip = center + direction * 32;
            context.DrawLine(axis.Pen, center, tip);
            context.DrawEllipse(axis.Pen.Brush, null, tip, 3, 3);
            // 沿视线的轴缩成点时，字母仍与原点分离。
            var offset = direction.Length < .02 ? new Vector(1, 0) : direction / direction.Length;
            Mark(context, axis.Label, tip + offset * 13);
        }
        context.DrawEllipse(ScaleInk, null, center, 3, 3);
        var ndc = _camera.Project(Vector3.Zero);
        var origin = new Point((ndc.X + 1) * Bounds.Width / 2, (1 - ndc.Y) * Bounds.Height / 2);
        context.DrawEllipse(Plate, Rule, origin, 4, 4);
        Mark(context, _zero, origin + new Vector(-12, 10));

        // z=0 原点处与画面水平平行的一段地面长度；读数不使用角色的 height 倍率。
        var right = Vector3.Transform(Vector3.UnitX, _camera.WorldRotation);
        double unit = (_camera.Project(right).X - ndc.X) * Bounds.Width / 2;
        double y = Bounds.Height - 22;
        context.DrawLine(Rule, new(20, y), new(20 + unit, y));
        for (int i = 0; i <= 4; i++)
        {
            double x = 20 + i * unit / 4;
            context.DrawLine(Rule, new(x, y), new(x, y - (i % 4 == 0 ? 8 : 4)));
        }
        context.DrawText(_scale, new(20, y - 28));
    }

    private static void Mark(DrawingContext context, FormattedText text, Point at)
    {
        var p = new Point(at.X - text.Width / 2, at.Y - text.Height / 2);
        context.DrawRectangle(Plate, null, new Rect(p.X - 3, p.Y, text.Width + 6, text.Height), 4, 4);
        context.DrawText(text, p);
    }

    private static FormattedText Caption(string text, IBrush brush) => new(text, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 13, brush);

    private sealed class Axis(Vector3 direction, string label, uint rgb)
    {
        public Vector3 Direction { get; } = direction;
        public Pen Pen { get; } = new(new SolidColorBrush(Color.FromUInt32(0xFF000000 | rgb)), 2);
        public FormattedText Label { get; } = Caption(label, new SolidColorBrush(Color.FromUInt32(0xFF000000 | rgb)));
    }
}

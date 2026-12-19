using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private const double HeightCm = CharacterRig.BaseHeight * CharacterRig.CentimetersPerUnit;
    private const string TotalLeg = "legLength";
    private static readonly BodySpec Thigh = BodyCatalog.All.Single(s => s.Key == "thighLength");
    private static readonly BodySpec Calf = BodyCatalog.All.Single(s => s.Key == "calfLength");

    // 只记住展开项。页面重建时旧控件、拖动基准和回填回调都不能带到新角色。
    private BodyGroup? _activeGroup = BodyGroup.Form;
    private ShapeSection? _shape;

    internal static FocusTarget? FocusOnEnter(BodyGroup? previous, BodyGroup current, bool userInitiated)
    {
        if (!userInitiated || previous == current) return null;
        return current switch
        {
            BodyGroup.Form => FocusTarget.FullBody,
            BodyGroup.Trunk => FocusTarget.Waist,
            BodyGroup.Arms => FocusTarget.Arms,
            BodyGroup.Legs => FocusTarget.Knees,
            BodyGroup.Contour or BodyGroup.JawEar or BodyGroup.Skin => FocusTarget.Face,
            BodyGroup.Eyes or BodyGroup.Brows or BodyGroup.BrowColor or BodyGroup.IrisColor => FocusTarget.Eyes,
            BodyGroup.Nose => FocusTarget.Nose,
            BodyGroup.Lips or BodyGroup.LipColor => FocusTarget.Mouth,
            _ => null
        };
    }

    private void AddGroup(BodyGroup group)
    {
        var section = new ShapeSection(group);
        var reset = Tool($"复原{GroupName(group)}组参数", Arc.ArcIcons.RotateCcw, () => ResetGroup(group));
        var block = Stack(Columns("*,Auto", section.Toggle, reset), section.Rows);
        block.Spacing = 4;
        section.SetExpanded(false);
        if (_activeGroup == group) ExpandGroup(section);
        section.Toggle.Click += (_, _) => ToggleGroup(section);
        block.DetachedFromVisualTree += (_, _) =>
        {
            if (_shape != section) return;
            _shape = null;
            _editor.EndGesture();
        };
        Add(block);
    }

    private void ToggleGroup(ShapeSection section)
    {
        EndShapeGesture();
        var previous = _activeGroup;
        _shape?.SetExpanded(false);
        _shape = null;
        _activeGroup = previous == section.Group ? null : section.Group;
        if (_activeGroup is null) return;

        // 页面重建也会调用 ExpandGroup，只有组头的鼠标或键盘激活才切镜。
        ExpandGroup(section);
        if (FocusOnEnter(previous, section.Group, userInitiated: true) is { } target)
            _scene.Focus(target);
    }

    private void ExpandGroup(ShapeSection section)
    {
        _shape = section;
        section.SetExpanded(true);
        foreach (var spec in BodyCatalog.All)
        {
            if (spec.Group != section.Group) continue;
            if (spec.Key == Thigh.Key) SizeRow(spec with { Key = TotalLeg });
            SizeRow(spec);
        }
        section.Fill();
    }

    private static double ReadSize(Character actor, BodySpec spec) => spec.Key == TotalLeg
        ? (ReadSize(actor, Thigh) + ReadSize(actor, Calf)) / 2
        : actor.Body?.GetValueOrDefault(spec.Key, spec.Default) ?? spec.Default;

    private static (double Min, double Max) LegLimits(Character actor)
    {
        double a = ReadSize(actor, Thigh), b = ReadSize(actor, Calf);
        double mean = (a + b) / 2;
        return (mean * Math.Max(Thigh.Min / a, Calf.Min / b), mean * Math.Min(Thigh.Max / a, Calf.Max / b));
    }

    private void SizeRow(BodySpec spec)
    {
        var section = _shape ?? throw new InvalidOperationException();
        string name = SizeName(spec.Key);
        bool height = spec.Key == "height";
        double unit = height ? HeightCm : 1;
        double Read() => ReadSize(Actor, spec) * unit;
        string Format(double value) => height ? $"{value:0.0#} cm" : $"{value:0.00###}";
        var slider = Range(name, spec.Min * unit, spec.Max * unit, Read(), spec.Step * unit, value =>
        {
            if (section != _shape || section.Filling || !double.IsFinite(value)) return;
            ResizeBody(section, spec, Math.Round(value, 2) / unit);
        });
        slider.ValueFormatter = value => spec.Key == TotalLeg
            ? Format(Math.Clamp(value, section.LegMin, section.LegMax))
            : Format(height && value > spec.Min * unit ? Math.Round(value, 1) : value);
        slider.ValueCommitted += (_, _) => Finish();
        slider.LostFocus += (_, _) => Finish();
        void Finish()
        {
            if (section == _shape && !section.Filling) EndShapeGesture();
        }

        section.Refill += editing =>
        {
            double value = Read();
            if (editing != spec.Key)
            {
                if (spec.Key == TotalLeg) SetLegRange(section, slider, value);
                else slider.Value = value;
            }
            ToolTip.SetTip(slider, $"{name}：{Format(value)}");
        };
        var row = Columns("80,*", Label(name, 13, true), slider);
        row.Height = 32;
        section.Rows.Children.Add(row);
    }

    private void SetLegRange(ShapeSection section, Arc.Slider slider, double value)
    {
        (section.LegMin, section.LegMax) = LegLimits(Actor);
        slider.IsEnabled = section.LegMax > section.LegMin;
        if (!slider.IsEnabled)
        {
            slider.Minimum = Thigh.Min;
            slider.Maximum = Thigh.Max;
            slider.Value = value;
            return;
        }

        // Arc 从 Minimum 起步进，首尾各留一个整刻度映射到实际边界，使非整步端点也能拖到。
        double step = Thigh.Step;
        slider.Minimum = Math.Floor(Math.Round(section.LegMin / step, 10)) * step;
        slider.Maximum = Math.Ceiling(Math.Round(section.LegMax / step, 10)) * step;
        slider.Value = value <= section.LegMin ? slider.Minimum : value >= section.LegMax ? slider.Maximum : value;
    }

    private void ResizeBody(ShapeSection section, BodySpec spec, double value)
    {
        Character next;
        if (spec.Key == TotalLeg)
        {
            if (section.LegMax <= section.LegMin) return;
            // 每帧都用手势起点的两段比例，避免 Resize 的五位小数舍入在拖动中累积。
            var start = section.LegStart ??= Actor;
            value = Math.Clamp(value, section.LegMin, section.LegMax);
            next = value.Equals(ReadSize(start, spec)) ? start : start.Resize(TotalLeg, value);
            if (ReadSize(next, Thigh).Equals(ReadSize(Actor, Thigh)) &&
                ReadSize(next, Calf).Equals(ReadSize(Actor, Calf))) return;
        }
        else
        {
            value = Math.Clamp(value, spec.Min, spec.Max);
            if (value.Equals(ReadSize(Actor, spec))) return;
            next = Actor.Resize(spec.Key, value);
        }
        ApplyBody(next, spec.Key);
    }

    private void EndShapeGesture()
    {
        _editor.EndGesture();
        if (_shape is not { } section) return;
        section.LegStart = null;
        section.Fill();
    }

    private void ResetGroup(BodyGroup group)
    {
        EndShapeGesture();
        var next = BodyCatalog.Reset(Actor, group);
        if (!ReferenceEquals(next, Actor)) ApplyBody(next, null);
    }

    private void ApplyBody(Character next, string? gesture)
    {
        // 试穿只覆盖预览的 Wear；确认或取消都沿用最新体型。Change 会清除试穿。
        var preview = _trial is null ? null : next with { Wear = _trial.Wear };
        try
        {
            if (gesture == TotalLeg)
            {
                CheckSegment(next, Thigh);
                CheckSegment(next, Calf);
            }
            _scene.Show(preview ?? next, Pack.Parts, Player);
            _editor.EditActor(next, gesture);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException)
        {
            _shape?.Fill();
            Notice($"{Actor.Name} 调整失败，已保留原参数：{ex.Message}", true);
            return;
        }
        _trial = preview;
        Notice();
        Refresh(false);
        _shape?.Fill(gesture);
    }

    private static void CheckSegment(Character actor, BodySpec spec)
    {
        double value = ReadSize(actor, spec);
        PackageRules.Require(double.IsFinite(value) && value >= spec.Min && value <= spec.Max,
            $"{SizeName(spec.Key)} 范围为 {spec.Min} 至 {spec.Max}");
    }

    private sealed class ShapeSection(BodyGroup group)
    {
        public BodyGroup Group { get; } = group;
        public Arc.Button Toggle { get; } = ActionButton(GroupName(group), null);
        public StackPanel Rows { get; } = new() { Spacing = 4 };
        public bool Filling { get; private set; }
        public event Action<string?>? Refill;
        public Character? LegStart;
        public double LegMin, LegMax;

        public void Fill(string? editing = null)
        {
            if (Filling) return;
            Filling = true;
            try { Refill?.Invoke(editing); }
            finally { Filling = false; }
        }

        public void SetExpanded(bool open)
        {
            Rows.IsVisible = open;
            if (!open)
            {
                Refill = null;
                Rows.Children.Clear();
            }
            string title = GroupName(Group);
            var glyph = new Arc.ArcGlyph
            {
                Data = open ? Arc.ArcIcons.ChevronDown : Arc.ArcIcons.ChevronRight,
                Size = 16, StrokeThickness = 1.75, VerticalAlignment = VerticalAlignment.Center
            };
            var text = Label(title, 14, true);
            text.Foreground = open ? Teal : Ink;
            Toggle.Variant = Arc.ButtonVariant.Text;
            Toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
            Toggle.Content = Columns("16,Auto", glyph, text);
            AutomationProperties.SetName(Toggle, (open ? "收起" : "展开") + title);
        }
    }
}

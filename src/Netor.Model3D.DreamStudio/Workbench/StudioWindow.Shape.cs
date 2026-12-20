using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using System.Diagnostics;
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
    private DispatcherTimer? _shapePreviewTimer;
    private (ShapeSection Section, BodySpec Spec, double Value)? _pendingShape;
    private long _lastShapePreviewFrame;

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

    private bool CanEditModel => !IsReference || (CanShapeMesh && _tab is 0 or 1 && _panelOpen);

    private bool GroupEnabled(BodyGroup group) => !IsReference || (IsShapeMesh &&
        BodyCatalog.All.Any(spec => spec.Group == group && ReferenceMeshShape.Supports(spec.Key)));

    private void AddGroup(BodyGroup group)
    {
        // 折叠卡片：Arc.AccordionItem 负责卡片外观与展开动效，标题右侧保留“复原本组参数”图标。
        var section = new ShapeSection(group);
        var reset = FlatTool($"复原{GroupName(group)}组参数", Arc.ArcIcons.RotateCcw, () => ResetGroup(group));
        // 用 Grid 承载，使内部行横向占满卡片宽度（StackPanel 不会拉伸子元素）。
        var body = new Grid { Margin = new Thickness(12, 4, 12, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
        body.Children.Add(section.Rows);
        section.Card = new Arc.AccordionItem { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (!GroupEnabled(group))
        {
            section.Title.Text += "（未绑定）";
            section.Card.IsEnabled = reset.IsEnabled = false;
        }
        var header = Columns("*,Auto", section.Title, reset);
        header.Margin = new Thickness(12, 0, 4, 0);
        section.Card.Header = header;
        section.Card.Content = body;
        section.Card.IsExpanded = _activeGroup == group;
        body.DetachedFromVisualTree += (_, _) =>
        {
            if (_shape != section) return;
            _shape = null;
            if (IsShapeMesh) CancelBodyPreview();
            Editor.EndGesture();
        };
        section.Card.ExpandedChanged += (_, _) =>
        {
            bool expanded = section.Card.IsExpanded;
            if (_syncing || expanded == (_activeGroup == group)) return;
            ToggleGroup(section);
        };
        if (_activeGroup == group) ExpandGroup(section);
        else section.SetExpanded(false);
        Add(section.Card);
    }

    // _syncing 防止 SetExpanded 写回 IsExpanded 时再次触发 ExpandedChanged。
    private bool _syncing;

    private void ToggleGroup(ShapeSection section)
    {
        if (_syncing || !CanEditModel || !GroupEnabled(section.Group)) return;
        EndShapeGesture();
        var previous = _activeGroup;
        bool opening = previous != section.Group;
        _syncing = true;
        try
        {
            _shape?.SetExpanded(false);
        }
        finally { _syncing = false; }
        _shape = null;
        _activeGroup = opening ? section.Group : null;
        if (!opening) return;

        // 页面重建也会调用 ExpandGroup，只有用户主动展开才切镜。
        ExpandGroup(section);
        if (!IsReference && FocusOnEnter(previous, section.Group, userInitiated: true) is { } target)
            _scene.Focus(target);
    }

    private void ExpandGroup(ShapeSection section)
    {
        _shape = section;
        section.SetExpanded(true);
        var specs = BodyCatalog.All;
        if (IsShapeMesh)
            specs = specs.OrderByDescending(spec => ReferenceMeshShape.Supports(spec.Key)).ToArray();
        else if (section.Group == BodyGroup.Trunk)
        {
            specs = specs
                .OrderBy(spec => spec.Key == "bustSize" ? 0 : 1)
                .ToArray();
        }

        foreach (var spec in specs)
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

    private double SliderWidth() => Math.Max(120, _panelWidth - 56 - 36);

    private void FitSliders()
    {
        if (_shape is null) return;
        double width = SliderWidth();
        foreach (var child in _shape.Rows.Children)
            if (child is Arc.Slider slider) slider.Width = width;
    }

    private void SizeRow(BodySpec spec)
    {
        var section = _shape ?? throw new InvalidOperationException();
        string name = SizeName(spec.Key);
        bool bound = !IsReference || (IsShapeMesh && (spec.Key == TotalLeg || ReferenceMeshShape.Supports(spec.Key)));
        if (!bound) name += "（未绑定）";
        bool height = spec.Key == "height";
        double unit = height ? HeightCm : 1;
        double Read() => ReadSize(Actor, spec) * unit;
        string Format(double value) => height ? $"{value:0.0#} cm" : $"{value:0.00###}";
        var slider = Range(name, spec.Min * unit, spec.Max * unit, Read(), spec.Step * unit, value =>
        {
            if (!bound || !CanEditModel || section != _shape || section.Filling || _modal || !double.IsFinite(value)) return;
            QueueBodyPreview(section, spec, Math.Round(value, 2) / unit);
        });
        slider.IsEnabled = bound;
        slider.ValueFormatter = value => spec.Key == TotalLeg
            ? Format(Math.Clamp(value, section.LegMin, section.LegMax))
            : Format(height && value > spec.Min * unit ? Math.Round(value, 1) : value);
        slider.ValueCommitted += (_, _) => Finish();
        slider.LostFocus += (_, _) => Finish();
        void Finish()
        {
            if (!bound || !CanEditModel || section != _shape || section.Filling) return;
            if (IsShapeMesh && !_referenceGesture.Owns(spec.Key)) return;
            EndShapeGesture(flush: true);
        }

        var caption = Plain(name);
        section.Refill += editing =>
        {
            double value = Read();
            if (editing != spec.Key)
            {
                if (bound && spec.Key == TotalLeg) SetLegRange(section, slider, value);
                else slider.Value = value;
            }
            if (IsShapeMesh && bound) caption.Text = $"{name}    {Format(value)}";
            ToolTip.SetTip(slider, $"{name}：{Format(value)}");
        };
        // 内容区宽度 = 面板宽 - 左侧栏目列 - 卡片内边距。直接指定，避免折叠卡片按内容收缩。
        slider.Classes.Add("shape-slider");
        slider.Width = SliderWidth();
        section.Rows.Children.Add(caption);
        section.Rows.Children.Add(slider);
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

    private void QueueBodyPreview(ShapeSection section, BodySpec spec, double value)
    {
        if (IsShapeMesh) _referenceGesture.Begin(spec.Key, CommitPreviousShape);
        _pendingShape = (section, spec, value);
        _shapePreviewTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
        {
            _shapePreviewTimer?.Stop();
            var pending = _pendingShape;
            _pendingShape = null;
            if (pending is not { } item || item.Section != _shape || item.Section.Filling) return;
            long frame = Stopwatch.GetTimestamp() / Math.Max(1, Stopwatch.Frequency / 60);
            if (frame <= _lastShapePreviewFrame)
            {
                _pendingShape = item;
                _shapePreviewTimer?.Start();
                return;
            }
            _lastShapePreviewFrame = frame;
            ResizeBody(item.Section, item.Spec, item.Value);
            if (_pendingShape is not null) _shapePreviewTimer?.Start();
        });
        if (!_shapePreviewTimer.IsEnabled) _shapePreviewTimer.Start();
    }

    private void CancelBodyPreview()
    {
        _shapePreviewTimer?.Stop();
        _pendingShape = null;
        _referenceGesture.Clear();
    }

    private void FlushBodyPreview()
    {
        var pending = _pendingShape;
        _shapePreviewTimer?.Stop();
        _pendingShape = null;
        if (pending is { } item && item.Section == _shape && !item.Section.Filling)
            ResizeBody(item.Section, item.Spec, item.Value);
    }

    private void ResizeBody(ShapeSection section, BodySpec spec, double value)
    {
        if (!CanEditModel || (IsShapeMesh && spec.Key != TotalLeg && !ReferenceMeshShape.Supports(spec.Key))) return;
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

    private void EndShapeGesture(bool flush = false)
    {
        if (IsReference && (!IsShapeMesh || _closing)) return;
        // 参考模型在折叠、切组、切页、重读和移动历史前也要提交最后一帧。
        if (IsShapeMesh || flush) FlushBodyPreview();
        _referenceGesture.Clear();
        Editor.EndGesture();
        if (_shape is not { } section) return;
        section.LegStart = null;
        section.Fill();
    }

    private void ResetGroup(BodyGroup group)
    {
        if (!CanEditModel || !GroupEnabled(group)) return;
        EndShapeGesture(flush: true);
        var next = BodyCatalog.Reset(Actor, group);
        if (!ReferenceEquals(next, Actor)) ApplyBody(next, null);
    }

    private void ApplyBody(Character next, string? gesture)
    {
        if (IsReference)
        {
            if (CanEditModel) ApplyReferenceShape(next, gesture);
            return;
        }
        // 试穿只覆盖预览的 Wear；确认或取消都沿用最新体型。Change 会清除试穿。
        var preview = _trial is null ? null : next with { Wear = _trial.Wear };
        try
        {
            if (gesture == TotalLeg)
            {
                CheckSegment(next, Thigh);
                CheckSegment(next, Calf);
            }
            _scene.ShowShape(preview ?? next, Pack.Parts, Player, Store.CurrentBody);
            Editor.EditActor(next, gesture);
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
        public Arc.AccordionItem Card { get; set; } = null!;
        public TextBlock Title { get; } = Plain(GroupName(group));
        public StackPanel Rows { get; } = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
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
            Title.Foreground = open ? Teal : Ink;
            if (Card is { } card && card.IsExpanded != open)
            {
                // 由代码设置时通知 ToggleGroup 跳过，避免回环。
                Card.IsExpanded = open;
            }
        }
    }
}

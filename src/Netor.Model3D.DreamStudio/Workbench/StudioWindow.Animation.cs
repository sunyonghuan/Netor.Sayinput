using Avalonia.Controls;
using Avalonia.Input;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private TextBlock? _sample;
    private TKCode.Arc.Input? _weight, _targetTime;
    private string? _selected;
    private string _track = "smile";
    private Clip? Selected => Player.Current ?? Pack.Clips.FirstOrDefault(c => c.Id == _selected) ?? Pack.Clips.FirstOrDefault();
    private readonly Dictionary<string, string> _names = new()
    {
        ["wave"] = "挥袖", ["smile"] = "微笑", ["blink"] = "闭眼", ["brow"] = "抬眉", ["jaw"] = "张嘴",
        ["round"] = "圆唇", ["spread"] = "展唇", ["press"] = "压唇", ["bow"] = "行礼", ["listen"] = "倾听", ["hop"] = "小跳"
    };

    private void UpdateClock()
    {
        var clip = Player.Current;
        string label = Player.State == PlayState.Held ? "定格" : "播放";
        string text = clip == null ? (Player.Running ? "待机" : "静止") : $"{clip.Name ?? clip.Id}   ·   {label}   {Player.Milliseconds} / {clip.DurationMs} ms";
        if (_clock.Text != text) _clock.Text = text;
        _clock.IsVisible = clip is not null;
        if (_sample != null) _sample.Text = $"{_names[_track]}  {Player.Weight(_track):0.00}";
    }

    private void Play(Clip clip)
    {
        _selected = clip.Id;
        Player.Start(clip);
        Refresh();
    }

    private void Wave(bool freeze)
    {
        if (Pack.Clips.FirstOrDefault(c => c.Id == "wave") is not { } wave) { Notice("当前包不含 wave", true); return; }
        if (!freeze) { Play(wave); return; }
        _selected = wave.Id;
        Player.Seek(wave, 810);
        Refresh();
    }

    private void TogglePlay()
    {
        if (Player.Running) Player.Pause();
        else Player.Resume();
        if (Player.Reduced) Notice("已减少动态，可在动画页手动定位");
        Refresh();
    }

    private void Stop()
    {
        Player.Stop();
        Refresh();
    }

    private void Seek(Clip clip, double position)
    {
        Player.Seek(clip, position);
        _scene.Update(Player);
        if (_weight != null) _weight.Text = Player.Weight(_track).ToString("0.00");
        if (_targetTime != null) _targetTime.Text = Player.Milliseconds.ToString();
        UpdateClock();
    }

    private void AnimationPage()
    {
        if (Pack.Clips.Length == 0) { Add(Label("没有动作")); return; }
        foreach (var clip in Pack.Clips) Add(ClipRow(clip));
    }

    private Control ClipRow(Clip clip)
    {
        bool playing = Player.Current?.Id == clip.Id && Player.Running;
        var name = Plain(clip.Name ?? clip.Id);
        var detail = Label($"{clip.DurationMs} ms", 12);
        name.MaxLines = detail.MaxLines = 1;
        name.TextTrimming = detail.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var text = Stack(name, detail);
        text.Spacing = 2;
        text.Margin = new Avalonia.Thickness(10, 6);
        text.IsHitTestVisible = false;
        var row = new Avalonia.Controls.Border
        {
            Background = playing ? StudioPalette.Selected : Avalonia.Media.Brushes.Transparent,
            BorderBrush = playing ? StudioPalette.Teal : StudioPalette.Highlight,
            BorderThickness = new Avalonia.Thickness(1),
            CornerRadius = new Avalonia.CornerRadius(0),
            Margin = new Avalonia.Thickness(0, 0, 0, 6),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Child = text
        };
        row.PointerEntered += (_, _) =>
        {
            if (!playing) row.Background = StudioPalette.Highlight;
        };
        row.PointerExited += (_, _) => row.Background = playing ? StudioPalette.Selected : Avalonia.Media.Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            Play(clip);
            e.Handled = true;
        };
        Avalonia.Automation.AutomationProperties.SetName(row, clip.Name ?? clip.Id);
        return row;
    }

    private void Step(Clip clip, bool next)
    {
        var keys = clip.Tracks.SelectMany(t => t.Keys).Select(k => k[0]);
        double from = Player.Current == null ? 0 : Player.Milliseconds;
        Seek(clip, next ? keys.Where(k => k > from).DefaultIfEmpty(clip.DurationMs).Min() : keys.Where(k => k < from).DefaultIfEmpty().Max());
    }
}

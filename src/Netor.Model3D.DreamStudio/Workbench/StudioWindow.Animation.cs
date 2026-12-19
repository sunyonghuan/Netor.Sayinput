using Avalonia.Controls;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private TKCode.Arc.Slider? _timeline;
    private TextBlock? _sample;
    private TKCode.Arc.Input? _weight, _targetTime;
    private bool _synchronizing;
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
        if (_timeline == null) return;
        _synchronizing = true;
        _timeline.Value = clip == null ? 0 : Player.Milliseconds;
        _synchronizing = false;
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
        Add(Label("动作库", 14, true));
        if (Selected is not { } clip) { Add(Label("当前包没有动作片段。重载含动作的工作包。")); return; }
        Add(Choices("动作库", Pack.Clips.Select(c => c.Name ?? c.Id).ToArray(),
            Array.IndexOf(Pack.Clips, clip), i => Play(Pack.Clips[i])));
        _timeline = Range("时间轴", 0, clip.DurationMs, Player.Current == null ? 0 : Player.Milliseconds, 1, value =>
        {
            if (!_synchronizing) Seek(clip, value);
        });
        var loop = new TKCode.Arc.Checkbox { Content = "循环", IsChecked = Player.Loop, IsEnabled = !Player.Reduced };
        loop.IsCheckedChanged += (_, _) => Player.Loop = loop.IsChecked == true;
        var reduce = new TKCode.Arc.Checkbox { Content = "减少动态", IsChecked = Player.Reduced };
        reduce.IsCheckedChanged += (_, _) => { Player.Reduce(reduce.IsChecked == true); Refresh(); };
        Add(Row(ActionButton("播放", () => Play(clip)), ActionButton("暂停", () => { Player.Pause(); Refresh(); }),
            ActionButton("继续", () => { Player.Resume(); Refresh(); }), ActionButton("停止", Stop)), _timeline,
            Row(ActionButton("上一关键点", () => Step(clip, false)), ActionButton("下一关键点", () => Step(clip, true))),
            Row(loop, reduce));
        double[] speeds = [.25, .5, 1, 2];
        Add(Choices("播放速度", speeds.Select(speed => $"{speed}×").ToArray(),
            Array.IndexOf(speeds, Player.Speed), i => Player.Speed = speeds[i]));
        TrackTools(clip);
    }

    private void Step(Clip clip, bool next)
    {
        var keys = clip.Tracks.SelectMany(t => t.Keys).Select(k => k[0]);
        double from = Player.Current == null ? 0 : Player.Milliseconds;
        Seek(clip, next ? keys.Where(k => k > from).DefaultIfEmpty(clip.DurationMs).Min() : keys.Where(k => k < from).DefaultIfEmpty().Max());
    }
}

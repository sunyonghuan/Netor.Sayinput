using Avalonia.Controls;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private void ExpressionPage()
    {
        Add(Label("试表情", 14, true), Label("只预览当前姿态。选中动作并定格后，可将单个表情写入该时刻。"),
            ActionButton("清除试表情", () => { Player.Preview.Clear(); Refresh(); }));
        foreach (string channel in new[] { "smile", "blink", "brow", "jaw", "round", "spread", "press" })
        {
            var label = Label($"{_names[channel]}  {Player.Weight(channel):0.00}", 14, true);
            var slider = Range(_names[channel], 0, 1, Player.Weight(channel), .01, value =>
            {
                Player.Pause();
                Player.Preview[channel] = (float)value;
                label.Text = $"{_names[channel]}  {value:0.00}";
                _scene.Update(Player);
                UpdateClock();
            });
            Add(Row(label, ActionButton("写入关键帧", () => WriteKey(channel, slider.Value))), slider);
        }
    }

    private void WriteKey(string channel, double value)
    {
        if (Player.Current is not { } clip || Player.State != PlayState.Held)
        {
            Notice("请先在动画页选择动作并暂停", true);
            return;
        }
        Change(() =>
        {
            _editor.EditClip(ClipSampler.SetKey(clip, channel, Player.Milliseconds, Math.Round(value, 4)));
            Player.Preview.Remove(channel);
        });
    }

    private void TrackTools(Clip clip)
    {
        if (!clip.Tracks.Any(t => t.Channel == _track)) _track = clip.Tracks[0].Channel;
        var track = clip.Tracks.Single(t => t.Channel == _track);
        var list = Choices("动画轨道", clip.Tracks.Select(t => _names[t.Channel]).ToArray(),
            Array.IndexOf(clip.Tracks, track), i => { _track = clip.Tracks[i].Channel; DrawPage(); });
        var points = new WrapPanel();
        foreach (var k in track.Keys.Take(100))
            points.Children.Add(ActionButton($"{k[0]} ms", () => { Seek(clip, k[0]); }));
        _sample = Label("", 14, true);
        var weight = _weight = Field("权重 0 至 1", Player.Weight(_track).ToString("0.00"));
        var time = _targetTime = Field("目标毫秒", (Player.Current == null ? 0 : Player.Milliseconds).ToString());
        var length = Field("时长", clip.DurationMs.ToString());
        var id = Field("片段副本 ID", clip.Id + "-copy");
        Add(Label("关键帧  ·  先暂停再编辑", 14, true), list, points, _sample,
            Row(weight, ActionButton("写入权重", () =>
            {
                if (double.TryParse(weight.Text, out double value)) WriteKey(_track, value);
                else Notice("权重范围 0 至 1", true);
            })), Row(time, ActionButton("移动到", () => Change(() => Move(clip, int.Parse(time.Text ?? "")))),
                ActionButton("删除当前", () => Change(() => Move(clip, null)))),
            Row(length, ActionButton("修改时长", () => Change(() => _editor.EditClip(ClipSampler.Resize(clip, int.Parse(length.Text ?? "")))))),
            Row(id, ActionButton("复制片段", () => Change(() =>
            {
                var copy = clip with { Id = id.Text?.Trim() ?? "", Name = null };
                _editor.Edit(Pack with { Clips = [.. Pack.Clips, copy] });
                Player.Seek(copy, 0);
                _selected = copy.Id;
            }))));
        UpdateClock();
    }

    private void Move(Clip clip, int? target)
    {
        if (Player.Current != clip || Player.Running) throw new InvalidDataException("请先定格到中间关键点");
        var changed = ClipSampler.MoveKey(clip, _track, Player.Milliseconds, target);
        _editor.EditClip(changed);
        if (target != null) Player.Seek(changed, target.Value);
    }
}

using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Animation;

internal enum PlayState { Idle, Playing, Held }

internal sealed class Playback
{
    public PlayState State { get; private set; }
    public Clip? Current { get; private set; }
    public double Position { get; private set; }
    public int Milliseconds => (int)Math.Round(Position);
    public double Speed { get; set; } = 1;
    public bool Loop { get; set; }
    public bool Reduced { get; private set; }
    public bool Running => !Reduced && State != PlayState.Held;
    public Dictionary<string, float> Preview { get; } = [];
    private Dictionary<string, float>? _from;
    private const float BlendMs = 160;

    public void Start(Clip clip)
    {
        _from = Running && Current != null ? PackageRules.Channels.ToDictionary(c => c, Weight) : null;
        Current = clip;
        Position = 0;
        Preview.Clear();
        State = Reduced ? PlayState.Held : PlayState.Playing;
    }

    public void Stop()
    {
        State = PlayState.Idle;
        Position = 0;
        Current = null;
        Preview.Clear();
        _from = null;
    }

    public void Reduce(bool value)
    {
        Reduced = value;
        if (!value) return;
        Loop = false;
        Pause();
        _from = null;
    }

    public void Pause() => State = PlayState.Held;

    public void Resume()
    {
        if (Reduced) return;
        if (Current != null && Position >= Current.DurationMs) Position = 0;
        State = Current == null ? PlayState.Idle : PlayState.Playing;
    }

    public void Seek(Clip clip, double ms)
    {
        if (Current?.Id != clip.Id) Preview.Clear();
        Current = clip;
        Position = Math.Clamp(Math.Round(ms), 0, clip.DurationMs);
        State = PlayState.Held;
        _from = null;
    }

    public void Rebind(Clip[] clips)
    {
        if (Current == null) return;
        var clip = Array.Find(clips, item => item.Id == Current.Id);
        if (clip == null) Stop();
        else if (!ReferenceEquals(clip, Current))
        {
            Current = clip;
            Position = Math.Min(Position, clip.DurationMs);
            _from = null;
        }
    }

    public void Tick(double elapsedMs)
    {
        if (!Running || elapsedMs <= 0) return;
        Position += elapsedMs * Speed;
        if (Position >= BlendMs) _from = null;
        if (Current == null || Position < Current.DurationMs) return;
        if (Loop) Position %= Current.DurationMs;
        else Stop();
    }

    public float Weight(string channel)
    {
        if (Preview.TryGetValue(channel, out float value)) return value;
        Track? track = null;
        if (Current != null)
        {
            foreach (var item in Current.Tracks)
            {
                if (item.Channel != channel) continue;
                track = item;
                break;
            }
        }
        if (track != null) value = (float)ClipSampler.Sample(track, Position);
        else if (channel == "blink" && !Reduced && Current == null)
            value = Math.Max(0, 1 - Math.Abs((float)(Position % 3700) - 3250) / 100);
        return _from == null ? value : float.Lerp(_from[channel], value, (float)Position / BlendMs);
    }

    public float Breath => Reduced || Current != null ? 0 : MathF.Sin((float)Position * .002f);
}

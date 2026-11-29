namespace Netor.Sayinput.Domain.Logic;

/// <summary>组合键：全部按下才开始，松开任一已按下的成员则结束。</summary>
public sealed class ChordTracker
{
    private readonly HashSet<string> _required = new(StringComparer.Ordinal);
    private readonly HashSet<string> _held = new(StringComparer.Ordinal);
    private bool _active;
    private DateTimeOffset _pressedAt;

    public ChordTracker(IReadOnlyList<string>? keys) => Replace(keys, DateTimeOffset.UtcNow);

    public bool IsActive => _active;

    public int Count => _required.Count;

    public bool ContainsLeftWindows => _required.Contains(KeyName.LeftWindows);

    public bool ContainsRightWindows => _required.Contains(KeyName.RightWindows);
    public DateTimeOffset PressedAt => _pressedAt;

    public string[] CopyRequired()
    {
        var keys = new string[_required.Count];
        _required.CopyTo(keys);
        return keys;
    }

    /// <summary>取消占用但保留已按下的键，避免键重复把录音又打开。</summary>
    public double? CancelHold(DateTimeOffset now)
    {
        if (!_active)
        {
            return null;
        }

        _active = false;
        return Math.Max(0, (now - _pressedAt).TotalSeconds);
    }

    public ChordDecision Observe(string? key, bool isDown, DateTimeOffset at)
    {
        var name = KeyName.Canonical(key);
        if (name.Length == 0 || !_required.Contains(name))
        {
            return ChordDecision.None;
        }

        if (isDown)
        {
            if (!_held.Add(name))
            {
                return ChordDecision.None;
            }

            if (!_active && _held.Count == _required.Count)
            {
                _active = true;
                _pressedAt = at;
                return ChordDecision.Press();
            }

            return ChordDecision.None;
        }

        if (!_held.Remove(name) || !_active)
        {
            return ChordDecision.None;
        }

        _active = false;
        var seconds = Math.Max(0, (at - _pressedAt).TotalSeconds);
        return ChordDecision.Release(seconds);
    }

    /// <summary>换成新组合。若原先正处于按下，返回已按住的秒数。</summary>
    public double? Replace(IReadOnlyList<string>? keys, DateTimeOffset now)
    {
        double? held = null;
        if (_active)
        {
            held = Math.Max(0, (now - _pressedAt).TotalSeconds);
            _active = false;
        }

        _required.Clear();
        _held.Clear();
        if (keys is null)
        {
            return held;
        }

        foreach (var key in keys)
        {
            var name = KeyName.Canonical(key);
            if (name.Length > 0)
            {
                _required.Add(name);
            }
        }

        return held;
    }
}

public enum ChordSignal
{
    None = 0,
    Pressed = 1,
    Released = 2,
}

public readonly record struct ChordDecision(ChordSignal Signal, double HeldSeconds)
{
    public static ChordDecision None => default;

    public static ChordDecision Press() => new(ChordSignal.Pressed, 0);

    public static ChordDecision Release(double heldSeconds) => new(ChordSignal.Released, heldSeconds);
}

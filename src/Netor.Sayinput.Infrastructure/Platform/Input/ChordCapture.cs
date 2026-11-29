using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>设置页录组合键。按下的键按顺序记下，全部松开后交出，Esc 取消。</summary>
internal sealed class ChordCapture
{
    public static readonly string[] Keys = BuildKeys();

    private readonly List<string> _order = [];
    private readonly HashSet<string> _down = new(StringComparer.Ordinal);
    private int _armed;

    public bool IsArmed => Volatile.Read(ref _armed) == 1;

    public void Arm()
    {
        lock (_order)
        {
            _order.Clear();
            _down.Clear();
            Volatile.Write(ref _armed, 1);
        }
    }

    public bool Observe(string? key, bool isDown, out string[]? done)
    {
        done = null;
        if (!IsArmed)
        {
            return false;
        }

        var name = KeyName.Canonical(key);
        if (name.Length == 0)
        {
            return true;
        }

        lock (_order)
        {
            if (!IsArmed)
            {
                return false;
            }

            if (name == KeyName.Escape)
            {
                if (isDown)
                {
                    _order.Clear();
                    _down.Clear();
                    Volatile.Write(ref _armed, 0);
                }

                return true;
            }

            if (isDown)
            {
                if (_down.Add(name) && _order.Count < 5 && !_order.Contains(name))
                {
                    _order.Add(name);
                }

                return true;
            }

            if (!_down.Remove(name) || _down.Count > 0 || _order.Count == 0)
            {
                return true;
            }

            done = _order.ToArray();
            _order.Clear();
            Volatile.Write(ref _armed, 0);
            return true;
        }
    }

    private static string[] BuildKeys()
    {
        var keys = new List<string>
        {
            KeyName.LeftWindows, KeyName.RightWindows, KeyName.LeftAlt, KeyName.RightAlt,
            KeyName.LeftShift, KeyName.RightShift, KeyName.LeftCtrl, KeyName.RightCtrl,
            KeyName.Space, KeyName.Tab, KeyName.Enter, KeyName.Escape,
            KeyName.Up, KeyName.Down, KeyName.Left, KeyName.Right,
        };
        for (var letter = 'a'; letter <= 'z'; letter++)
        {
            keys.Add(KeyName.Letter(letter)!);
        }

        for (var digit = '0'; digit <= '9'; digit++)
        {
            keys.Add(KeyName.Letter(digit)!);
        }

        for (var function = 1; function <= 12; function++)
        {
            keys.Add(KeyName.Function(function)!);
        }

        return keys.ToArray();
    }
}

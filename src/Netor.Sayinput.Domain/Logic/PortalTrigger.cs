using System.Text;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>把配置里的组合键写成 GTK 快捷键文本，供 Wayland 门户做首选触发。</summary>
public static class PortalTrigger
{
    public static string Format(IReadOnlyList<string>? keys)
    {
        if (keys is null || keys.Count == 0)
        {
            return string.Empty;
        }

        var control = false;
        var alt = false;
        var shift = false;
        var super = false;
        string? key = null;
        foreach (var raw in keys)
        {
            switch (KeyName.Canonical(raw))
            {
                case KeyName.LeftCtrl or KeyName.RightCtrl or KeyName.Ctrl:
                    control = true;
                    break;
                case KeyName.LeftAlt or KeyName.RightAlt or KeyName.Alt:
                    alt = true;
                    break;
                case KeyName.LeftShift or KeyName.RightShift or KeyName.Shift:
                    shift = true;
                    break;
                case KeyName.LeftWindows or KeyName.RightWindows:
                    super = true;
                    break;
                case KeyName.Space:
                    key ??= "space";
                    break;
                case KeyName.Enter:
                    key ??= "Return";
                    break;
                case KeyName.Escape:
                    key ??= "Escape";
                    break;
                case KeyName.Tab:
                    key ??= "Tab";
                    break;
                case KeyName.Backspace:
                    key ??= "BackSpace";
                    break;
                case KeyName.Up:
                    key ??= "Up";
                    break;
                case KeyName.Down:
                    key ??= "Down";
                    break;
                case KeyName.Left:
                    key ??= "Left";
                    break;
                case KeyName.Right:
                    key ??= "Right";
                    break;
                default:
                    var name = KeyName.Canonical(raw);
                    if (name.Length == 1 || (name.Length is 2 or 3 && name[0] == 'f'))
                    {
                        key ??= name.Length == 1 ? name : name.ToUpperInvariant();
                    }

                    break;
            }
        }

        var text = new StringBuilder();
        if (control)
        {
            text.Append("<Control>");
        }

        if (alt)
        {
            text.Append("<Alt>");
        }

        if (shift)
        {
            text.Append("<Shift>");
        }

        if (super)
        {
            text.Append("<Super>");
        }

        if (key is not null)
        {
            text.Append(key);
        }

        return text.ToString();
    }
}

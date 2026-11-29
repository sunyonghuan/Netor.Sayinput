using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>胶囊点头和警告抖动的触发计数。渲染按计数开始一段短动画。</summary>
public sealed class ShellMotion
{
    private AppState _previous = AppState.Bootstrapping;
    private bool _hadContent;
    private WarnMessage? _warning;

    public int NodToken { get; private set; }

    public int ShakeToken { get; private set; }

    public void Observe(AppState status, bool hasContent, bool editing, WarnMessage? warning)
    {
        if (status == AppState.Listening && _previous == AppState.Injecting)
        {
            if (MotionCues.IsFocusMiss(warning?.Text))
            {
                ShakeToken++;
            }
            else
            {
                NodToken++;
            }
        }
        else if (!ReferenceEquals(warning, _warning) && MotionCues.IsFocusMiss(warning?.Text))
        {
            ShakeToken++;
        }

        if (_hadContent && !hasContent && !editing)
        {
            NodToken++;
        }

        _previous = status;
        _hadContent = hasContent;
        _warning = warning;
    }
}

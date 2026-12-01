using Avalonia.Media;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 一条 manifest 命令对应的按钮（04 §4.2.1、05 §6.1）。
/// 声明了合法 <c>icon</c> 时渲染为 36×36 图标按钮 + 悬停说明，否则回退成文字按钮。
/// </summary>
public sealed class ProviderCommandButton
{
    public ProviderCommandButton(ProviderCommand command, AsyncRelayCommand execute)
    {
        Command = command;
        Execute = execute;
    }

    public ProviderCommand Command { get; }

    public AsyncRelayCommand Execute { get; }

    public string Label => Command.Label;

    /// <summary>悬停说明；未声明 description 时回落到命令名。</summary>
    public string Tooltip => Command.Description ?? Command.Name;

    /// <summary>manifest 声明的图标名；未声明或不在白名单内为空串。</summary>
    public string Icon => ProviderCommandIcons.IsAllowed(Command.Icon) ? Command.Icon! : string.Empty;

    /// <summary>图标几何；为 null 时界面用 <see cref="Label"/> 的普通按钮。</summary>
    public Geometry? IconGeometry => ProviderCommandGlyphs.Resolve(Command.Icon);

    /// <summary>声明了合法图标时为 true，界面画图标按钮；否则用文字按钮。</summary>
    public bool HasIcon => IconGeometry is not null;
}

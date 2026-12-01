using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>一条 manifest 命令对应的按钮（04 §4.2.1、05 §6.1）。</summary>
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

    public string Tooltip => Command.Description ?? Command.Name;
}

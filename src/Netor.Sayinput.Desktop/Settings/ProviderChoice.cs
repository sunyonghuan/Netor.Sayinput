using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>供应商下拉项。不可用项也列出，附原因与目录路径（05 §8 末段）。</summary>
public sealed class ProviderChoice
{
    public ProviderChoice(RegisteredProvider registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        Registered = registered;
    }

    public RegisteredProvider Registered { get; }

    public string Id => Registered.Descriptor.Id;

    public ProviderAvailability Availability => Registered.Availability;

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Registered.Descriptor.Name)
            ? Registered.Descriptor.Id
            : Registered.Descriptor.Name + "（" + Registered.Descriptor.Id + "）";

    /// <summary>不可用时给出原因与目录，可用时给出 id。</summary>
    public string Detail => Availability.IsAvailable
        ? Id
        : ProviderSettingsText.UnavailableDetail(Availability.Reason, Registered.Descriptor.DirectoryPath);

    public override string ToString() => Availability.IsAvailable
        ? DisplayName
        : DisplayName + ProviderSettingsText.UnavailableSuffix;
}

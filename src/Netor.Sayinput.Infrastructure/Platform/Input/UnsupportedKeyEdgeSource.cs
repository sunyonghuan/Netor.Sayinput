using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal sealed class UnsupportedKeyEdgeSource : KeyEdgeSourceBase
{
    public UnsupportedKeyEdgeSource(HotkeyAvailability availability, string reason)
    {
        Availability = availability;
        UnavailableReason = reason;
    }

    public override void Start()
    {
    }

    public override void Dispose()
    {
    }
}

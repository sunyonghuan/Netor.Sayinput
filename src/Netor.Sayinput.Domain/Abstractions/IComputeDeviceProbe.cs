using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

public interface IComputeDeviceProbe
{
    IReadOnlyList<GpuDeviceInfo> Enumerate();
}

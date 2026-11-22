using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Models;

/// <summary>真实计算后端。不得用误导性标签（04 §6）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ComputeBackend>))]
public enum ComputeBackend
{
    /// <summary>自动探测，写回实际生效值。</summary>
    Auto = 0,

    /// <summary>CPU。</summary>
    Cpu = 1,

    /// <summary>Vulkan。</summary>
    Vulkan = 2,

    /// <summary>CUDA。</summary>
    Cuda = 3,
}

using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 探测本机可用的计算后端（06 §5.2）。只判断动态库能否加载，不校验驱动版本，也不改配置。
/// HTTP 降级使用外部 llama-server 自带后端，不能用这次探测结果改写配置标签。
/// </summary>
public static class ComputeBackendProbe
{
    /// <summary>按 CUDA、Vulkan、CPU 的顺序返回第一个能加载的后端。</summary>
    public static ComputeBackend Detect()
    {
        if (TryLoad(CudaLibrary()))
        {
            return ComputeBackend.Cuda;
        }

        if (TryLoadAny(VulkanLibraries()))
        {
            return ComputeBackend.Vulkan;
        }

        return ComputeBackend.Cpu;
    }

    private static string? CudaLibrary()
    {
        if (OperatingSystem.IsWindows())
        {
            return "nvcuda.dll";
        }

        if (OperatingSystem.IsLinux())
        {
            return "libcuda.so.1";
        }

        return null;
    }

    private static string[] VulkanLibraries()
    {
        if (OperatingSystem.IsWindows())
        {
            return ["vulkan-1.dll"];
        }

        if (OperatingSystem.IsLinux())
        {
            return ["libvulkan.so.1"];
        }

        if (OperatingSystem.IsMacOS())
        {
            return ["libvulkan.dylib", "libvulkan.1.dylib"];
        }

        return [];
    }

    private static bool TryLoadAny(string[] names)
    {
        foreach (var name in names)
        {
            if (TryLoad(name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryLoad(string? name)
    {
        if (string.IsNullOrEmpty(name) || !NativeLibrary.TryLoad(name, out var handle))
        {
            return false;
        }

        NativeLibrary.Free(handle);
        return true;
    }
}

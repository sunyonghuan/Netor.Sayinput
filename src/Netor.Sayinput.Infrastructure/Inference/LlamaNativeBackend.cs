using LLama.Abstractions;
using System.Linq;
using LLama.Native;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 在第一次真正调用 llama.cpp 之前选定后端（06 §5.2）。
/// 动态库一旦加载就不能再改，所以这里只用 DryRun 试探。
/// </summary>
internal static class LlamaNativeBackend
{
    private static readonly object Gate = new();
    private static ComputeBackend? _selected;

    public static ComputeBackend Select(ComputeBackend requested, ILogger logger)
    {
        lock (Gate)
        {
            if (_selected is { } selected)
            {
                return selected;
            }

            if (NativeLibraryConfig.LLama.LibraryHasLoaded || NativeLibraryConfig.Mtmd.LibraryHasLoaded)
            {
                throw new AsrLoadException("本机库已由其他调用方加载，无法确认所用后端。请重启应用。");
            }

            foreach (var candidate in Candidates(requested))
            {
                Apply(candidate);
                if (DryRun())
                {
                    _selected = candidate;
                    logger.LogInformation("进程内推理后端选择为 {Backend}。", candidate);
                    return candidate;
                }

                logger.LogWarning("进程内推理后端 {Backend} 的本机库不能加载。", candidate);
            }

            throw new AsrLoadException("没有可用的 LLamaSharp 本机库。");
        }
    }

    private static ComputeBackend[] Candidates(ComputeBackend requested)
    {
        if (requested != ComputeBackend.Auto)
        {
            return [requested];
        }

        // 06 §5.2：Auto 按 CUDA→Vulkan→CPU，但「初始化是否成功」不能只凭系统 DLL 存在判断。
        // 系统存在 nvcuda.dll 不代表 LLamaSharp 的 CUDA 库能枚举到设备——缺 CUDA 运行时
        // （cudart64/cublas64）时 llama.dll 会退回 CPU 库，DryRun 仍成功、设备枚举却为空。
        // 用子进程真实枚举设备来决定候选顺序，避免误选。
        bool hasCuda;
        bool hasVulkan;
        try
        {
            var devices = new ComputeDeviceProbe().Enumerate();
            hasCuda = devices.Any(static d => d.Backend == ComputeBackend.Cuda);
            hasVulkan = devices.Any(static d => d.Backend == ComputeBackend.Vulkan);
        }
        catch (Exception)
        {
            // 子进程探测不可用（例如首次发布环境缺少可执行入口），退回系统库存在性判断。
            var detected = ComputeBackendProbe.Detect();
            hasCuda = detected == ComputeBackend.Cuda;
            hasVulkan = detected == ComputeBackend.Vulkan;
        }

        if (hasCuda)
        {
            return [ComputeBackend.Cuda, ComputeBackend.Vulkan, ComputeBackend.Cpu];
        }

        if (hasVulkan)
        {
            return [ComputeBackend.Vulkan, ComputeBackend.Cpu];
        }

        return [ComputeBackend.Cpu];
    }

    private static void Apply(ComputeBackend backend)
    {
        NativeLibraryConfig.All
            .WithCuda(backend == ComputeBackend.Cuda)
            .WithVulkan(backend == ComputeBackend.Vulkan)
            .WithAutoFallback(false);
    }

    private static bool DryRun()
    {
        INativeLibrary? llama = null;
        INativeLibrary? mtmd = null;
        return NativeLibraryConfig.LLama.DryRun(out llama)
            && NativeLibraryConfig.Mtmd.DryRun(out mtmd);
    }
}

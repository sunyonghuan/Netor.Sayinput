using LLama.Abstractions;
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
    public static ComputeBackend Select(ComputeBackend requested, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (NativeLibraryConfig.LLama.LibraryHasLoaded || NativeLibraryConfig.Mtmd.LibraryHasLoaded)
        {
            var already = requested == ComputeBackend.Auto ? ComputeBackend.Cpu : requested;
            logger.LogWarning("LLamaSharp 本机库已经加载，不能再改后端，沿用 {Backend}。", already);
            return already;
        }

        foreach (var candidate in Candidates(requested))
        {
            Apply(candidate);
            if (DryRun())
            {
                Apply(candidate);
                logger.LogInformation("进程内推理后端选择为 {Backend}。", candidate);
                return candidate;
            }

            logger.LogWarning("进程内推理后端 {Backend} 的本机库不能加载，继续尝试下一项。", candidate);
        }

        throw new AsrLoadException("没有可用的 LLamaSharp 本机库。");
    }

    private static ComputeBackend[] Candidates(ComputeBackend requested)
    {
        if (requested != ComputeBackend.Auto)
        {
            return [requested];
        }

        var detected = ComputeBackendProbe.Detect();
        if (detected == ComputeBackend.Cuda)
        {
            return [ComputeBackend.Cuda, ComputeBackend.Vulkan, ComputeBackend.Cpu];
        }

        if (detected == ComputeBackend.Vulkan)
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

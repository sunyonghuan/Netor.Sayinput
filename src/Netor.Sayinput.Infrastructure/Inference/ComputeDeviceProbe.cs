using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LLama.Native;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>在短生命周期的子进程中分别加载每个后端，只枚举设备，不加载模型。</summary>
public sealed class ComputeDeviceProbe : IComputeDeviceProbe
{
    public const string ProbeArgument = "--list-inference-devices";

    public IReadOnlyList<GpuDeviceInfo> Enumerate()
    {
        var result = new List<GpuDeviceInfo>();
        foreach (var backend in new[] { ComputeBackend.Cuda, ComputeBackend.Vulkan })
        {
            try
            {
                var info = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                };
                if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
                }
                info.ArgumentList.Add(ProbeArgument);
                info.ArgumentList.Add(backend.ToString());
                using var process = Process.Start(info);
                if (process is null) continue;
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(8000))
                {
                    process.Kill(entireProcessTree: true);
                    continue;
                }
                if (process.ExitCode != 0) continue;
                foreach (var line in output.GetAwaiter().GetResult().Split('\n'))
                {
                    var fields = line.TrimEnd().Split('\t');
                    if (fields.Length != 4 || fields[0] != "GPU" || !long.TryParse(fields[2], CultureInfo.InvariantCulture, out var bytes)) continue;
                    result.Add(new(fields[1], Encoding.UTF8.GetString(Convert.FromBase64String(fields[3])), bytes, backend));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or FormatException)
            {
                // 单个后端不可用，保留其他后端的探测结果。
            }
        }
        return result;
    }

    public static unsafe int RunWorker(string requested)
    {
        if (!Enum.TryParse<ComputeBackend>(requested, out var backend) || backend is not (ComputeBackend.Cuda or ComputeBackend.Vulkan)) return 1;
        try
        {
            LlamaNativeBackend.Select(backend, NullLogger.Instance);
            var count = NativeApi.ggml_backend_dev_count();
            if (count == 0) return 0;
            // 使用 LLamaSharp 已加载的同一份 ggml-base，读取其 64 位设备内存与描述。
            using var process = Process.GetCurrentProcess();
            var path = process.Modules.Cast<ProcessModule>().First(m =>
                Path.GetFileName(m.FileName).Contains("ggml-base", StringComparison.OrdinalIgnoreCase)).FileName;
            var library = NativeLibrary.Load(path);
            try
            {
                var memory = (delegate* unmanaged[Cdecl]<nint, nuint*, nuint*, void>)NativeLibrary.GetExport(library, "ggml_backend_dev_memory");
                var description = (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(library, "ggml_backend_dev_description");
                for (nuint i = 0; i < count; i++)
                {
                    var device = NativeApi.ggml_backend_dev_get(i);
                    var id = Marshal.PtrToStringUTF8(NativeApi.ggml_backend_dev_name(device));
                    if (id is null || !id.StartsWith(backend == ComputeBackend.Cuda ? "CUDA" : "Vulkan", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = Marshal.PtrToStringUTF8(description(device)) ?? id;
                    nuint free, total;
                    memory(device, &free, &total);
                    Console.WriteLine($"GPU\t{id}\t{total}\t{Convert.ToBase64String(Encoding.UTF8.GetBytes(name))}");
                }
            }
            finally { NativeLibrary.Free(library); }
            return 0;
        }
        catch (Exception) { return 1; }
    }
}

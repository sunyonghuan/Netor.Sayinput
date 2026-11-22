using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>
/// 崩溃转储写入（07 §7）：通过 dbghelp.dll 的 MiniDumpWriteDump 生成本地诊断转储，
/// 不上传。文件名 <c>crash-YYYYMMDD-HHmmss.dmp</c>，由调用方指定完整路径。
/// </summary>
public sealed class CrashDumpWriter
{
    public CrashDumpWriter()
    {
    }

    /// <summary>
    /// 尝试将当前进程转储写入 <paramref name="filePath"/>。成功返回 <c>true</c> 并输出真实写入路径；
    /// 失败返回 <c>false</c> 并输出错误信息（不抛出，保证崩溃处理路径自身不崩溃）。
    /// </summary>
    public static bool TryWriteDump(string filePath, out string? error)
    {
        error = null;
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var process = System.Diagnostics.Process.GetCurrentProcess();
            using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read);

            var ok = MiniDumpWriteDump(
                process.Handle,
                (uint)process.Id,
                stream.SafeFileHandle.DangerousGetHandle(),
                MiniDumpType.MiniDumpWithDataSegs
                    | MiniDumpType.MiniDumpWithHandleData
                    | MiniDumpType.MiniDumpWithThreadInfo
                    | MiniDumpType.MiniDumpWithUnloadedModules,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);

            if (!ok)
            {
                error = $"MiniDumpWriteDump 失败，Win32 错误码 {Marshal.GetLastWin32Error()}";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    [Flags]
    private enum MiniDumpType : uint
    {
        MiniDumpNormal = 0x00000000,
        MiniDumpWithDataSegs = 0x00000001,
        MiniDumpWithFullMemory = 0x00000002,
        MiniDumpWithHandleData = 0x00000004,
        MiniDumpFilterMemory = 0x00000008,
        MiniDumpScanMemory = 0x00000010,
        MiniDumpWithUnloadedModules = 0x00000020,
        MiniDumpWithIndirectlyReferencedMemory = 0x00000040,
        MiniDumpFilterModulePaths = 0x00000080,
        MiniDumpWithProcessThreadData = 0x00000100,
        MiniDumpWithPrivateReadWriteMemory = 0x00000200,
        MiniDumpWithoutOptionalData = 0x00000400,
        MiniDumpWithFullMemoryInfo = 0x00000800,
        MiniDumpWithThreadInfo = 0x00001000,
        MiniDumpWithCodeSegs = 0x00002000,
        MiniDumpWithoutAuxiliaryState = 0x00004000,
        MiniDumpWithFullAuxiliaryState = 0x00008000,
        MiniDumpWithPrivateWriteCopyMemory = 0x00010000,
        MiniDumpIgnoreInaccessibleMemory = 0x00020000,
        MiniDumpWithTokenInformation = 0x00040000,
        MiniDumpWithModuleHeaders = 0x00080000,
        MiniDumpFilterTriage = 0x00100000,
        MiniDumpWithAvxXStateContext = 0x00200000,
        MiniDumpWithIptTrace = 0x00400000,
        MiniDumpScanInaccessiblePartialPages = 0x00800000,
        MiniDumpValidTypeFlags = 0x01FFFFFF,
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MiniDumpWriteDump(
        IntPtr hProcess,
        uint processId,
        IntPtr hFile,
        MiniDumpType dumpType,
        IntPtr exceptionParam,
        IntPtr userStreamParam,
        IntPtr callbackParam);
}

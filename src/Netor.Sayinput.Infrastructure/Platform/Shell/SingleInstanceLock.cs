using System.Security.Cryptography;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>
/// 单实例互斥量（07 §8）：命名互斥量 <c>Sayinput.Backend.{MD5(安装目录)前12位}</c>。
/// 不同安装路径（开发版与正式版）允许并存；进程生命周期内不释放，退出由系统回收。
/// </summary>
public sealed class SingleInstanceLock
{
    private Mutex? _mutex;

    public SingleInstanceLock(string installDirectory)
    {
        MutexName = BuildMutexName(installDirectory);
    }

    /// <summary>互斥量名，用于日志与诊断。</summary>
    public string MutexName { get; }

    /// <summary>当前是否已持有互斥量（第一个实例）。</summary>
    public bool IsAcquired => _mutex is not null;

    /// <summary>
    /// 尝试获取互斥量。返回 <c>true</c> 表示本进程是第一个实例；<c>false</c> 表示已有实例在运行。
    /// 成功后句柄保持到进程退出，不在此释放。
    /// </summary>
    public bool TryAcquire()
    {
        if (_mutex is not null)
        {
            return true;
        }

        try
        {
            var mutex = new Mutex(initiallyOwned: false, MutexName, out bool createdNew);
            if (!createdNew)
            {
                // 已有实例持有同名互斥量，释放本进程拿到的句柄。
                mutex.Dispose();
                return false;
            }

            _mutex = mutex;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // 同名互斥量以不同访问权限存在，视为已有实例。
            return false;
        }
    }

    private static string BuildMutexName(string installDirectory)
    {
        var fullPath = Path.GetFullPath(installDirectory);
        var bytes = Encoding.UTF8.GetBytes(fullPath);
        var hash = Convert.ToHexString(MD5.HashData(bytes));

        return $"Sayinput.Backend.{hash[..12]}";
    }
}

using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>首次运行初始化：创建用户数据目录树、探测可写性并补齐默认 terms.txt。</summary>
public sealed class DirectoryInitializer
{
    private static readonly string[] UserDataSubDirectories = ["logs", "history", "audio", "tts-cache", "updates", "providers"];

    private readonly string _installDirectory;
    private readonly string _userDataDirectory;
    private readonly ILogger<DirectoryInitializer> _logger;

    public DirectoryInitializer(string installDirectory, string userDataDirectory, ILogger<DirectoryInitializer> logger)
    {
        _installDirectory = installDirectory;
        _userDataDirectory = userDataDirectory;
        _logger = logger;
    }

    /// <summary>数据目录可写状态；启动初始化失败时为 false，保存操作仍自行报告具体错误。</summary>
    public bool IsWritable { get; private set; }

    /// <summary>确保目录树完整。安装目录不可写时不阻塞启动。</summary>
    public void EnsureInitialized()
    {
        IsWritable = false;
        try
        {
            Directory.CreateDirectory(_userDataDirectory);
            foreach (var sub in UserDataSubDirectories)
            {
                Directory.CreateDirectory(Path.Combine(_userDataDirectory, sub));
            }

            IsWritable = ProbeWriteAccess();
            if (IsWritable)
            {
                CopyTermsIfMissing();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "用户数据目录不可用：{DataDirectory}", _userDataDirectory);
        }
    }

    private bool ProbeWriteAccess()
    {
        var probe = Path.Combine(_userDataDirectory, ".write-probe");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "用户数据目录不可写：{DataDirectory}", _userDataDirectory);
            return false;
        }
    }

    private void CopyTermsIfMissing()
    {
        var source = Path.Combine(_installDirectory, "terms.txt");
        var target = Path.Combine(_userDataDirectory, "terms.txt");
        if (File.Exists(target) || !File.Exists(source))
        {
            return;
        }

        try
        {
            File.Copy(source, target, overwrite: false);
            _logger.LogInformation("已从安装目录复制 terms.txt 到用户数据目录");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "复制默认术语表失败：{DataDirectory}", _userDataDirectory);
        }
    }
}

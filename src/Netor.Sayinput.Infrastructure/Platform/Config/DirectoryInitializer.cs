using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// 首次运行初始化（07 §1.3）：创建用户数据目录树、补齐默认 terms.txt。
/// 目录 ACL（仅当前用户）涉及 Win32，留待系统集成步骤实现。
/// </summary>
public sealed class DirectoryInitializer
{
    private static readonly string[] UserDataSubDirectories = ["logs", "history", "audio", "tts-cache", "updates"];

    private readonly string _installDirectory;
    private readonly string _userDataDirectory;
    private readonly ILogger<DirectoryInitializer> _logger;

    public DirectoryInitializer(string installDirectory, string userDataDirectory, ILogger<DirectoryInitializer> logger)
    {
        _installDirectory = installDirectory;
        _userDataDirectory = userDataDirectory;
        _logger = logger;
    }

    /// <summary>确保目录树完整，缺失则创建；不覆盖已有文件。</summary>
    public void EnsureInitialized()
    {
        Directory.CreateDirectory(_userDataDirectory);

        foreach (var sub in UserDataSubDirectories)
        {
            Directory.CreateDirectory(Path.Combine(_userDataDirectory, sub));
        }

        CopyTermsIfMissing();
    }

    private void CopyTermsIfMissing()
    {
        var source = Path.Combine(_installDirectory, "terms.txt");
        var target = Path.Combine(_userDataDirectory, "terms.txt");

        if (File.Exists(target) || !File.Exists(source))
        {
            return;
        }

        File.Copy(source, target, overwrite: false);
        _logger.LogInformation("已从安装目录复制 terms.txt 到用户数据目录");
    }
}

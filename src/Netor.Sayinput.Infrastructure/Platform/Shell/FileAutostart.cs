using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>用一个用户目录文件表示开机自启。关闭就是删除，不调用额外系统命令。</summary>
internal sealed class FileAutostart : IAutostart
{
    private readonly string _path;
    private readonly Func<string, string> _render;
    private readonly Func<string> _executable;

    public FileAutostart(string path, Func<string, string> render, Func<string> executable)
    {
        _path = path;
        _render = render;
        _executable = executable;
    }

    public AutostartApplyResult Apply(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }

                return AutostartApplyResult.Ok();
            }

            var executable = _executable()?.Trim() ?? "";
            if (executable.Length == 0)
            {
                return AutostartApplyResult.Fail("找不到当前程序路径，无法注册开机自启。");
            }

            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_path, _render(executable));
            return AutostartApplyResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AutostartApplyResult.Fail(ex.Message);
        }
    }
}

using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>Windows 登录任务。任务名固定为 Netor\Sayinput，不请求管理员权限。</summary>
internal sealed class WindowsAutostart : IAutostart
{
    public const string TaskName = @"Netor\Sayinput";

    private readonly ICommandRunner _commands;
    private readonly Func<string> _executable;

    public WindowsAutostart(ICommandRunner commands, Func<string> executable)
    {
        _commands = commands;
        _executable = executable;
    }

    public AutostartApplyResult Apply(bool enabled) =>
        enabled ? Create() : Delete();

    private AutostartApplyResult Create()
    {
        var executable = _executable()?.Trim() ?? "";
        if (executable.Length == 0)
        {
            return AutostartApplyResult.Fail("找不到当前程序路径，无法注册开机自启。");
        }

        var created = _commands.Run(
            "schtasks.exe",
            ["/Create", "/TN", TaskName, "/TR", AutostartDocuments.QuoteTaskCommand(executable), "/SC", "ONLOGON", "/F"]);
        return created.ExitCode == 0
            ? AutostartApplyResult.Ok()
            : AutostartApplyResult.Fail(Summarize(created, "注册开机自启失败。"));
    }

    private AutostartApplyResult Delete()
    {
        var deleted = _commands.Run("schtasks.exe", ["/Delete", "/TN", TaskName, "/F"]);
        if (deleted.ExitCode == 0)
        {
            return AutostartApplyResult.Ok();
        }

        var query = _commands.Run("schtasks.exe", ["/Query", "/TN", TaskName]);
        return query.ExitCode == 0
            ? AutostartApplyResult.Fail(Summarize(deleted, "取消开机自启失败。"))
            : AutostartApplyResult.Ok();
    }

    private static string Summarize(CommandResult result, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
        var line = text.ReplaceLineEndings(" ").Trim();
        if (line.Length == 0)
        {
            return fallback;
        }

        return line.Length <= 180 ? line : line[..180];
    }
}

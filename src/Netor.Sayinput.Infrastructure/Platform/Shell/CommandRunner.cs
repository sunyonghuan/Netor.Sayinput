using System.Diagnostics;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

internal interface ICommandRunner
{
    CommandResult Run(string fileName, IReadOnlyList<string> arguments);
}

internal readonly record struct CommandResult(int ExitCode, string Output, string Error);

/// <summary>不经 shell 启动外部命令。标准输出和错误同时读取，避免缓冲区堵死。</summary>
internal sealed class ProcessCommandRunner : ICommandRunner
{
    public CommandResult Run(string fileName, IReadOnlyList<string> arguments)
    {
        try
        {
            var start = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start);
            if (process is null)
            {
                return new CommandResult(-1, "", "未能启动 " + fileName);
            }

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8000))
            {
                process.Kill(entireProcessTree: true);
                return new CommandResult(-1, "", fileName + " 超时");
            }

            return new CommandResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new CommandResult(-1, "", ex.Message);
        }
    }
}

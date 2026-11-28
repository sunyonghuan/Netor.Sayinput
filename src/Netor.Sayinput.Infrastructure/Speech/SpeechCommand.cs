using System.Diagnostics;

namespace Netor.Sayinput.Infrastructure.Speech;

internal interface ISpeechCommandRunner
{
    /// <summary>不经 shell 启动命令。找不到程序或启动失败返回 -1。取消时抛出。</summary>
    Task<int> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        Stream? standardInput,
        CancellationToken cancellationToken);
}

/// <summary>本地合成和播放共用的进程启动器。标准输出和错误同时读完，避免缓冲区堵死。</summary>
internal sealed class ProcessSpeechCommandRunner : ISpeechCommandRunner
{
    public async Task<int> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        Stream? standardInput,
        CancellationToken cancellationToken)
    {
        Process? process = null;
        try
        {
            var start = new ProcessStartInfo(fileName)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            if (environment is not null)
            {
                foreach (var pair in environment)
                    start.Environment[pair.Key] = pair.Value;
            }

            process = Process.Start(start);
            if (process is null)
                return -1;

            if (standardInput is null)
                process.StandardInput.Close();
            else
            {
                await standardInput.CopyToAsync(process.StandardInput.BaseStream, cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }

            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            using var _ = cancellationToken.Register(() => TryKill(process));
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return -1;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKill(Process? process)
    {
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}

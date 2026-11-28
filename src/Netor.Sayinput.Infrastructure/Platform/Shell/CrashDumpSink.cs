using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>把致命错误转给已有的转储写入器。失败只留在写入器内部。</summary>
public sealed class CrashDumpSink : ICrashDumpSink
{
    private readonly string _directory;

    public CrashDumpSink(string directory)
    {
        _directory = directory;
    }

    public void Write(Exception error)
    {
        _ = error;
        var path = Path.Combine(_directory, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".dmp");
        CrashDumpWriter.TryWriteDump(path, out _);
    }
}

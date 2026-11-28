namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>致命错误转储。实现不得再抛出。</summary>
public interface ICrashDumpSink
{
    void Write(Exception error);
}

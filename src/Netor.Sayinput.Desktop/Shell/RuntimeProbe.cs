using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Update;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>启动时核对模型路径、大小和可选校验和，不加载模型，也不下载。</summary>
public static class RuntimeProbe
{
    public static PipelineEvent Check(ModelIntegrityProbe probe, AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(options);
        var missing = probe.Check(options);
        return missing.Count == 0
            ? new RuntimeCheckPassedEvent()
            : new RuntimeCheckFailedEvent(missing);
    }
}

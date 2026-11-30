using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Wake;

/// <summary>
/// 采集启动前才生成关键词并加载 KWS。缺文件或本机库失败时保持不可用，不阻断 PTT。
/// </summary>
public sealed class LazyWakeWordSpotter : IWakeWordSpotter, IWakeActivator
{
    private readonly IWakeKeywordFileProvider _files;
    private readonly AppOptions _options;
    private readonly PathResolver _paths;
    private readonly ILogger<LazyWakeWordSpotter> _logger;
    private readonly object _gate = new();
    private IWakeWordSpotter? _inner;
    private int _prepared;

    public LazyWakeWordSpotter(
        IWakeKeywordFileProvider files,
        AppOptions options,
        PathResolver paths,
        ILogger<LazyWakeWordSpotter> logger)
    {
        _files = files;
        _options = options;
        _paths = paths;
        _logger = logger;
    }

    public async Task PrepareAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _prepared, 1) != 0)
        {
            return;
        }

        try
        {
            var keywords = await _files.EnsureAsync(ct).ConfigureAwait(false);
            var directory = _paths.ResolveWakeModel(_options.Wake.ModelDir);
            var spotter = SherpaWakeWordSpotter.TryCreate(
                directory,
                keywords.Path,
                _options.Wake.Threshold,
                _logger);
            lock (_gate)
            {
                _inner = spotter;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "wake=disabled，唤醒准备失败，降级为仅 PTT。");
        }
    }

    public string? Accept(ReadOnlySpan<float> block, int sampleRate)
    {
        IWakeWordSpotter? inner;
        lock (_gate)
        {
            inner = _inner;
        }

        if (inner is null)
        {
            return null;
        }

        try
        {
            return inner.Accept(block, sampleRate);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Reset()
    {
        try
        {
            lock (_gate)
            {
                _inner?.Reset();
            }
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _inner?.Dispose();
            _inner = null;
        }
    }
}

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>更新清单和更新包的读取。允许 http、https 和本地 file。</summary>
public interface IUpdateTransport
{
    Task<string> GetStringAsync(string url, CancellationToken ct);

    Task CopyToFileAsync(string url, string destination, CancellationToken ct);
}

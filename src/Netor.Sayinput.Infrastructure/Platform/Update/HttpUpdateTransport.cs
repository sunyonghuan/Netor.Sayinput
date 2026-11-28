namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>更新检查用的传输。file 地址直接读本地，方便校验路径而不访问外网。</summary>
public sealed class HttpUpdateTransport : IUpdateTransport
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(10),
    };

    public async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        if (TryLocal(url, out var path))
        {
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }

        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public async Task CopyToFileAsync(string url, string destination, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (TryLocal(url, out var path))
        {
            File.Copy(path, destination, overwrite: true);
            return;
        }

        await using var source = await Http.GetStreamAsync(url, ct).ConfigureAwait(false);
        await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        await source.CopyToAsync(target, ct).ConfigureAwait(false);
        await target.FlushAsync(ct).ConfigureAwait(false);
    }

    private static bool TryLocal(string url, out string path)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            path = uri.LocalPath;
            return true;
        }

        path = "";
        return false;
    }
}

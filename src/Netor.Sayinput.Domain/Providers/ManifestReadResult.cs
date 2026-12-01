using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Providers;

/// <summary>manifest 读取结果：成功时带描述符，失败时带可读原因。解析层不做规则判定。</summary>
public sealed record ManifestReadResult
{
    private ManifestReadResult(ProviderDescriptor? descriptor, string? error)
    {
        Descriptor = descriptor;
        Error = error;
    }

    /// <summary>解析得到的描述符；失败时为 null。</summary>
    public ProviderDescriptor? Descriptor { get; }

    /// <summary>读取或解析失败原因；成功时为 null。</summary>
    public string? Error { get; }

    public bool IsSuccess => Descriptor is not null;

    public static ManifestReadResult Success(ProviderDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return new ManifestReadResult(descriptor, null);
    }

    public static ManifestReadResult Failure(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new ManifestReadResult(null, error);
    }
}

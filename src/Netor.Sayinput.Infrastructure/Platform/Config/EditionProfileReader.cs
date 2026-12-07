using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// 读取安装目录下的 <c>edition.json</c>：发行版标识与首启配置种子（07 §2.2.1）。
/// <para>
/// 文件由发布脚本按卷写出，本地版与线上版内容不同，二进制完全相同。读取失败一律退回
/// <see cref="EditionNames.Local"/> 默认，不抛异常：发行版标识只影响「首次运行写什么默认值」，
/// 不该因为它让程序起不来。
/// </para>
/// </summary>
public sealed class EditionProfileReader
{
    /// <summary>发行版标识文件在安装目录里的固定文件名。</summary>
    public const string FileName = "edition.json";

    private readonly string _path;
    private readonly ILogger<EditionProfileReader>? _logger;

    public EditionProfileReader(string installDirectory, ILogger<EditionProfileReader>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(installDirectory);
        _path = Path.Combine(Path.GetFullPath(installDirectory), FileName);
        _logger = logger;
    }

    public string FilePath => _path;
    public string Path_ => _path;

    /// <summary>
    /// 读取发行版信息。文件不存在等价于本地版（开发期直接 dotnet run 就是这种情况）。
    /// </summary>
    public EditionProfile Read()
    {
        if (!File.Exists(_path))
        {
            return new EditionProfile();
        }

        try
        {
            var bytes = File.ReadAllBytes(_path);
            var profile = JsonSerializer.Deserialize(bytes, AppOptionsJson.Context.EditionProfile);
            if (profile is null)
            {
                _logger?.LogWarning("edition.json 为空，按本地版处理");
                return new EditionProfile();
            }

            return profile with
            {
                Edition = profile.NormalizedEdition,
                Options = profile.Options ?? new AppOptions(),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 解析失败不回写、不删除：文件属于安装目录，更新时会被覆盖，这里只影响本次首启默认值。
            _logger?.LogWarning(ex, "edition.json 读取失败，按本地版处理：{Path}", _path);
            return new EditionProfile();
        }
    }
}

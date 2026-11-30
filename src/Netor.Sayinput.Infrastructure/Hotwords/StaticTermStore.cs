using System.Text;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Hotwords;

/// <summary>
/// 静态术语表的读写实现。读取规则与 <see cref="FileHotwordProvider"/> 完全一致：
/// 相对路径先看用户数据目录，没有再退回安装目录；绝对路径直接用。
/// 写入一律落到用户数据目录（相对路径时），因为安装目录在正式发布后可能不可写。
/// </summary>
public sealed partial class StaticTermStore : IStaticTermStore
{
    private readonly IAppSettings _settings;
    private readonly PathResolver _paths;
    private readonly ILogger<StaticTermStore>? _logger;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public StaticTermStore(
        IAppSettings settings,
        PathResolver paths,
        ILogger<StaticTermStore>? logger = null)
    {
        _settings = settings;
        _paths = paths;
        _logger = logger;
    }

    public async Task<StaticTermDocument> ReadAsync(CancellationToken ct)
    {
        var configured = _settings.Current.Hotwords.StaticFile;
        var path = ResolveReadPath(configured);
        if (path is null)
        {
            return new StaticTermDocument();
        }

        string? content = null;
        var exists = false;
        try
        {
            if (File.Exists(path))
            {
                exists = true;
                content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "读取静态术语表失败：{Path}", path);
        }

        var terms = StaticTermFile.Parse(content);
        return new StaticTermDocument
        {
            Path = path,
            Exists = exists,
            EditorText = StaticTermFile.ToEditorText(content),
            TermCount = terms.Count,
        };
    }

    public async Task<StaticTermWriteResult> SaveAsync(string editorText, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(editorText);
        var maxTerms = _settings.Current.Hotwords.StaticMaxTerms;
        var configured = _settings.Current.Hotwords.StaticFile;
        var path = ResolveWritePath(configured);
        if (path is null)
        {
            return new StaticTermWriteResult
            {
                EffectiveMaxTerms = maxTerms,
                Error = "术语表路径为空，无法写入。请在配置里填写 hotwords.staticFile。",
            };
        }

        var terms = StaticTermFile.Normalize(editorText);

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? existing = null;
            try
            {
                if (File.Exists(path))
                {
                    existing = await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 读不到旧内容不算失败，只是没有注释可沿用。
                _logger?.LogWarning(ex, "读取旧术语表失败，本次保存将不保留原有注释：{Path}", path);
            }

            var content = StaticTermFile.FromEditorText(editorText, existing);
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _logger?.LogWarning(ex, "写入静态术语表失败：{Path}", path);
                return new StaticTermWriteResult
                {
                    Path = path,
                    TermCount = terms.Count,
                    EffectiveMaxTerms = maxTerms,
                    Error = $"写入失败：{ex.Message}",
                };
            }

            return new StaticTermWriteResult
            {
                Path = path,
                TermCount = terms.Count,
                EffectiveMaxTerms = maxTerms,
                Warning = terms.Count > maxTerms
                    ? $"已写入 {terms.Count} 个词，但 hotwords.staticMaxTerms = {maxTerms}，只有前 {maxTerms} 个会进入偏置。"
                    : null,
            };
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>读取路径：相对路径先用户数据目录，没有再退回安装目录。</summary>
    private string? ResolveReadPath(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(configured.Trim());
        if (Path.IsPathRooted(expanded))
        {
            return Path.GetFullPath(expanded);
        }

        var userPath = _paths.ResolveUserData(expanded);
        if (File.Exists(userPath))
        {
            return userPath;
        }

        var installPath = _paths.ResolveInstall(expanded);
        return File.Exists(installPath) ? installPath : userPath;
    }

    /// <summary>写入路径：绝对路径原样写；相对路径一律写用户数据目录。</summary>
    private string? ResolveWritePath(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(configured.Trim());
        return Path.IsPathRooted(expanded)
            ? Path.GetFullPath(expanded)
            : _paths.ResolveUserData(expanded);
    }
}

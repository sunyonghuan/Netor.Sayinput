using System.Text;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Wake;

/// <summary>
/// 生成用户数据目录下的 kws-keywords.txt。中文读音走内置表，英文读音走模型 en.phone。
/// 缓存键命中且文件非空时不重写。不创建 KeywordSpotter，组合根本阶段不注册。
/// </summary>
public sealed class WakeKeywordFileProvider : IWakeKeywordFileProvider
{
    public const string KeywordsFileName = "kws-keywords.txt";

    public const string KeyFileName = "kws-keywords.key";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly IReadOnlySet<string> EmptyTokens =
        new HashSet<string>(StringComparer.Ordinal);

    private readonly IAppSettings _settings;
    private readonly PathResolver _paths;
    private readonly ILogger<WakeKeywordFileProvider> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _phonePath;
    private Dictionary<string, string[]>? _english;

    public WakeKeywordFileProvider(
        IAppSettings settings,
        PathResolver paths,
        ILogger<WakeKeywordFileProvider> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<WakeKeywordFileResult> EnsureAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await EnsureCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<WakeKeywordFileResult> EnsureCoreAsync(CancellationToken ct)
    {
        var wake = _settings.Current.Wake;
        var modelDirName = wake.ModelDir;
        if (string.IsNullOrWhiteSpace(modelDirName))
        {
            _logger.LogWarning("wake=unavailable，wake.modelDir 为空。");
            var blocked = WakeKeywordComposer.Compose(wake.Words, EmptyTokens, null);
            LogSkips(blocked);
            return Disabled(blocked);
        }

        var modelDir = _paths.ResolveWakeModel(modelDirName);
        var tokensPath = Path.Combine(modelDir, "tokens.txt");
        byte[] tokenBytes;
        try
        {
            tokenBytes = File.ReadAllBytes(tokensPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "wake=unavailable，无法读取 tokens.txt：{Path}", tokensPath);
            var blocked = WakeKeywordComposer.Compose(wake.Words, EmptyTokens, LookupEnglish);
            LogSkips(blocked);
            return Disabled(blocked);
        }

        var tokens = KeywordTokenSet.Parse(tokenBytes);
        var composition = WakeKeywordComposer.Compose(wake.Words, tokens, LookupEnglish);
        LogLoadError();
        LogSkips(composition);
        if (composition.Lines.Count == 0)
        {
            _logger.LogInformation("wake=disabled，没有可用唤醒词。");
            return Disabled(composition);
        }

        var content = string.Join('\n', composition.Lines);
        var key = WakeKeywordCacheKey.FromTokens(composition.CacheWords, tokenBytes);
        var keywordsPath = _paths.ResolveUserData(KeywordsFileName);
        var keyPath = _paths.ResolveUserData(KeyFileName);
        if (IsCacheHit(keywordsPath, keyPath, key))
        {
            _logger.LogInformation("唤醒关键词缓存命中，不重写文件。");
            return new WakeKeywordFileResult(keywordsPath, composition.UsableWords, composition.Skipped);
        }

        try
        {
            await AtomicFileWriter.WriteAllTextAsync(keywordsPath, content, ct).ConfigureAwait(false);
            await AtomicFileWriter.WriteAllTextAsync(keyPath, key + "\n", ct).ConfigureAwait(false);
            return new WakeKeywordFileResult(keywordsPath, composition.UsableWords, composition.Skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "唤醒关键词文件写入失败，改用临时文件。");
            return WriteTempOrDisable(content, composition);
        }
    }

    private WakeKeywordFileResult WriteTempOrDisable(string content, WakeKeywordComposition composition)
    {
        try
        {
            var temp = Path.Combine(
                Path.GetTempPath(),
                "sayinput-kws-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(temp, content, Utf8NoBom);
            return new WakeKeywordFileResult(temp, composition.UsableWords, composition.Skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "wake=unavailable，临时关键词文件也写入失败。");
            return Disabled(composition);
        }
    }

    private IReadOnlyList<string>? LookupEnglish(string upper)
    {
        var wake = _settings.Current.Wake;
        if (string.IsNullOrWhiteSpace(wake.ModelDir))
        {
            return null;
        }

        var path = Path.Combine(_paths.ResolveWakeModel(wake.ModelDir), "en.phone");
        if (!string.Equals(_phonePath, path, StringComparison.Ordinal))
        {
            _phonePath = path;
            try
            {
                _english = EnglishPhoneLexicon.Load(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "en.phone 不可用，英文唤醒词按无读音处理：{Path}", path);
                _english = new Dictionary<string, string[]>(StringComparer.Ordinal);
            }
        }

        return _english is not null && _english.TryGetValue(upper, out var phones) ? phones : null;
    }

    private void LogLoadError()
    {
        if (PinyinTable.LoadError is { } error)
        {
            _logger.LogWarning("读音表不可用，中文唤醒词按无读音处理：{Error}", error);
        }
    }

    private void LogSkips(WakeKeywordComposition composition)
    {
        foreach (var skip in composition.Skipped)
        {
            if (skip.Reason == WakeKeywordSkipReason.Empty)
            {
                continue;
            }

            _logger.LogInformation("唤醒词已跳过：{Word}，原因 {Reason}", skip.Word, skip.Reason);
        }
    }

    private static bool IsCacheHit(string keywordsPath, string keyPath, string key)
    {
        try
        {
            if (!File.Exists(keywordsPath) || !File.Exists(keyPath))
            {
                return false;
            }

            if (new FileInfo(keywordsPath).Length == 0)
            {
                return false;
            }

            var existing = File.ReadAllText(keyPath).Trim();
            return string.Equals(existing, key, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static WakeKeywordFileResult Disabled(WakeKeywordComposition composition) =>
        new(null, composition.UsableWords, composition.Skipped);
}

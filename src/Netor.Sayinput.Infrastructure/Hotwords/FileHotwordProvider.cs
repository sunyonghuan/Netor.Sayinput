using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Hotwords;

/// <summary>
/// 静态术语来自文本文件。相对路径先看用户数据目录，没有再看安装目录。
/// 屏幕词只留在内存里，由 <see cref="RefreshScreenAsync"/> 按间隔更新。
/// 历史词来自用户数据目录的 hotwords.json，只在休眠整理后进入偏置。
/// </summary>
public sealed class FileHotwordProvider : IHotwordProvider
{
    private const string ScreenPrompt =
        "你是语音识别热词提取助手。下面是前台窗口里读到的文字。只挑出专有名词、产品名、人名、项目名和缩写。一行一个词。不要解释，不要编号，不要输出整句。";

    private const string HistoryFileName = "hotwords.json";

    private readonly IAppSettings _settings;
    private readonly PathResolver _paths;
    private readonly IBiasComposer _bias;
    private readonly IScreenTextSource? _screen;
    private readonly IPolishEngine? _polish;
    private readonly TimeProvider _clock;
    private readonly ILogger<FileHotwordProvider>? _logger;
    private readonly string _historyPath;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _screenGate = new(1, 1);
    private readonly List<string> _learned = [];
    private readonly List<string> _pending = [];
    private string? _cachedPath;
    private DateTime _cachedWriteUtc;
    private long _cachedLength = -1;
    private IReadOnlyList<string> _staticTerms = [];
    private string? _screenFingerprint;
    private IReadOnlyList<string> _screenTerms = [];
    private long _lastScanTicks;

    public FileHotwordProvider(
        IAppSettings settings,
        PathResolver paths,
        IBiasComposer bias,
        IScreenTextSource? screen = null,
        IPolishEngine? polish = null,
        TimeProvider? clock = null,
        ILogger<FileHotwordProvider>? logger = null)
    {
        _settings = settings;
        _paths = paths;
        _bias = bias;
        _screen = screen;
        _polish = polish;
        _clock = clock ?? TimeProvider.System;
        _logger = logger;
        _historyPath = paths.ResolveUserData(HistoryFileName);
        LoadHistory();
    }

    public HotwordSnapshot Capture()
    {
        var terms = LoadStatic(_settings.Current.Hotwords.StaticFile);
        lock (_gate)
        {
            var screen = _settings.Current.Hotwords.ScreenEnabled ? _screenTerms : [];
            var history = _settings.Current.Hotwords.HistoryEnabled ? _learned.ToArray() : [];
            return new HotwordSnapshot(screen, terms, history);
        }
    }

    public async Task RefreshScreenAsync(CancellationToken ct)
    {
        var options = _settings.Current.Hotwords;
        if (_screen is null || !options.ScreenEnabled)
        {
            ClearScreen(resetInterval: true);
            return;
        }

        await _screenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _clock.GetUtcNow();
            var interval = TimeSpan.FromSeconds(Math.Max(1, options.ScreenScanIntervalSeconds));
            if (_lastScanTicks != 0 && now.UtcTicks - _lastScanTicks < interval.Ticks)
            {
                return;
            }

            var stamp = true;
            try
            {
                string text;
                try
                {
                    text = _screen.ReadForegroundText(
                        Math.Clamp(options.ScreenGrabNodeCap, 0, 10_000),
                        Math.Clamp(options.ScreenMaxInputChars, 0, 4_000)) ?? string.Empty;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ClearScreen(resetInterval: false);
                    return;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    ClearScreen(resetInterval: false);
                    return;
                }

                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                if (fingerprint == _screenFingerprint)
                {
                    return;
                }

                if (_polish is null || !_polish.IsAvailable)
                {
                    ClearScreen(resetInterval: false);
                    return;
                }

                string extracted;
                try
                {
                    extracted = await _polish.ExtractAsync(text, ScreenPrompt, 128, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    stamp = false;
                    throw;
                }
                catch (Exception)
                {
                    ClearScreen(resetInterval: false);
                    return;
                }

                var parsed = ScreenTermParser.Parse(extracted, Math.Max(0, options.ScreenMaxTerms));
                lock (_gate)
                {
                    if (!_settings.Current.Hotwords.ScreenEnabled)
                    {
                        _screenFingerprint = null;
                        _screenTerms = [];
                        return;
                    }

                    _screenFingerprint = fingerprint;
                    _screenTerms = parsed;
                }
            }
            finally
            {
                if (stamp)
                {
                    _lastScanTicks = now.UtcTicks;
                }
            }
        }
        finally
        {
            _screenGate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> GetBiasTermsAsync(CancellationToken ct)
    {
        await RefreshScreenAsync(ct).ConfigureAwait(false);
        var options = _settings.Current;
        var snapshot = Capture();
        var commands = new List<string>();
        commands.AddRange(options.Commands.Send);
        commands.AddRange(options.Commands.Undo);
        commands.AddRange(options.Commands.Clear);
        commands.AddRange(options.Commands.Polish);
        var terms = _bias.Compose(new BiasInput(
            commands,
            snapshot.ScreenTerms,
            snapshot.StaticTerms,
            snapshot.HistoryTerms,
            options.Hotwords.BiasMaxTerms,
            options.Hotwords.ScreenMaxTerms,
            options.Hotwords.StaticMaxTerms));
        return terms;
    }

    public void RecordSent(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !_settings.Current.Hotwords.HistoryEnabled)
        {
            return;
        }

        var normalized = text.Trim();
        if (normalized.Length > HistoryTermLearner.MaxPendingChars)
        {
            normalized = normalized[..HistoryTermLearner.MaxPendingChars];
        }

        if (HistoryTermLearner.Extract(normalized).Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_pending.Contains(normalized))
            {
                return;
            }

            _pending.Add(normalized);
            while (_pending.Count > HistoryTermLearner.MaxPending)
            {
                _pending.RemoveAt(0);
            }

            TrySave();
        }
    }

    public Task DistillAsync(Func<bool> shouldContinue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(shouldContinue);
        lock (_gate)
        {
            if (!shouldContinue() || ct.IsCancellationRequested || !_settings.Current.Hotwords.HistoryEnabled)
            {
                return Task.CompletedTask;
            }

            if (_pending.Count == 0)
            {
                return Task.CompletedTask;
            }

            var merged = HistoryTermLearner.Merge(_learned, _pending);
            if (!shouldContinue() || ct.IsCancellationRequested || !_settings.Current.Hotwords.HistoryEnabled)
            {
                return Task.CompletedTask;
            }

            var previousLearned = _learned.ToArray();
            var previousPending = _pending.ToArray();
            _learned.Clear();
            _learned.AddRange(merged);
            _pending.Clear();
            if (!TrySave())
            {
                _learned.Clear();
                _learned.AddRange(previousLearned);
                _pending.Clear();
                _pending.AddRange(previousPending);
            }
        }

        return Task.CompletedTask;
    }

    private void ClearScreen(bool resetInterval)
    {
        lock (_gate)
        {
            _screenFingerprint = null;
            _screenTerms = [];
            if (resetInterval)
            {
                _lastScanTicks = 0;
            }
        }
    }


    private IReadOnlyList<string> LoadStatic(string? configured)
    {
        var path = ResolveStaticPath(configured);
        if (path is null || !File.Exists(path))
        {
            Forget();
            return [];
        }

        DateTime writeUtc;
        long length;
        try
        {
            var info = new FileInfo(path);
            writeUtc = info.LastWriteTimeUtc;
            length = info.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Forget();
            return [];
        }

        lock (_gate)
        {
            if (_cachedPath == path && _cachedWriteUtc == writeUtc && _cachedLength == length)
            {
                return _staticTerms;
            }
        }

        IReadOnlyList<string> terms;
        try
        {
            terms = ReadTerms(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Forget();
            return [];
        }

        lock (_gate)
        {
            _cachedPath = path;
            _cachedWriteUtc = writeUtc;
            _cachedLength = length;
            _staticTerms = terms;
            return _staticTerms;
        }
    }

    private string? ResolveStaticPath(string? configured)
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

        return _paths.ResolveInstall(expanded);
    }

    private void Forget()
    {
        lock (_gate)
        {
            _cachedPath = null;
            _cachedWriteUtc = default;
            _cachedLength = -1;
            _staticTerms = [];
        }
    }

    private static IReadOnlyList<string> ReadTerms(string path)
    {
        var terms = new List<string>();
        foreach (var line in File.ReadAllLines(path))
        {
            var term = line.Trim();
            if (term.Length == 0 || term[0] == '#')
            {
                continue;
            }

            terms.Add(term);
        }

        return terms;
    }
    private void LoadHistory()
    {
        if (!File.Exists(_historyPath))
        {
            return;
        }

        HotwordStoreFile? file;
        try
        {
            var json = File.ReadAllText(_historyPath);
            file = JsonSerializer.Deserialize(json, HotwordStoreJson.Context.HotwordStoreFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning("历史热词读取失败，本轮按空词表继续");
            return;
        }

        if (file is null)
        {
            return;
        }

        _learned.AddRange(SanitizeLearned(file.Learned));
        _pending.AddRange(SanitizePending(file.Pending));
    }

    private bool TrySave()
    {
        try
        {
            var file = new HotwordStoreFile
            {
                Learned = [.. _learned],
                Pending = [.. _pending],
            };
            var json = JsonSerializer.Serialize(file, HotwordStoreJson.Context.HotwordStoreFile);
            AtomicFileWriter.WriteAllText(_historyPath, json);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning("历史热词写入失败，本轮保留内存中的词表");
            return false;
        }
    }

    private static List<string> SanitizeLearned(IEnumerable<string>? terms)
    {
        var result = new List<string>();
        if (terms is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in terms)
        {
            foreach (var extracted in HistoryTermLearner.Extract(term))
            {
                if (!seen.Add(extracted))
                {
                    continue;
                }

                result.Add(extracted);
                if (result.Count >= HistoryTermLearner.MaxLearned)
                {
                    return result;
                }
            }
        }

        return result;
    }

    private static List<string> SanitizePending(IEnumerable<string>? pending)
    {
        var result = new List<string>();
        if (pending is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sentence in pending)
        {
            if (string.IsNullOrWhiteSpace(sentence))
            {
                continue;
            }

            var text = sentence.Trim();
            if (text.Length > HistoryTermLearner.MaxPendingChars)
            {
                text = text[..HistoryTermLearner.MaxPendingChars];
            }

            if (!seen.Add(text) || HistoryTermLearner.Extract(text).Count == 0)
            {
                continue;
            }

            result.Add(text);
            if (result.Count >= HistoryTermLearner.MaxPending)
            {
                return result;
            }
        }

        return result;
    }

}

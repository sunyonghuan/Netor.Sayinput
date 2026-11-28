using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Hotwords;

/// <summary>
/// 静态术语来自安装目录文本，历史热词来自已发送文本。
/// 屏幕提词属于后续系统集成，这里保持空列表，不编造屏幕词。
/// </summary>
public sealed class FileHotwordProvider : IHotwordProvider
{
    private readonly AppOptions _options;
    private readonly PathResolver _paths;
    private readonly IBiasComposer _bias;
    private readonly object _gate = new();
    private readonly List<string> _history = [];
    private IReadOnlyList<string>? _staticTerms;

    public FileHotwordProvider(AppOptions options, PathResolver paths, IBiasComposer bias)
    {
        _options = options;
        _paths = paths;
        _bias = bias;
    }

    public HotwordSnapshot Capture()
    {
        lock (_gate)
        {
            _staticTerms ??= LoadStatic();
            return new HotwordSnapshot([], _staticTerms, _history.ToArray());
        }
    }

    public Task<IReadOnlyList<string>> GetBiasTermsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var snapshot = Capture();
        var commands = new List<string>();
        commands.AddRange(_options.Commands.Send);
        commands.AddRange(_options.Commands.Undo);
        commands.AddRange(_options.Commands.Clear);
        commands.AddRange(_options.Commands.Polish);
        var terms = _bias.Compose(new BiasInput(
            commands,
            snapshot.ScreenTerms,
            snapshot.StaticTerms,
            snapshot.HistoryTerms,
            _options.Hotwords.BiasMaxTerms,
            _options.Hotwords.ScreenMaxTerms,
            _options.Hotwords.StaticMaxTerms));
        return Task.FromResult(terms);
    }

    public void RecordSent(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !_options.Hotwords.HistoryEnabled)
        {
            return;
        }

        lock (_gate)
        {
            foreach (var part in text.Split(['，', '。', '、', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
            {
                var term = part.Trim();
                if (term.Length is < 2 or > 16 || _history.Contains(term))
                {
                    continue;
                }

                _history.Add(term);
                if (_history.Count > 200)
                {
                    _history.RemoveAt(0);
                }
            }
        }
    }

    public Task DistillAsync(Func<bool> shouldContinue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(shouldContinue);
        lock (_gate)
        {
            if (!shouldContinue() || ct.IsCancellationRequested)
            {
                return Task.CompletedTask;
            }

            var distinct = new List<string>();
            foreach (var term in _history)
            {
                if (!distinct.Contains(term))
                {
                    distinct.Add(term);
                }
            }

            _history.Clear();
            _history.AddRange(distinct);
        }

        return Task.CompletedTask;
    }

    private IReadOnlyList<string> LoadStatic()
    {
        if (string.IsNullOrWhiteSpace(_options.Hotwords.StaticFile))
        {
            return [];
        }

        var path = _paths.ResolveInstall(_options.Hotwords.StaticFile);
        if (!File.Exists(path))
        {
            return [];
        }

        var terms = new List<string>();
        foreach (var line in File.ReadLines(path))
        {
            var term = line.Trim();
            if (term.Length == 0 || term.StartsWith('#'))
            {
                continue;
            }

            terms.Add(term);
        }

        return terms;
    }
}

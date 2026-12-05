using Netor.Sayinput.Domain.Abstractions;
using System.Globalization;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 定稿、手改、未整理三段缓冲。整理期间允许尾部追加；头部或定稿变化则本轮作废（03 §10）。
/// <para>
/// 同时实现 <see cref="ITranscriptionPreviewSink"/>：未定稿草稿与三段缓冲是同一块面板状态，
/// 必须共用同一把锁，否则会出现「预览已清空、缓冲还没写」的空白帧。
/// 草稿单独存一个字段，<b>不进</b> <c>_raw</c>，所以不参与整理、回填与命令词（04 §4.2.2）。
/// </para>
/// </summary>
public sealed class TextBufferService : ITextBufferService, ITranscriptionPreviewSink
{
    private readonly IPolishEngine _polish;
    private readonly PolishOptions _options;
    private readonly object _gate = new();
    private readonly List<string> _raw = [];
    private string _frozen = string.Empty;
    private string _clean = string.Empty;
    private TranscriptionPreview _preview = TranscriptionPreview.None;
    private double? _confidence;
    private bool _lowConfidence;
    private bool _editing;
    private int _editDepth;

    public TextBufferService(IPolishEngine polish, AppOptions options)
    {
        _polish = polish;
        _options = options.Polish;
    }

    public void Add(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _raw.Add(text);
            // 终稿落进缓冲与清掉草稿必须在同一把锁里完成：分两步做会闪一帧「两边都没字」。
            _preview = TranscriptionPreview.None;
        }
    }

    /// <summary>覆盖未定稿草稿。空预览表示本段暂无草稿。</summary>
    public void Publish(TranscriptionPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        lock (_gate)
        {
            _preview = preview;
        }
    }

    /// <summary>结束预览。失败、被丢弃或命令词分支不会落缓冲，由调用方显式收尾。</summary>
    public void Complete()
    {
        lock (_gate)
        {
            _preview = TranscriptionPreview.None;
        }
    }

    public async Task<PolishAttempt> PolishAsync(PolishMode mode, CancellationToken ct)
    {
        string frozen;
        string clean;
        string[] raw;
        string original;
        lock (_gate)
        {
            if (_editing)
            {
                return new PolishAttempt(false, FinalUnlocked(), null, true);
            }

            frozen = _frozen;
            clean = _clean;
            raw = _raw.ToArray();
            original = frozen + clean + string.Concat(raw);
            if (original.Length == 0)
            {
                return new PolishAttempt(true, string.Empty, null, false);
            }

            // 用户已经确认过、且没有新句子时，不再把手改内容送进模型。
            if (raw.Length == 0 && clean.Length > 0 && frozen.Length == 0)
            {
                return new PolishAttempt(true, clean, _confidence, false);
            }
        }

        PolishResult result;
        if (!_options.Enabled)
        {
            result = new PolishResult
            {
                Text = original,
                Mode = mode,
                Confidence = null,
                FellBackToOriginal = true,
            };
        }
        else
        {
            result = await _polish.PolishAsync(original, mode, ct).ConfigureAwait(false);
        }

        lock (_gate)
        {
            if (_editing || _frozen != frozen || _clean != clean || !HasPrefix(_raw, raw))
            {
                return new PolishAttempt(false, FinalUnlocked(), result.Confidence, true);
            }

            _frozen = result.Text;
            _clean = string.Empty;
            _confidence = result.Confidence;
            _lowConfidence = IsLow(result.Confidence);
            _raw.RemoveRange(0, raw.Length);
            return new PolishAttempt(true, FinalUnlocked(), result.Confidence, false);
        }
    }

    public string GetFinalText()
    {
        lock (_gate)
        {
            return FinalUnlocked();
        }
    }

    public async Task<FlushResult> FlushAsync(bool enterAfterwards, CancellationToken ct)
    {
        _ = enterAfterwards;
        var mode = ParseMode(_options.Mode);
        var attempt = await PolishAsync(mode, ct).ConfigureAwait(false);
        var text = attempt.Stale ? GetFinalText() : attempt.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return new FlushResult(false, false, string.Empty, attempt.Confidence, false);
        }

        return new FlushResult(true, false, text, attempt.Confidence, IsLow(attempt.Confidence));
    }

    public UndoResult? Undo()
    {
        lock (_gate)
        {
            if (_raw.Count > 0)
            {
                var last = _raw[^1];
                _raw.RemoveAt(_raw.Count - 1);
                return new UndoResult(last, last.Length);
            }

            if (_frozen.Length > 0)
            {
                var removed = _frozen;
                _frozen = string.Empty;
                _confidence = null;
                _lowConfidence = false;
                return new UndoResult(removed, removed.Length);
            }

            if (_clean.Length == 0)
            {
                return null;
            }

            var clean = _clean;
            _clean = string.Empty;
            return new UndoResult(clean, clean.Length);
        }
    }

    public bool DeleteLastCharacter()
    {
        lock (_gate)
        {
            if (_editing)
            {
                return false;
            }

            if (_raw.Count > 0)
            {
                var last = _raw[^1];
                var length = LastTextElementLength(last);
                _raw[^1] = last[..^length];
                if (_raw[^1].Length == 0)
                {
                    _raw.RemoveAt(_raw.Count - 1);
                }

                return true;
            }

            if (_clean.Length > 0)
            {
                _clean = _clean[..^LastTextElementLength(_clean)];
                return true;
            }

            if (_frozen.Length > 0)
            {
                _frozen = _frozen[..^LastTextElementLength(_frozen)];
                _confidence = null;
                _lowConfidence = false;
                return true;
            }

            return false;
        }
    }

    private static int LastTextElementLength(string text)
    {
        var start = StringInfo.ParseCombiningCharacters(text)[^1];
        return text.Length - start;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _raw.Clear();
            _frozen = string.Empty;
            _clean = string.Empty;
            _preview = TranscriptionPreview.None;
            _confidence = null;
            _lowConfidence = false;
        }
    }

    public void ReplaceAll(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            _frozen = text;
            _clean = string.Empty;
            _raw.Clear();
            _preview = TranscriptionPreview.None;
            _confidence = null;
            _lowConfidence = false;
        }
    }

    public IDisposable BeginEdit()
    {
        lock (_gate)
        {
            _editing = true;
            _editDepth++;
            return new TextBufferEdit(this, _raw.Count > 0);
        }
    }

    public PanelSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new PanelSnapshot
            {
                Frozen = _frozen,
                CleanText = _clean,
                RawPreview = string.Concat(_raw),
                PolishingMode = _options.Mode,
                IsLowConfidence = _lowConfidence,
                PreviewText = _preview.Text,
                IsPreviewing = !_preview.IsEmpty,
            };
        }
    }

    internal void CommitEdit(string text, bool resumePolish)
    {
        lock (_gate)
        {
            _clean = text ?? string.Empty;
            _frozen = string.Empty;
            _raw.Clear();
            _confidence = null;
            _lowConfidence = false;
            EndEdit();
        }

        if (resumePolish)
        {
            _ = PolishAsync(ParseMode(_options.Mode), CancellationToken.None);
        }
    }

    internal void CancelEdit()
    {
        lock (_gate)
        {
            EndEdit();
        }
    }

    private void EndEdit()
    {
        _editDepth = Math.Max(0, _editDepth - 1);
        _editing = _editDepth > 0;
    }

    private string FinalUnlocked() => _frozen + _clean + string.Concat(_raw);

    private bool IsLow(double? confidence) =>
        confidence is double value && value < _options.MinConfidence;

    private static bool HasPrefix(List<string> current, IReadOnlyList<string> snapshot)
    {
        if (current.Count < snapshot.Count)
        {
            return false;
        }

        for (var i = 0; i < snapshot.Count; i++)
        {
            if (!string.Equals(current[i], snapshot[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static PolishMode ParseMode(string? mode) =>
        Enum.TryParse<PolishMode>(mode, ignoreCase: true, out var parsed)
            ? parsed
            : PolishMode.Light;
}

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Hotwords;

public sealed partial class FileHotwordProvider
{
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

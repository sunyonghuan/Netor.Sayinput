namespace Netor.Sayinput.Domain.Logic;

/// <summary>偏置词优先级合成。纯函数，可单测（04 §2.5）。</summary>
public interface IBiasComposer
{
    /// <summary>
    /// 顺序为命令词、屏幕热词、静态术语、历史热词。
    /// 命令词允许超过总量上限；其余来源先吃份额，再吃剩余总量。
    /// </summary>
    IReadOnlyList<string> Compose(BiasInput input);
}

/// <summary>一次合成的输入。份额上限只约束对应来源。</summary>
public sealed record BiasInput(
    IReadOnlyList<string> CommandWords,
    IReadOnlyList<string> ScreenTerms,
    IReadOnlyList<string> StaticTerms,
    IReadOnlyList<string> HistoryTerms,
    int MaxTotal = 150,
    int MaxScreen = 20,
    int MaxStatic = 15);

/// <summary>按优先级去重并裁剪。重复词保留先出现的高优先级项。</summary>
public sealed class BiasComposer : IBiasComposer
{
    public IReadOnlyList<string> Compose(BiasInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        Add(result, seen, input.CommandWords, int.MaxValue);

        var room = Remaining(result.Count, input.MaxTotal);
        Add(result, seen, input.ScreenTerms, Math.Min(NonNegative(input.MaxScreen), room));

        room = Remaining(result.Count, input.MaxTotal);
        Add(result, seen, input.StaticTerms, Math.Min(NonNegative(input.MaxStatic), room));

        room = Remaining(result.Count, input.MaxTotal);
        Add(result, seen, input.HistoryTerms, room);
        return result;
    }

    private static void Add(
        List<string> result,
        HashSet<string> seen,
        IReadOnlyList<string>? terms,
        int limit)
    {
        if (terms is null || limit <= 0)
        {
            return;
        }

        var added = 0;
        foreach (var term in terms)
        {
            if (added >= limit)
            {
                return;
            }

            var text = term?.Trim();
            if (string.IsNullOrEmpty(text) || !seen.Add(text))
            {
                continue;
            }

            result.Add(text);
            added++;
        }
    }

    private static int Remaining(int count, int maxTotal) =>
        Math.Max(0, NonNegative(maxTotal) - count);

    private static int NonNegative(int value) => value < 0 ? 0 : value;
}

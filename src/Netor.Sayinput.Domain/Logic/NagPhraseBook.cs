using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>催办话术和应答词。应答词按包含匹配，休眠和退出仍按整句命令。</summary>
public static class NagPhraseBook
{
    public static readonly string[] Templates =
    [
        "提醒，{text}",
        "该{text}了。",
        "别忘了，{text}。",
        "{text}，时间到了哦。",
        "还在催你，{text}，回我一声就停。",
    ];

    /// <summary>旧版默认识别的应答词。短词用包含匹配，句子里带上也会停。</summary>
    public static readonly string[] AckWords =
    [
        "知道了",
        "听到了",
        "我知道",
        "别响了",
        "别念了",
        "别催了",
        "停一下",
        "不用了",
        "行行行",
        "好好好",
        "我来了",
        "起来了",
        "我起了",
        "收到",
        "好的",
        "好啦",
        "行了",
        "够了",
        "闭嘴",
        "知道",
        "嗯",
        "停",
    ];

    public static string Phrase(string? text, int round)
    {
        var body = string.IsNullOrWhiteSpace(text) ? "有一条提醒" : text.Trim();
        var template = Templates[Math.Abs(round) % Templates.Length];
        return template.Replace("{text}", body, StringComparison.Ordinal);
    }

    public static NagUtteranceKind Classify(string? text, CommandOptions? commands)
    {
        var normalized = CommandMatcher.Normalize(text);
        if (normalized.Length == 0)
        {
            return NagUtteranceKind.None;
        }

        if (commands is not null)
        {
            var command = CommandMatcher.Match(normalized, commands);
            if (command == VoiceCommand.Quit)
            {
                return NagUtteranceKind.Quit;
            }

            if (command == VoiceCommand.Sleep)
            {
                return NagUtteranceKind.Sleep;
            }
        }

        foreach (var word in AckWords)
        {
            if (word.Length > 0 && normalized.Contains(word, StringComparison.Ordinal))
            {
                return NagUtteranceKind.Acknowledge;
            }
        }

        return NagUtteranceKind.None;
    }
}

/// <summary>催办监听里一句话的归类。</summary>
public enum NagUtteranceKind
{
    /// <summary>忽略，不回填。</summary>
    None = 0,

    /// <summary>应答词，停止催办并确认提醒。</summary>
    Acknowledge,

    /// <summary>休眠词，停止催办但不确认。</summary>
    Sleep,

    /// <summary>退出词。</summary>
    Quit,
}

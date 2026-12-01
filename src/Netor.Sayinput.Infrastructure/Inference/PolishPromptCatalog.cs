using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>读取各人格 system 提示词。缺失或空白时告警并失败，不串用另一套提示词（07 §5.2、§5.3）。</summary>
internal sealed class PolishPromptCatalog
{
    private readonly string _directory;
    private readonly ILogger _logger;

    public PolishPromptCatalog(string directory, ILogger logger)
    {
        _directory = directory;
        _logger = logger;
    }

    public async Task<string> LoadAsync(PolishMode mode, CancellationToken ct)
    {
        var fileName = mode switch
        {
            PolishMode.Light => "basic_prompt.txt",
            PolishMode.Deep => "deep_prompt.txt",
            PolishMode.Mail => "mail_prompt.txt",
            PolishMode.GenZ => "genz_prompt.txt",
            PolishMode.Tech => "tech_prompt.txt",
            PolishMode.Spec => "spec_prompt.txt",
            PolishMode.Review => "review_prompt.txt",
            _ => throw new AsrInferenceException("未知的整理人格。"),
        };
        var path = Path.Combine(_directory, fileName);
        if (!File.Exists(path))
        {
            _logger.LogWarning("整理提示词缺失，本次不降级到其他人格：{File}", fileName);
            throw new AsrInferenceException("整理提示词文件缺失。");
        }

        var text = (await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)).Trim().TrimStart('\uFEFF');
        if (text.Length == 0)
        {
            _logger.LogWarning("整理提示词为空，本次不降级到其他人格：{File}", fileName);
            throw new AsrInferenceException("整理提示词文件为空。");
        }

        return text;
    }
}

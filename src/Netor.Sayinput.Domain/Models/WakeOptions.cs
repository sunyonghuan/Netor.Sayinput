namespace Netor.Sayinput.Domain.Models;

/// <summary>语音唤醒配置，对应 07 §2.2 的 wake 对象。</summary>
public sealed record WakeOptions
{
    public IReadOnlyList<string> Words { get; init; } = ["小咪"];
    public double Threshold { get; init; } = 0.12;
    public string TokensType { get; init; } = "phone+ppinyin";
    public string ModelDir { get; init; } = "kws-model";
    public int SleepAfterSeconds { get; init; } = 300;
}

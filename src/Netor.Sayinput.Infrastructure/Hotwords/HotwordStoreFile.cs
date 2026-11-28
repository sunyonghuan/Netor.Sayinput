namespace Netor.Sayinput.Infrastructure.Hotwords;

/// <summary>用户数据目录里的 hotwords.json。待整理文本只留到下一次休眠。</summary>
public sealed class HotwordStoreFile
{
    public List<string> Learned { get; set; } = [];

    public List<string> Pending { get; set; } = [];
}

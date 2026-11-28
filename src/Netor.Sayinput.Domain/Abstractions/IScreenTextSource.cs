namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>读取前台窗口可见文字。失败时返回空串，不得把原文写盘。</summary>
public interface IScreenTextSource
{
    /// <summary>最多访问 <paramref name="nodeCap"/> 个节点，结果不超过 <paramref name="maxChars"/> 个字符。</summary>
    string ReadForegroundText(int nodeCap, int maxChars);
}

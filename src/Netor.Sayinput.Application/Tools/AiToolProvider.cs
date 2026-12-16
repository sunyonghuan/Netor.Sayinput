namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// 按工具实例集合构造的来源：供容器中零散登记的 <see cref="IAiTool"/>（如 <c>AddAiTool</c> 适配器）汇总为一个来源。
/// </summary>
public sealed class AiToolProvider : IAiToolProvider
{
    /// <summary>
    /// 构造来源；集合在构造时物化为只读列表。
    /// </summary>
    /// <param name="tools">本来源的工具集合。</param>
    /// <exception cref="ArgumentNullException"><paramref name="tools"/> 为 null。</exception>
    public AiToolProvider(IEnumerable<IAiTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        Tools = tools.ToList().AsReadOnly();
    }

    /// <summary>本来源提供的工具。</summary>
    public IReadOnlyList<IAiTool> Tools { get; }
}
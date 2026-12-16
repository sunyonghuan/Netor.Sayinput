namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// 内置工具来源：当前只提供主程序内置的 <see cref="HangUpTool"/>（hang_up）。
/// </summary>
/// <remarks>
/// 构造时只持有 <see cref="HangUpTool"/> 实例；该实例的构造只保存回调、不解析编排器，
/// 编排器仍在回调内延迟解析（见组合根注释），因此本类不引入与编排器的循环依赖。
/// </remarks>
public sealed class BuiltinToolProvider : IAiToolProvider
{
    /// <summary>
    /// 构造内置工具来源。
    /// </summary>
    /// <param name="hangUpTool">内置 hang_up 工具单例。</param>
    /// <exception cref="ArgumentNullException"><paramref name="hangUpTool"/> 为 null。</exception>
    public BuiltinToolProvider(HangUpTool hangUpTool)
    {
        ArgumentNullException.ThrowIfNull(hangUpTool);
        Tools = new[] { (IAiTool)hangUpTool };
    }

    /// <summary>仅含 hang_up 的只读列表。</summary>
    public IReadOnlyList<IAiTool> Tools { get; }
}
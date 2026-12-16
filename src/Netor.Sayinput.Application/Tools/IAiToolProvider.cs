namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具来源契约：一个实现代表「本来源提供的全部工具」，注册表按来源汇总，不关心工具从哪里来。
/// </summary>
/// <remarks>
/// <para>
/// 当前只有内置实现 <see cref="BuiltinToolProvider"/>（仅 hang_up）。将来接入插件时，只需实现本接口并在组合根
/// 登记为 <see cref="IAiToolProvider"/>，<see cref="AiToolRegistry"/> 与调度层无需改动；
/// 各来源之间的重名仍由注册表统一拒绝。
/// </para>
/// <para>
/// 不做目录扫描与程序集加载：来源由组合根显式登记，不使用反射，兼容 Native AOT。
/// </para>
/// </remarks>
public interface IAiToolProvider
{
    /// <summary>本来源提供的工具；空列表合法。</summary>
    IReadOnlyList<IAiTool> Tools { get; }
}
// 测试夹具：把若干工具实例包装为一个 IAiToolProvider，便于直接构造 AiToolRegistry。
using Netor.Sayinput.Application.Tools;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>固定工具集合的来源。</summary>
public sealed class StaticToolProvider : IAiToolProvider
{
    public StaticToolProvider(params IAiTool[] tools) => Tools = tools;

    public IReadOnlyList<IAiTool> Tools { get; }
}
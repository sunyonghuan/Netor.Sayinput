using System.Diagnostics.CodeAnalysis;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具注册表：构造时物化工具列表并按名称建索引，供调度器查询描述与精确取工具。
/// </summary>
/// <remarks>
/// 名称按 <see cref="StringComparer.Ordinal"/> 精确匹配，重名立即拒绝注册；
/// 不做会话校验、去重与超时（属调度层职责），不扫描程序集、不使用反射。
/// </remarks>
public sealed class AiToolRegistry
{
    private readonly Dictionary<string, IAiTool> _byName;

    /// <summary>
    /// 用工具来源集合构造注册表；空集合合法（<see cref="Count"/> 为 0）。
    /// </summary>
    /// <param name="providers">已注册的工具来源集合；各来源的工具在此汇总。</param>
    /// <exception cref="InvalidOperationException">存在重名工具时抛出，消息包含冲突工具名。</exception>
    public AiToolRegistry(IEnumerable<IAiToolProvider> providers)
    {
        var list = providers.SelectMany(p => p.Tools).ToList();
        _byName = new Dictionary<string, IAiTool>(list.Count, StringComparer.Ordinal);
        foreach (var tool in list)
        {
            var name = tool.Descriptor.Name;
            if (!_byName.TryAdd(name, tool))
            {
                throw new InvalidOperationException($"AI 工具名称重复注册：{name}");
            }
        }

        Descriptors = list
            .Select(t => t.Descriptor)
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>全部工具描述，按名称 Ordinal 排序的稳定只读列表。</summary>
    public IReadOnlyList<AiToolDescriptor> Descriptors { get; }

    /// <summary>已注册工具数量。</summary>
    public int Count => _byName.Count;

    /// <summary>
    /// 按工具名 Ordinal 精确查找。
    /// </summary>
    /// <param name="name">工具名。</param>
    /// <param name="tool">命中时返回对应工具，未命中为 null。</param>
    /// <returns>是否找到。</returns>
    public bool TryGet(string name, [NotNullWhen(true)] out IAiTool? tool)
        => _byName.TryGetValue(name, out tool);
}
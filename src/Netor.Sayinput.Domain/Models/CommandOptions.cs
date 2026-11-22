namespace Netor.Sayinput.Domain.Models;

/// <summary>命令词配置，对应 07 §2.2 的 commands 对象。</summary>
public sealed record CommandOptions
{
    public IReadOnlyList<string> Send { get; init; } = ["发送", "提交"];
    public IReadOnlyList<string> ConfirmDialog { get; init; } = ["弹框确认", "确认弹框"];
    public IReadOnlyList<string> Undo { get; init; } = ["回退", "撤销"];
    public IReadOnlyList<string> Clear { get; init; } = ["清空", "清空重来"];
    public IReadOnlyList<string> Polish { get; init; } = ["整理", "文本整理", "立即整理"];
    public IReadOnlyList<string> Sleep { get; init; } = ["休眠", "睡觉"];
    public IReadOnlyList<string> Quit { get; init; } = ["退出", "关闭程序"];
    public IReadOnlyList<string> ToDictation { get; init; } = ["听写模式"];
}

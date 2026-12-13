namespace Netor.Sayinput.Domain.Models;

/// <summary>命令词配置，对应 07 §2.2 的 commands 对象。</summary>
public sealed record CommandOptions
{
    public IReadOnlyList<string> Send { get; init; } = ["发送", "提交"];
    public IReadOnlyList<string> ConfirmDialog { get; init; } = ["弹框确认", "确认弹框"];
    public IReadOnlyList<string> Undo { get; init; } = ["回退", "撤销"];
    public IReadOnlyList<string> Backspace { get; init; } = ["退格", "删除一个字", "删掉一个字"];
    public IReadOnlyList<string> Clear { get; init; } = ["清空", "清空重来", "清空重写"];
    public IReadOnlyList<string> Polish { get; init; } = ["整理", "文本整理", "立即整理"];
    public IReadOnlyList<string> Sleep { get; init; } = ["休眠", "睡觉", "退下"];
    public IReadOnlyList<string> CancelSession { get; init; } = ["取消", "停止说话", "不说了"];
    public IReadOnlyList<string> Quit { get; init; } = ["退出", "关闭程序"];
    public IReadOnlyList<string> ToDictation { get; init; } = ["听写模式"];
    /// <summary>整句说中即进入语音助理模式：与唤醒词进入助理是同一入口，不是听写命令。</summary>
    public IReadOnlyList<string> ToAssistant { get; init; } = ["助手模式", "助理模式"];
}

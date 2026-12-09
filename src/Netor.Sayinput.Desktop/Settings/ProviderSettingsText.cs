using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 供应商参数区的全部面向用户文案（AT-08：ViewModel 内不得出现中文字面量）。
/// 只放常量与格式化方法，不含逻辑。
/// </summary>
public static class ProviderSettingsText
{
    public const string NoSelection = "未选择语音供应商";

    public const string SelectionMissing = "所选供应商不可用或已移除，转写将回落到进程内推理。";

    public const string Unavailable = "不可用";

    public const string UnavailableSuffix = "（不可用）";

    public const string UnavailableFallback = "供应商不可用。";

    public const string DefaultsGenerated = "已按 manifest 默认值生成配置文件。";

    public const string ConfigSaved = "配置已保存。子进程将带新配置重启。";

    /// <summary>供应商下拉旁的提示：保存入口只有一个，选用也不再是单独动作。</summary>
    public const string SelectionHint = "选中后点页面底部「保存」生效。";

    /// <summary>助理关闭时选了实时供应商并保存：说明未保存的原因与保存条件。</summary>
    public const string RealtimeNeedsAssistant = "未保存：助理未开启，实时供应商选择不会生效。请先开启助理模式后再保存。";

    public const string WriteFailedGeneric = "配置写入失败。";

    public const string SubprocessReady = "子进程已带新配置就绪。";

    public const string UnknownReason = "原因未知";

    /// <summary>带 choices 的字段在未声明 label 时的拉取按钮说明（05 §5.5）。</summary>
    public const string FetchChoices = "从供应商拉取候选值";

    /// <summary>供应商下拉的显示文字。</summary>
    public static readonly Func<object?, string?> ChoiceText = static item =>
        item is ProviderChoice choice ? choice.DisplayName : "";

    /// <summary>字段选项下拉的显示文字。</summary>
    public static readonly Func<object?, string?> OptionText = static item =>
        item is ProviderEnumOption option ? option.Label : "";

    /// <summary>拉取候选值成功。参数：个数。</summary>
    public static string ChoicesFetched(int count) => "已取回 " + count + " 个候选值。";

    /// <summary>拉取候选值成功但结果为空。参数：字段标签。</summary>
    public static string ChoicesEmpty(string label) => "「" + label + "」未取回任何候选值。";

    public static string Used(string displayName) =>
        "已选用「" + displayName + "」，保存后转写走该供应商。";

    /// <summary>已选用但不可用。参数：显示名、原因。</summary>
    public static string UsedButUnavailable(string displayName, string? reason) =>
        "已选用「" + displayName + "」，但它当前不可用：" + (reason ?? Unavailable) + "。启用后转写会回落进程内。";

    /// <summary>写配置失败。参数：原因。</summary>
    public static string WriteFailed(string reason) => "写入配置失败：" + reason;

    /// <summary>配置文件损坏并重建。参数：备份路径。</summary>
    public static string ConfigReset(string? backupPath) =>
        "配置文件损坏，已备份为 " + (backupPath ?? "config.bad.json") + " 并以默认值重建。";

    /// <summary>读配置失败。参数：原因。</summary>
    public static string ReadFailed(string reason) => "读取供应商配置失败：" + reason;

    /// <summary>子进程重启后未就绪。参数：状态说明。</summary>
    public static string SubprocessNotReady(string? statusMessage) =>
        "子进程已重启，但未报告就绪：" + (statusMessage ?? UnknownReason);

    /// <summary>子进程重启失败。参数：原因。</summary>
    public static string SubprocessRestartFailed(string reason) => "子进程重启失败：" + reason;

    /// <summary>命令执行失败。参数：原因。</summary>
    public static string CommandFailed(string reason) => "命令执行失败：" + reason;

    /// <summary>下拉项里的「原因｜目录」。参数：原因、目录。</summary>
    public static string UnavailableDetail(string? reason, string directoryPath) =>
        (reason ?? Unavailable) + "｜" + directoryPath;
}

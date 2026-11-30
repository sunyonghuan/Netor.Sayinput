namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 窗口标题。全部以产品名 <c>Sayinput</c> 开头，任务栏、Alt+Tab 与窗口列表才能看出属于同一程序。
///
/// 放在 Shell 而不是各窗口的 XAML：标题是产品文案，不是单个窗口的布局细节；
/// 集中一处后架构测试可以一次断言「所有窗口标题都以 Sayinput 开头」，避免改名只改一半。
/// 与 <see cref="ShellPages"/> 同属文案汇总点，不进 ViewModel（AT-08 只允许 ViewModel/Service 里没有中文字面量）。
/// </summary>
public static class WindowTitles
{
    /// <summary>产品对外名。与 Desktop 的 AssemblyName 一致。</summary>
    public const string Product = "Sayinput";

    /// <summary>主窗口。</summary>
    public const string Main = Product;

    /// <summary>悬浮胶囊。不进任务栏，标题只用于无障碍与窗口枚举。</summary>
    public const string Overlay = Product;

    /// <summary>玻璃文本面板。</summary>
    public const string Panel = Product + " 面板";

    /// <summary>模态确认对话框。</summary>
    public const string Confirm = Product + " 确认";

    /// <summary>运行环境缺件提示。</summary>
    public const string RuntimeNotice = Product + " 运行环境";

    /// <summary>首启引导（独立窗口形态，当前启动路径改用主窗口内浮层）。</summary>
    public const string FirstRun = Product + " 引导";
}

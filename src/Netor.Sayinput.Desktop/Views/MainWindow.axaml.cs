using Avalonia.Controls;
using Avalonia.Interactivity;
using Netor.Sayinput.Desktop.Controls;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Views;

public partial class MainWindow : ArcWindow
{
    private SettingsViewModel? _settings;

    public MainWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
        DataContextChanged += (_, _) => BindSaveNotice();
    }

    /// <summary>
    /// 设置保存成功后弹 2 秒轻提示。订阅放在窗口里，
    /// ViewModel 就不必依赖 Arc 的 Toast API。
    /// </summary>
    private void BindSaveNotice()
    {
        if (_settings is not null)
        {
            _settings.SaveSucceeded -= OnSaveSucceeded;
        }

        _settings = (DataContext as ShellViewModel)?.Settings;
        if (_settings is not null)
        {
            _settings.SaveSucceeded += OnSaveSucceeded;
        }
    }

    private void OnSaveSucceeded(object? sender, EventArgs e) => SaveToast.Show(this);

    /// <summary>主窗口每次打开都会新建，关窗时解绑，免得设置页继续挂着已关闭的窗口。</summary>
    protected override void OnClosed(EventArgs e)
    {
        if (_settings is not null)
        {
            _settings.SaveSucceeded -= OnSaveSucceeded;
            _settings = null;
        }

        base.OnClosed(e);
    }

    private void Theme_Requested(object? sender, ThemeSwitcherChangeRequestedEventArgs e)
    {
        ThemeAppearance.Apply(e.Next == ThemeSwitcherAppearance.Dark);
        if (DataContext is ShellViewModel viewModel)
        {
            viewModel.NoteTheme(e.Next == ThemeSwitcherAppearance.Dark);
        }

        e.Handled = true;
    }

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel viewModel
            || sender is not Control control
            || control.Tag is not string text
            || !int.TryParse(text, out var index))
        {
            return;
        }

        viewModel.NavIndex = index;
        MarkNav(index);
        ScrollBodyToTop();
    }

    /// <summary>
    /// 切页后把正文回到顶部。必须等新页完成布局再改偏移：
    /// 立刻改会被上一页的实测高度夹住，偏移仍停在旧位置，看起来就是内容串位。
    /// </summary>
    private void ScrollBodyToTop()
    {
        void OnLaidOut(object? sender, EventArgs e)
        {
            BodyScroll.LayoutUpdated -= OnLaidOut;
            BodyScroll.Offset = default;
        }

        BodyScroll.LayoutUpdated += OnLaidOut;
    }

    private void MarkNav(int index)
    {
        ChoiceChip[] chips = [Nav0, Nav1, Nav2, Nav3, Nav4, Nav5, Nav6, Nav7, Nav8, Nav9, Nav10, Nav11];
        for (var i = 0; i < chips.Length; i++)
        {
            chips[i].IsChosen = i == index;
        }
    }
}

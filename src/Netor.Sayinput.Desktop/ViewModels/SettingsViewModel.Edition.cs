using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页的发行版标识部分。
/// <para>
/// 单独一个文件是为了守住「生产文件不超过 400 行」的约束，同时让「本次安装是哪一卷」
/// 这件事的判定只写一遍：编辑器把本地版装成线上版后，症状是「模型加载失败」，
/// 用户只能反复重装。页面上要先说清装的是哪一卷，再提示该选哪个引擎。
/// </para>
/// </summary>
public sealed partial class SettingsViewModel
{
    private EditionProfile _edition = new();

    private bool _hasLocalRuntime = true;

    /// <summary>构造期调用。运行期不会变：换卷必须重新解包安装。</summary>
    private void InitEdition(EditionProfile? edition, bool hasLocalRuntime)
    {
        _edition = edition ?? new EditionProfile();
        _hasLocalRuntime = hasLocalRuntime;
    }

    /// <summary>安装目录里有没有本地推理运行时（线上卷没有 runtimes/）。</summary>
    public bool HasLocalRuntime => _hasLocalRuntime;

    /// <summary>「本次安装：线上版（不含本地推理运行时）」。</summary>
    public string EditionText => SettingLabels.EditionLine(
        string.IsNullOrWhiteSpace(_edition.DisplayName)
            ? EditionNames.Display(_edition.NormalizedEdition)
            : _edition.DisplayName,
        _hasLocalRuntime);

    /// <summary>不含本地运行时（线上卷）时，右侧持续提醒改选哪个引擎。</summary>
    public bool ShowMissingRuntimeHint => !_hasLocalRuntime;

    public string MissingRuntimeHint => SettingLabels.EditionWithoutLocalRuntime;
}

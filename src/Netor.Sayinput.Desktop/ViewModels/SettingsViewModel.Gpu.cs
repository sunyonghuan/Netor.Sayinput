using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 设置页的显卡清单。
/// <para>
/// 与「输入设备」分开：那个是录音端点，这个是推理加速卡，两种枚举的降级语义完全不同。
/// 拆出来的另一个理由是主 ViewModel 顶到 400 行上限（架构测试会卡）。
/// </para>
/// <para>
/// 这段代码是「启动期就要往界面推通知」的典型：构造函数里发起后台枚举，回调回来时
/// UI 线程可能还没起，所以必须走 <see cref="UiDispatch"/>，不能裸调 <c>Dispatcher.UIThread</c>。
/// </para>
/// </summary>
public sealed partial class SettingsViewModel
{
    private IReadOnlyList<GpuDeviceInfo>? _inventory;

    /// <summary>按当前推理后端过滤后的显卡下拉项，首项是「后端默认设备」。</summary>
    public IReadOnlyList<GpuDeviceInfo> GpuDevices =>
        [new("", SettingLabels.BackendDefaultDevice, 0, Draft.AsrBackend), .. (_inventory ?? []).Where(d => d.Backend == Draft.AsrBackend)];

    /// <summary>显卡清单的旁注：未读完、为空、或逐行列型号。</summary>
    public string GpuInventoryText => _inventory is null ? SettingLabels.GpuInventoryLoading
        : _inventory.Count == 0 ? SettingLabels.GpuInventoryEmpty
        : string.Join(Environment.NewLine, _inventory.Select(static d => d.DisplayName));

    /// <summary>构造期调用一次：后台枚举，回 UI 线程刷新清单。</summary>
    private async Task RefreshInventoryAsync()
    {
        var devices = await Task.Run(LoadGpuDevices).ConfigureAwait(false);
        UiDispatch.Post(() =>
        {
            _inventory = devices;
            OnPropertyChanged(nameof(GpuDevices));
            OnPropertyChanged(nameof(GpuInventoryText));
        });
    }

    private IReadOnlyList<GpuDeviceInfo> LoadGpuDevices()
    {
        try
        {
            return _computeDevices.Enumerate();
        }
        catch
        {
            // 枚举失败不算错误：没有可加速的显卡就是空清单，界面显示「未探测到」。
            return [];
        }
    }
}

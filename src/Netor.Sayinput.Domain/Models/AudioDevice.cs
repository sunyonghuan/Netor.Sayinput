namespace Netor.Sayinput.Domain.Models;

/// <summary>输入设备描述，供设置页枚举（04 §2.2）。</summary>
public sealed record AudioDevice(string Id, string Name, bool IsDefault);

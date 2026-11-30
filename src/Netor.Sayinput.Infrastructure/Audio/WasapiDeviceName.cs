using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>从 WASAPI 属性库读取端点友好名。枚举本身只有 ID。</summary>
internal static class WasapiDeviceName
{
    public static string Read(nint device)
    {
        try
        {
            if (WasapiInterop.Device.OpenPropertyStore(device, 0, out var store) >= 0)
            {
                try
                {
                    var key = FriendlyName;
                    if (WasapiInterop.Properties.GetValue(store, key, out var value) >= 0)
                    {
                        try
                        {
                            var name = value.ReadString();
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                return name;
                            }
                        }
                        finally
                        {
                            WasapiInterop.ClearVariant(ref value);
                        }
                    }
                }
                finally
                {
                    WasapiInterop.Release(store);
                }
            }
        }
        catch (Exception)
        {
        }

        try
        {
            return WasapiInterop.Device.GetId(device) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static PropertyKey FriendlyName => new()
    {
        FormatId = WasapiInterop.PkeyFriendlyNameFormatId,
        PropertyId = WasapiInterop.PkeyFriendlyNameId,
    };
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    [FieldOffset(0)] public ushort VariantType;
    [FieldOffset(8)] public nint Pointer;

    public string? ReadString() => VariantType is 31 or 8 && Pointer != 0
        ? Marshal.PtrToStringUni(Pointer)
        : null;
}

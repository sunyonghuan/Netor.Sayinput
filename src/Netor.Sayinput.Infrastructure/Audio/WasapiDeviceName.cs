using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>从 WASAPI 属性库读取端点友好名。枚举本身只有 ID。</summary>
internal static class WasapiDeviceName
{
    public static string Read(IMMDevice device)
    {
        try
        {
            device.OpenPropertyStore(0, out var store);
            var key = FriendlyName;
            if (store.GetValue(ref key, out var value) >= 0)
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
                    PropVariantClear(ref value);
                }
            }
        }
        catch (Exception)
        {
        }

        try
        {
            return device.GetId();
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static PropertyKey FriendlyName => new()
    {
        FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        PropertyId = 14,
    };

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;
}

[StructLayout(LayoutKind.Explicit)]
internal struct PropVariant
{
    [FieldOffset(0)] public ushort VariantType;
    [FieldOffset(8)] public nint Pointer;

    public string? ReadString() => VariantType is 31 or 8 && Pointer != 0
        ? Marshal.PtrToStringUni(Pointer)
        : null;
}

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out uint count);
    void GetAt(uint index, out PropertyKey key);

    [PreserveSig]
    int GetValue(ref PropertyKey key, out PropVariant value);

    void SetValue(ref PropertyKey key, ref PropVariant value);
    void Commit();
}

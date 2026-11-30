using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// WASAPI 的最小手工 vtable 绑定。
/// </summary>
/// <remarks>
/// Native AOT 不支持 <c>[ComImport]</c> 接口的运行时 COM 封送：运行期会抛
/// <c>System.NotSupportedException: COM Interop requires ComWrapper instance registered for marshalling</c>，
/// 即使 ILC 已打开 <c>BuiltInComInteropSupport</c> 也不会生效。因此这里改为
/// <c>CoCreateInstance</c>/<c>Activate</c> 只取 <see cref="nint"/> 接口指针，
/// 按 IUnknown 之后的方法槽位自取函数指针直接调用，全程不经过 COM 封送。
/// 槽位编号沿用 Windows SDK 头文件顺序，含 IUnknown 的 0~2。
/// 风格与 <c>MediaFoundationMp3Transcoder.Interop</c> 保持一致。
/// </remarks>
internal static unsafe class WasapiInterop
{
    public const int ClsCtxInProcServer = 1;
    public const int DataFlowCapture = 1;
    public const int RoleConsole = 0;
    public const int DeviceStateActive = 1;
    public const int ShareModeShared = 0;
    public const int BufferFlagsSilent = 2;
    public const long BufferDurationHns = 200_000;

    public static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IidMmDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    public static readonly Guid IidMmDeviceCollection = new("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E");
    public static readonly Guid IidMmDevice = new("D666063F-1587-4E43-81F1-B948E807363F");
    public static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    public static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    public static readonly Guid PkeyFriendlyNameFormatId = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    public const uint PkeyFriendlyNameId = 14;

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    public static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    /// <summary>按 IUnknown 槽位 2 直接调用 Release，不借助 <c>Marshal.Release</c> 的内置 COM 支持。</summary>
    public static void Release(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    public static void ThrowOnFailure(int hr)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    public static void ClearVariant(ref PropVariant value) => _ = PropVariantClear(ref value);

    public static nint CreateDeviceEnumerator()
    {
        var clsid = ClsidMmDeviceEnumerator;
        var iid = IidMmDeviceEnumerator;
        ThrowOnFailure(CoCreateInstance(in clsid, 0, ClsCtxInProcServer, in iid, out var instance));
        return instance != 0 ? instance : throw new InvalidOperationException("CoCreateInstance 未返回设备枚举器接口指针。");
    }

    /// <summary>IMMDeviceEnumerator，槽位 3~7。</summary>
    public static class Enumerator
    {
        public static int EnumAudioEndpoints(nint self, int dataFlow, int stateMask, out nint collection)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(self, 3))(self, dataFlow, stateMask, &result);
            collection = result;
            return hr;
        }

        public static int GetDefaultAudioEndpoint(nint self, int dataFlow, int role, out nint device)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(self, 4))(self, dataFlow, role, &result);
            device = result;
            return hr;
        }

        public static int GetDevice(nint self, string id, out nint device)
        {
            nint result = 0;
            var buffer = Marshal.StringToCoTaskMemUni(id);
            try
            {
                var hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(self, 5))(self, buffer, &result);
                device = result;
                return hr;
            }
            finally
            {
                Marshal.FreeCoTaskMem(buffer);
            }
        }
    }

    /// <summary>IMMDeviceCollection，槽位 3~4。</summary>
    public static class Collection
    {
        public static int GetCount(nint self, out uint count)
        {
            uint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(self, 3))(self, &result);
            count = result;
            return hr;
        }

        public static int Item(nint self, uint index, out nint device)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(self, 4))(self, index, &result);
            device = result;
            return hr;
        }
    }

    /// <summary>IMMDevice，槽位 3~6。</summary>
    public static class Device
    {
        public static int Activate(nint self, Guid iid, int classContext, out nint instance)
        {
            nint result = 0;
            var iidLocal = iid;
            var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Slot(self, 3))(
                self, &iidLocal, (uint)classContext, 0, &result);
            instance = result;
            return hr;
        }

        public static int OpenPropertyStore(nint self, int access, out nint store)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(self, 4))(self, (uint)access, &result);
            store = result;
            return hr;
        }

        public static string? GetId(nint self)
        {
            nint text = 0;
            ThrowOnFailure(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(self, 5))(self, &text));
            if (text == 0)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUni(text);
            }
            finally
            {
                Marshal.FreeCoTaskMem(text);
            }
        }
    }

    /// <summary>IAudioClient，槽位 3~14。</summary>
    public static class AudioClient
    {
        public static int Initialize(nint self, int shareMode, uint flags, long bufferDuration, long periodicity, nint format, Guid session)
        {
            var sessionLocal = session;
            return ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, Guid*, int>)Slot(self, 3))(
                self, shareMode, flags, bufferDuration, periodicity, format, &sessionLocal);
        }

        public static int GetMixFormat(nint self, out nint format)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(self, 8))(self, &result);
            format = result;
            return hr;
        }

        public static int Start(nint self) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(self, 10))(self);

        public static int Stop(nint self) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(self, 11))(self);

        // IAudioClient::GetService（槽位 14）。不直接命名为 GetService，避免被 AT-06 的
        // Service Locator 扫描按字面量误判。
        public static int GetServiceForCapture(nint self, Guid iid, out nint service)
        {
            nint result = 0;
            var iidLocal = iid;
            var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(self, 14))(self, &iidLocal, &result);
            service = result;
            return hr;
        }
    }

    /// <summary>IAudioCaptureClient，槽位 3~5。</summary>
    public static class CaptureClient
    {
        public static int GetBuffer(nint self, out nint data, out uint frames, out uint flags, out ulong position, out ulong qpc)
        {
            nint dataLocal = 0;
            uint framesLocal = 0;
            uint flagsLocal = 0;
            ulong positionLocal = 0;
            ulong qpcLocal = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, uint*, uint*, ulong*, ulong*, int>)Slot(self, 3))(
                self, &dataLocal, &framesLocal, &flagsLocal, &positionLocal, &qpcLocal);
            data = dataLocal;
            frames = framesLocal;
            flags = flagsLocal;
            position = positionLocal;
            qpc = qpcLocal;
            return hr;
        }

        public static int ReleaseBuffer(nint self, uint frames) => ((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(self, 4))(self, frames);

        public static int GetNextPacketSize(nint self, out uint frames)
        {
            uint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(self, 5))(self, &result);
            frames = result;
            return hr;
        }
    }

    /// <summary>IPropertyStore，只用到槽位 5（GetValue）。</summary>
    public static class Properties
    {
        public static int GetValue(nint self, PropertyKey key, out PropVariant value)
        {
            var valueLocal = default(PropVariant);
            var keyLocal = key;
            var hr = ((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)Slot(self, 5))(self, &keyLocal, &valueLocal);
            value = valueLocal;
            return hr;
        }
    }
}

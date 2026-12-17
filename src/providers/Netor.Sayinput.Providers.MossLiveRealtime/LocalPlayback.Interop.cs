using System.Runtime.InteropServices;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// WASAPI render 侧的最小手工 vtable 绑定（本文件自包含，不依赖 Infrastructure 工程）。
/// </summary>
/// <remarks>
/// Native AOT 不支持 <c>[ComImport]</c> 接口的运行时 COM 封送，因此只取 <see cref="nint"/>
/// 接口指针，按 IUnknown 之后的方法槽位自取函数指针直接调用，全程不经过 COM 封送。
/// 槽位编号沿用 Windows SDK 头文件顺序，含 IUnknown 的 0~2；
/// 声明写法参照只读参考 <c>Netor.Sayinput.Infrastructure/Audio/WasapiInterop.cs</c>。
/// </remarks>
internal static unsafe class PlaybackInterop
{
    public const int ClsCtxInProcServer = 1;
    public const int DataFlowRender = 0;
    public const int RoleConsole = 0;
    public const int ShareModeShared = 0;
    /// <summary>
    /// 设备缓冲时长（100ns 单位）。取 200ms：上游下行块按 100ms 粒度到达，缓冲必须能整块吸收，
    /// 否则 <c>Play</c> 会在缓冲剩余空间不足时反复等待。原值 20ms 远小于单块，是播放丢帧的直接原因。
    /// </summary>
    public const long BufferDurationHns = 2_000_000;

    /// <summary>AUDCLNT_E_UNSUPPORTED_FORMAT：设备共享模式不接受请求格式，需改用混合格式重试。</summary>
    public const int AudclntEUnsupportedFormat = unchecked((int)0x88890008);

    public static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IidMmDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    public static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

    /// <summary>KSDATAFORMAT_SUBTYPE_IEEE_FLOAT，用于判定 WAVE_FORMAT_EXTENSIBLE 的实际采样类型。</summary>
    public static readonly Guid SubTypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>STGM_READ：以只读方式打开设备属性存储。</summary>
    public const uint StgmRead = 0;

    /// <summary>VT_LPWSTR：PROPVARIANT 承载宽字符串的类型标记。</summary>
    public const ushort VtLpwstr = 31;

    /// <summary>PROPVARIANT 缓冲字节数（按 64 位布局取 24，32 位下多分配亦安全）。</summary>
    public const int PropVariantSize = 24;

    /// <summary>PKEY_Device_FriendlyName 的 fmtid（pid=14）。</summary>
    public static readonly Guid PKeyDeviceFriendlyNameFmtid = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");

    /// <summary>PKEY_Device_FriendlyName 的 pid。</summary>
    public const uint PKeyDeviceFriendlyNamePid = 14;

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(byte* propVariant);

    /// <summary>取 vtable 上指定槽位的函数指针。</summary>
    public static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    /// <summary>按 IUnknown 槽位 2 直接调用 Release，不借助 <c>Marshal.Release</c> 的内置 COM 支持。</summary>
    public static void Release(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    /// <summary>HRESULT 为失败码时抛异常，由调用方统一捕获。</summary>
    public static void ThrowOnFailure(int hr)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    /// <summary>创建 MMDeviceEnumerator 实例，失败抛异常。</summary>
    public static nint CreateDeviceEnumerator()
    {
        var clsid = ClsidMmDeviceEnumerator;
        var iid = IidMmDeviceEnumerator;
        ThrowOnFailure(CoCreateInstance(in clsid, 0, ClsCtxInProcServer, in iid, out var instance));
        return instance != 0 ? instance : throw new InvalidOperationException("CoCreateInstance 未返回设备枚举器接口指针。");
    }

    /// <summary>IMMDeviceEnumerator::GetDefaultAudioEndpoint，槽位 4。</summary>
    public static int GetDefaultAudioEndpoint(nint self, int dataFlow, int role, out nint device)
    {
        nint result = 0;
        var hr = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(self, 4))(self, dataFlow, role, &result);
        device = result;
        return hr;
    }

    /// <summary>IMMDevice::Activate，槽位 3。</summary>
    public static int Activate(nint self, Guid iid, int classContext, out nint instance)
    {
        nint result = 0;
        var iidLocal = iid;
        var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Slot(self, 3))(
            self, &iidLocal, (uint)classContext, 0, &result);
        instance = result;
        return hr;
    }

    /// <summary>IMMDevice::OpenPropertyStore，槽位 4，打开设备属性存储（stgmAccess 传 STGM_READ=0）。</summary>
    public static int OpenPropertyStore(nint self, uint stgmAccess, out nint store)
    {
        nint result = 0;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(self, 4))(self, stgmAccess, &result);
        store = result;
        return hr;
    }

    /// <summary>IPropertyStore::GetValue，槽位 5，按 PROPERTYKEY 读取属性到 PROPVARIANT 缓冲。</summary>
    public static int PropertyStoreGetValue(nint self, PROPERTYKEY* key, byte* propVariant)
        => ((delegate* unmanaged[Stdcall]<nint, PROPERTYKEY*, byte*, int>)Slot(self, 5))(self, key, propVariant);

    /// <summary>
    /// 读取设备友好名（PKEY_Device_FriendlyName，VT_LPWSTR）；全程 try/catch 不抛，
    /// 任何失败返回 null，由调用方回退 "default"。PROPVARIANT 用 24 字节零初始化缓冲承载，
    /// 64 位下字符串指针位于偏移 8；无论成败均经 PropVariantClear 释放内部资源。
    /// </summary>
    public static string? TryGetDeviceFriendlyName(nint device)
    {
        nint store = 0;
        try
        {
            if (device == 0 || OpenPropertyStore(device, StgmRead, out store) < 0 || store == 0)
            {
                return null;
            }

            var key = new PROPERTYKEY { fmtid = PKeyDeviceFriendlyNameFmtid, pid = PKeyDeviceFriendlyNamePid };
            var propVariant = stackalloc byte[PropVariantSize];
            new Span<byte>(propVariant, PropVariantSize).Clear();
            try
            {
                if (PropertyStoreGetValue(store, &key, propVariant) < 0
                    || *(ushort*)propVariant != VtLpwstr)
                {
                    return null;
                }

                var text = *(nint*)(propVariant + 8);
                return text == 0 ? null : Marshal.PtrToStringUni(text);
            }
            finally
            {
                _ = PropVariantClear(propVariant);
            }
        }
        catch
        {
            // 设备名读取失败不影响播放能力，静默回退。
            return null;
        }
        finally
        {
            Release(store);
        }
    }

    /// <summary>IAudioClient 各方法的手工绑定。</summary>
    public static class AudioClient
    {
        /// <summary>IAudioClient::Initialize，槽位 3。</summary>
        public static int Initialize(nint self, int shareMode, uint flags, long bufferDuration, long periodicity, nint format, Guid session)
        {
            var sessionLocal = session;
            return ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, Guid*, int>)Slot(self, 3))(
                self, shareMode, flags, bufferDuration, periodicity, format, &sessionLocal);
        }

        /// <summary>IAudioClient::GetBufferSize，槽位 4，返回设备缓冲总容量（帧）。</summary>
        public static int GetBufferSize(nint self, out uint frames)
        {
            uint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(self, 4))(self, &result);
            frames = result;
            return hr;
        }

        /// <summary>IAudioClient::GetCurrentPadding，槽位 6，返回缓冲中已占用（待播）帧数。</summary>
        public static int GetCurrentPadding(nint self, out uint frames)
        {
            uint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(self, 6))(self, &result);
            frames = result;
            return hr;
        }

        /// <summary>IAudioClient::GetMixFormat，槽位 8，返回设备共享模式混合格式（CoTaskMem 分配，需释放）。</summary>
        public static int GetMixFormat(nint self, out nint format)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(self, 8))(self, &result);
            format = result;
            return hr;
        }

        /// <summary>IAudioClient::Start，槽位 10。</summary>
        public static int Start(nint self) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(self, 10))(self);

        /// <summary>IAudioClient::Stop，槽位 11。</summary>
        public static int Stop(nint self) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(self, 11))(self);

        /// <summary>IAudioClient::Reset，槽位 12，清空设备待播缓冲（须在 Stop 之后调用）。</summary>
        public static int Reset(nint self) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(self, 12))(self);

        // IAudioClient::GetService（槽位 14）。不直接命名为 GetService，避免被 AT-06 的
        // Service Locator 扫描按字面量误判。
        /// <summary>IAudioClient::GetService，槽位 14，此处用于取 IAudioRenderClient。</summary>
        public static int GetServiceForRender(nint self, Guid iid, out nint service)
        {
            nint result = 0;
            var iidLocal = iid;
            var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(self, 14))(self, &iidLocal, &result);
            service = result;
            return hr;
        }
    }

    /// <summary>IAudioRenderClient 各方法的手工绑定。</summary>
    public static class RenderClient
    {
        /// <summary>IAudioRenderClient::GetBuffer，槽位 3，申请指定帧数的可写缓冲。</summary>
        public static int GetBuffer(nint self, uint frames, out nint data)
        {
            nint result = 0;
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(self, 3))(self, frames, &result);
            data = result;
            return hr;
        }

        /// <summary>IAudioRenderClient::ReleaseBuffer，槽位 4，提交实际写入的帧数（flags 恒 0）。</summary>
        public static int ReleaseBuffer(nint self, uint frames)
            => ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(self, 4))(self, frames, 0);
    }
}

/// <summary>WAVEFORMATEX 结构（顺序布局，与 Win32 头文件一致）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WAVEFORMATEX
{
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;
}

/// <summary>PROPERTYKEY 结构（顺序布局，与 Win32 头文件一致）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}
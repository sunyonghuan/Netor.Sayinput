using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Speech;

internal sealed unsafe partial class MediaFoundationMp3Transcoder
{
    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfplat.dll")] private static extern int MFCreateMFByteStreamOnStream(nint stream, out nint bytes);
    [DllImport("mfreadwrite.dll")] private static extern int MFCreateSourceReaderFromByteStream(nint bytes, nint attributes, out nint reader);
    [DllImport("shlwapi.dll")] private static extern nint SHCreateMemStream(byte* bytes, uint length);

    private static nint CreateByteStream(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* data = bytes)
        {
            var stream = SHCreateMemStream(data, (uint)bytes.Length);
            if (stream == 0) throw new OutOfMemoryException();
            try
            {
                Marshal.ThrowExceptionForHR(MFCreateMFByteStreamOnStream(stream, out var result));
                return result;
            }
            finally { Release(stream); }
        }
    }

    private static void Release(nint value)
    {
        if (value != 0) Marshal.Release(value);
    }

    // Windows SDK vtable indices include the three IUnknown entries.
    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];
    private static int SetGuid(nint type, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(type, 24))(type, &key, &value);
    private static int SetUInt32(nint type, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(type, 21))(type, &key, value);
    private static int GetGuid(nint type, Guid key, out Guid value)
    {
        fixed (Guid* dst = &value)
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(type, 10))(type, &key, dst);
    }
    private static int GetUInt32(nint type, Guid key, out uint value)
    {
        fixed (uint* dst = &value)
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(type, 7))(type, &key, dst);
    }
    private static int SetCurrentMediaType(nint reader, uint index, nint type) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Slot(reader, 7))(reader, index, 0, type);
    private static int GetCurrentMediaType(nint reader, uint index, out nint type)
    {
        fixed (nint* dst = &type)
            return ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(reader, 6))(reader, index, dst);
    }
    private static int ReadSample(nint reader, uint stream, out uint flags, out nint sample)
    {
        uint actual; long timestamp;
        fixed (uint* f = &flags)
        fixed (nint* s = &sample)
            return ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Slot(reader, 9))(reader, stream, 0, &actual, f, &timestamp, s);
    }
    private static int ConvertToContiguousBuffer(nint sample, out nint buffer)
    {
        fixed (nint* dst = &buffer)
            return ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(sample, 41))(sample, dst);
    }
    private static int Lock(nint buffer, out nint data, out uint capacity, out uint length)
    {
        fixed (nint* d = &data)
        fixed (uint* c = &capacity, l = &length)
            return ((delegate* unmanaged[Stdcall]<nint, nint*, uint*, uint*, int>)Slot(buffer, 3))(buffer, d, c, l);
    }
    private static int Unlock(nint buffer) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, 4))(buffer);
}

using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Storage;

internal sealed class StudioPackageStore
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "data");
    public static string FileName => Path.Combine(Folder, "studio.json");
    private byte[]? _lastRead;

    public PackageCodec.Decoded Read()
    {
        var bytes = ReadBytes();
        var decoded = PackageCodec.Decode(bytes);
        _lastRead = bytes;
        return decoded;
    }

    private static byte[] ReadBytes()
    {
        using var file = File.OpenRead(FileName);
        PackageRules.Require(file.Length <= PackageCodec.MaxBytes, "studio.json > 4 MiB");
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    public bool NeedsConfirmation() => File.Exists(FileName) &&
        (_lastRead is null || new FileInfo(FileName).Length != _lastRead.Length || !_lastRead.AsSpan().SequenceEqual(ReadBytes()));

    public void Save(StudioPackage pack, bool force)
    {
        byte[] data = PackageCodec.Encode(pack);
        Directory.CreateDirectory(Folder);
        string staging = Path.Combine(Folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(true);
            }
            if (!File.Exists(FileName)) File.Move(staging, FileName);
            else
            {
                if (!force && NeedsConfirmation()) throw new IOException("studio.json: changed on disk");
                string backup = force ? $"{FileName}.{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.bak" : FileName + ".bak";
                File.Replace(staging, FileName, backup);
            }
            _lastRead = data;
        }
        finally
        {
            File.Delete(staging);
        }
    }
}

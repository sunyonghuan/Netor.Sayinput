using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Unicode;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;

namespace Netor.Model3D.DreamStudio.Storage;

internal static class ReferenceShapePresetStore
{
    private const string Suffix = ".shape.json";
    private const int Version = 1;
    private const int MaxBytes = 16 * 1024;
    private const int HashLength = SHA256.HashSizeInBytes * 2;

    // 快照内的字典只读。包括打开文件、刷盘和重命名在内的同步操作都不占用界面线程。
    public static Task SaveAsAsync(string path, string sourceSha256, Character actor, CancellationToken token,
        bool overwrite = true) =>
        Task.Run(() =>
        {
            string target = LocalPath(path);
            var preset = new ReferenceShapePreset(Version, sourceSha256, actor.Body ?? []);
            Validate(preset, sourceSha256);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(preset, ReferenceShapePresetJsonContext.Strict.ReferenceShapePreset);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("预设超过 16 KiB。");
            WriteAtomic(target, bytes, token, overwrite);
        }, token);

    public static Task<Character> LoadAsync(string path, string sourceSha256, Character actor, CancellationToken token) =>
        Task.Run(() =>
        {
            string target = LocalPath(path);
            using var file = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = file.Length;
            if (length is <= 0 or > MaxBytes) throw new InvalidDataException("预设文件为空或超过 16 KiB。");
            byte[] bytes = new byte[length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new InvalidDataException("读取时预设被修改，请重试。");
            var preset = Decode(bytes);
            Validate(preset, sourceSha256);
            token.ThrowIfCancellationRequested();
            return actor with { Body = preset.Parameters.Count == 0 ? null : preset.Parameters };
        }, token);

    private static ReferenceShapePreset Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        if (!Utf8.IsValid(bytes)) throw new InvalidDataException("请使用 UTF-8 格式的预设。");
        try
        {
            return JsonSerializer.Deserialize(bytes, ReferenceShapePresetJsonContext.Strict.ReferenceShapePreset)
                ?? throw new InvalidDataException("预设内容为空。");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("预设格式不正确，请检查文件。", ex);
        }
    }

    private static void Validate(ReferenceShapePreset preset, string sourceSha256)
    {
        if (preset.Version != Version) throw new InvalidDataException("不支持此预设版本。");
        if (sourceSha256 is not { Length: HashLength } || !sourceSha256.All(char.IsAsciiHexDigit) ||
            !string.Equals(preset.SourceSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("预设与当前模型不匹配，请打开保存时使用的 OBJ。");
        if (preset.Parameters is null) throw new InvalidDataException("预设没有参数。");
        foreach (var (key, value) in preset.Parameters)
        {
            if (!ReferenceMeshShape.Supports(key) || !BodyCatalog.TryGet(key, out var spec) ||
                !double.IsFinite(value) || value < spec.Min || value > spec.Max)
                throw new InvalidDataException("预设中包含未支持的参数或超出范围的数值。");
        }
    }

    private static string LocalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string name = Path.GetFileName(fullPath);
        if (!name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(name[..^Suffix.Length]) ||
            name.Contains(':') || path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(fullPath)!).DriveType == DriveType.Network))
            throw new InvalidDataException("请使用本地 .shape.json 文件。");

        // 工作包按 *.json 扫描这三个目录，预设即使另起文件名也不应进入资源目录。
        var directory = new DirectoryInfo(Path.GetDirectoryName(fullPath)!);
        if (string.Equals(directory.Parent?.Name, "catalog", StringComparison.OrdinalIgnoreCase) &&
            (directory.Name.Equals("parts", StringComparison.OrdinalIgnoreCase) ||
             directory.Name.Equals("outfits", StringComparison.OrdinalIgnoreCase) ||
             directory.Name.Equals("clips", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请将调参预设放在角色资源目录之外。");
        if (new FileInfo(fullPath).LinkTarget is not null) throw new InvalidDataException("请选择常规文件。");
        return fullPath;
    }

    private static void WriteAtomic(string target, byte[] bytes, CancellationToken token, bool overwrite)
    {
        token.ThrowIfCancellationRequested();
        string staging = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            // 重命名是提交点。此后不能再将已成功写入的操作报告为取消。
            token.ThrowIfCancellationRequested();
            File.Move(staging, target, overwrite);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }
}

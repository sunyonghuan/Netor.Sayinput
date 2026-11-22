using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// 原子写入（07 §3.1）：写临时文件 → fsync → 替换，替换前保留最近一份 .bak。
/// 编码由调用方指定（配置为 UTF-8 无 BOM）。
/// </summary>
public static class AtomicFileWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteAllText(string path, string content)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tmp = fullPath + ".tmp";
        var backup = fullPath + ".bak";

        File.WriteAllText(tmp, content, Utf8NoBom);

        // fsync：把临时文件数据刷到磁盘，再原子替换。
        using (var stream = new FileStream(tmp, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(fullPath))
        {
            File.Move(fullPath, backup, overwrite: true);
        }

        File.Move(tmp, fullPath, overwrite: true);
    }

    public static async Task WriteAllTextAsync(string path, string content, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tmp = fullPath + ".tmp";
        var backup = fullPath + ".bak";

        await File.WriteAllTextAsync(tmp, content, Utf8NoBom, ct).ConfigureAwait(false);

        await using (var stream = new FileStream(tmp, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(fullPath))
        {
            File.Move(fullPath, backup, overwrite: true);
        }

        File.Move(tmp, fullPath, overwrite: true);
    }
}

using TKCode.Arc.Graphics3D;
using TKCode.Arc.Graphics3D.Rhi;

namespace Netor.Model3D.DreamStudio.Rendering;

/// <summary>
/// 贴图诊断记录，用于向调用方或界面反馈贴图校验与加载失败原因，不抛出未捕获异常。
/// </summary>
internal sealed record TextureDiagnostic(string TextureId, string FileName, string Reason);

/// <summary>
/// 按 11 §6 契约管理工作区 textures/ 目录下的 PNG 贴图：懒加载、缓存、规格校验与统一释放。
/// 仅使用引擎内置 <see cref="Png"/> 解码，零第三方依赖，完全兼容 Native AOT。
/// </summary>
internal sealed class TextureStore : IDisposable
{
    /// <summary>单张贴图文件大小上限（1.5 MiB）。</summary>
    public const long MaxFileBytes = 1_572_864; // 1.5 * 1024 * 1024

    /// <summary>目录内允许的贴图总数上限。</summary>
    public const int MaxTextureCount = 12;

    /// <summary>贴图 id 长度上限。</summary>
    public const int MaxIdLength = 40;

    /// <summary>允许的贴图边长上限。</summary>
    public const int MaxDimension = 2048;

    private static readonly int[] AllowedDimensions = [512, 1024, 2048];

    private readonly string? _texturesDirectory;
    private readonly Dictionary<string, Texture> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _memorySources = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly List<TextureDiagnostic> _diagnostics = [];
    private bool _directoryCountChecked;
    private bool _directoryCountExceeded;
    private bool _disposed;

    /// <summary>
    /// 使用指定贴图目录初始化；目录可为空或尚未创建（此时缺图返回 null，不中断渲染）。
    /// </summary>
    public TextureStore(string? texturesDirectory = null)
    {
        _texturesDirectory = string.IsNullOrWhiteSpace(texturesDirectory) ? null : texturesDirectory;
    }

    /// <summary>当前绑定的贴图目录路径（可能为 null）。</summary>
    public string? TexturesDirectory => _texturesDirectory;

    // 仅工作区预览适用，显式注册的内存贴图和独立包读取始终保留原图。
    internal bool UseWorkspaceSkin { get; init; }

    /// <summary>累计产生的校验与解码诊断信息。</summary>
    public IReadOnlyList<TextureDiagnostic> Diagnostics => _diagnostics;

    /// <summary>已成功加载并缓存的贴图数量。</summary>
    public int LoadedCount => _cache.Count;

    /// <summary>是否已释放。</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// 校验贴图 id 是否符合 11 §6 命名规范：小写字母、数字、下划线，长度 1..40。
    /// </summary>
    public static bool IsValidId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength) return false;
        foreach (char c in id)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// 判断边长是否为契约允许值（512 / 1024 / 2048）。
    /// </summary>
    public static bool IsAllowedDimension(int size) =>
        size is 512 or 1024 or 2048;

    /// <summary>
    /// 按 id 懒加载并缓存贴图。
    /// 优先查找已注册的内存字节源，其次读取 <c>&lt;texturesDirectory&gt;/&lt;id&gt;.png</c>。
    /// 缺图返回 null 且不记错；非法命名/目录超限/大小超限/非 PNG/尺寸非法时记录诊断并返回 null。
    /// </summary>
    public Texture? Get(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!IsValidId(id))
        {
            AddDiagnostic(id ?? string.Empty, FormatFileName(id), $"贴图 id 不合法：仅允许小写字母、数字、下划线且长度 1..{MaxIdLength}");
            return null;
        }

        if (_cache.TryGetValue(id, out var cached)) return cached;
        if (_failed.Contains(id)) return null;

        if (_memorySources.TryGetValue(id, out var memBytes))
        {
            return LoadFromBytesInternal(id, $"{id}.png", memBytes);
        }

        if (_texturesDirectory is null || !Directory.Exists(_texturesDirectory))
        {
            return null;
        }

        if (!CheckDirectoryCountLimit(id))
        {
            return null;
        }

        string fileName = $"{id}.png";
        string fullPath = Path.Combine(_texturesDirectory, fileName);
        if (!File.Exists(fullPath))
        {
            return null;
        }

        if (_cache.Count >= MaxTextureCount)
        {
            AddDiagnostic(id, fileName, $"已加载贴图数量达到上限 {MaxTextureCount} 张");
            _failed.Add(id);
            return null;
        }

        byte[] data;
        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length > MaxFileBytes)
            {
                AddDiagnostic(id, fileName, $"文件大小 {info.Length} 字节超过上限 {MaxFileBytes} 字节（1.5 MiB）");
                _failed.Add(id);
                return null;
            }
            data = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddDiagnostic(id, fileName, $"读取贴图文件失败：{ex.Message}");
            _failed.Add(id);
            return null;
        }

        if (UseWorkspaceSkin && id == "skin" && DefaultSkin.IsLegacySeed(data))
            data = DefaultSkin.Png ?? data;
        return LoadFromBytesInternal(id, fileName, data);
    }

    /// <summary>
    /// 从内存 PNG 字节加载并缓存贴图（供导出包再导入预览或程序化底图复用）。
    /// 同 id 已缓存时直接返回已有实例；校验失败时记录诊断并返回 null，不抛未捕获异常。
    /// </summary>
    public Texture? LoadFromBytes(string id, ReadOnlySpan<byte> pngBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string fileName = FormatFileName(id);
        if (!IsValidId(id))
        {
            AddDiagnostic(id ?? string.Empty, fileName, $"贴图 id 不合法：仅允许小写字母、数字、下划线且长度 1..{MaxIdLength}");
            return null;
        }

        if (_cache.TryGetValue(id, out var cached)) return cached;

        if (_cache.Count >= MaxTextureCount)
        {
            AddDiagnostic(id, fileName, $"贴图数量已达到上限 {MaxTextureCount} 张");
            _failed.Add(id);
            return null;
        }

        return LoadFromBytesInternal(id, fileName, pngBytes);
    }

    /// <summary>
    /// 预先登记内存 PNG 字节，等待后续 <see cref="Get(string)"/> 按需懒加载（如导入预览场景）。
    /// 返回是否登记成功；超 12 张或 id 非法时记录诊断并返回 false。
    /// </summary>
    public bool RegisterMemoryPng(string id, byte[] pngBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string fileName = FormatFileName(id);
        if (!IsValidId(id))
        {
            AddDiagnostic(id ?? string.Empty, fileName, $"贴图 id 不合法：仅允许小写字母、数字、下划线且长度 1..{MaxIdLength}");
            return false;
        }

        if (pngBytes is null || pngBytes.Length == 0)
        {
            AddDiagnostic(id, fileName, "PNG 数据为空");
            return false;
        }

        if (!_memorySources.ContainsKey(id) && _memorySources.Count >= MaxTextureCount)
        {
            AddDiagnostic(id, fileName, $"内存贴图总数超过上限 {MaxTextureCount} 张");
            return false;
        }

        _memorySources[id] = pngBytes;
        _failed.Remove(id);
        return true;
    }

    /// <summary>
    /// 主动扫描目录并校验所有 PNG 文件总数是否超限（供导入/加载前预检）。
    /// </summary>
    public bool ValidateDirectoryQuota()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_texturesDirectory is null || !Directory.Exists(_texturesDirectory))
        {
            return true;
        }

        return CheckDirectoryCountLimit(string.Empty);
    }

    /// <summary>清空已记录的诊断信息。</summary>
    public void ClearDiagnostics() => _diagnostics.Clear();

    private bool CheckDirectoryCountLimit(string requestingId)
    {
        if (_directoryCountChecked)
        {
            if (_directoryCountExceeded && !string.IsNullOrEmpty(requestingId))
            {
                AddDiagnostic(requestingId, $"{requestingId}.png", $"贴图目录内 PNG 数量超过上限 {MaxTextureCount} 张");
                _failed.Add(requestingId);
            }
            return !_directoryCountExceeded;
        }

        _directoryCountChecked = true;
        try
        {
            int count = Directory.EnumerateFiles(_texturesDirectory!, "*.png", SearchOption.TopDirectoryOnly).Count();
            if (count > MaxTextureCount)
            {
                _directoryCountExceeded = true;
                string fileName = string.IsNullOrEmpty(requestingId) ? _texturesDirectory! : $"{requestingId}.png";
                AddDiagnostic(requestingId, fileName, $"贴图目录内存在 {count} 张 PNG，超过上限 {MaxTextureCount} 张");
                if (!string.IsNullOrEmpty(requestingId)) _failed.Add(requestingId);
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string fileName = string.IsNullOrEmpty(requestingId) ? _texturesDirectory! : $"{requestingId}.png";
            AddDiagnostic(requestingId, fileName, $"扫描贴图目录失败：{ex.Message}");
            if (!string.IsNullOrEmpty(requestingId)) _failed.Add(requestingId);
            return false;
        }

        return true;
    }

    private Texture? LoadFromBytesInternal(string id, string fileName, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            AddDiagnostic(id, fileName, "文件为空，不是有效的 PNG 图像");
            _failed.Add(id);
            return null;
        }

        if (data.Length > MaxFileBytes)
        {
            AddDiagnostic(id, fileName, $"数据大小 {data.Length} 字节超过上限 {MaxFileBytes} 字节（1.5 MiB）");
            _failed.Add(id);
            return null;
        }

        if (!Png.IsPng(data))
        {
            AddDiagnostic(id, fileName, "文件头校验失败，不是有效的 PNG 格式");
            _failed.Add(id);
            return null;
        }

        TextureImage image;
        try
        {
            image = Png.Decode(data);
        }
        catch (Exception ex)
        {
            AddDiagnostic(id, fileName, $"PNG 解码失败（文件可能损坏）：{ex.Message}");
            _failed.Add(id);
            return null;
        }

        if (image.Width > MaxDimension || image.Height > MaxDimension)
        {
            AddDiagnostic(id, fileName, $"贴图尺寸 {image.Width}x{image.Height} 超过上限 {MaxDimension}x{MaxDimension}");
            _failed.Add(id);
            return null;
        }

        if (image.Width != image.Height || !IsAllowedDimension(image.Width))
        {
            AddDiagnostic(
                id,
                fileName,
                $"贴图尺寸 {image.Width}x{image.Height} 不符合契约要求（须为 {string.Join('/', AllowedDimensions)} 正方形）");
            _failed.Add(id);
            return null;
        }

        var texture = new Texture(image, TextureColorSpace.Srgb)
        {
            Name = id,
            // 11 §5：v = 0 对应图像底行，FlipY = true 与引擎 UV 约定对齐
            FlipY = true,
            WrapU = TextureWrap.ClampToEdge,
            WrapV = TextureWrap.ClampToEdge,
            GenerateMipmaps = true,
        };

        _cache.Add(id, texture);
        return texture;
    }

    private void AddDiagnostic(string id, string fileName, string reason) =>
        _diagnostics.Add(new TextureDiagnostic(id, fileName, reason));

    private static string FormatFileName(string? id) =>
        string.IsNullOrEmpty(id) ? "<empty>.png" : $"{id}.png";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var texture in _cache.Values)
        {
            if (!texture.IsDisposed)
            {
                texture.Dispose();
            }
        }
        _cache.Clear();
        _memorySources.Clear();
        _failed.Clear();
    }
}

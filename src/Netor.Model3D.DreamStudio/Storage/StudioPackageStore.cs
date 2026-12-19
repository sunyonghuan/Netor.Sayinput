using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;

namespace Netor.Model3D.DreamStudio.Storage;

internal sealed class StudioPackageStore
{
    public const int MaxCatalogPartFiles = 500;
    public const int MaxCatalogOutfitFiles = 200;
    public const int MaxCatalogClipFiles = 200;
    public const int MaxCatalogFileBytes = 256 * 1024;

    public static string DefaultFolder => Path.Combine(AppContext.BaseDirectory, "data");

    public string Folder { get; private set; }
    public string FileName => Path.Combine(Folder, "studio.json");
    public string BodyFileName => Path.Combine(Folder, "body.json");
    public BodyProfile CurrentBody { get; private set; } = BodyProfile.Defaults();
    public string DisplayName
    {
        get
        {
            string trimmed = Path.TrimEndingDirectorySeparator(Folder);
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
    }

    public string CatalogFolder => Path.Combine(Folder, "catalog");
    public string TexturesFolder => Path.Combine(Folder, "textures");
    public string ExportsFolder => Path.Combine(Folder, "exports");

    public IReadOnlyList<string> LastWarnings => _lastWarnings;

    private byte[]? _lastRead;
    private string[] _lastWarnings = [];

    public StudioPackageStore(string? initialFolder = null)
    {
        string target = string.IsNullOrWhiteSpace(initialFolder) ? DefaultFolder : initialFolder;
        Folder = NormalizeFolder(target);
    }

    public bool EnsureDefaultWorkspaceSeeded()
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Folder, NormalizeFolder(DefaultFolder), comparison))
            return false;
        return EnsureWorkspaceSeeded(PackageCodec.Defaults());
    }

    public bool EnsureWorkspaceSeeded(StudioPackage seed)
    {
        PackageRules.Validate(seed);

        string partsDir = Path.Combine(CatalogFolder, "parts");
        string outfitsDir = Path.Combine(CatalogFolder, "outfits");
        string clipsDir = Path.Combine(CatalogFolder, "clips");

        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(partsDir);
        Directory.CreateDirectory(outfitsDir);
        Directory.CreateDirectory(clipsDir);
        Directory.CreateDirectory(TexturesFolder);
        Directory.CreateDirectory(ExportsFolder);

        bool wroteAny = false;
        if (SeedDefaultSkinTexture()) wroteAny = true;
        if (Folder == NormalizeFolder(DefaultFolder))
        {
            int count = Directory.EnumerateFiles(TexturesFolder, "*.png").Count();
            foreach (string id in new[] { "eye", "brow", "brow_lash", "lip", "skin_blush", "nostril_detail" })
            {
                if (count >= TextureStore.MaxTextureCount) break;
                string path = Path.Combine(TexturesFolder, id + ".png");
                if (File.Exists(path)) continue;
                using var source = typeof(StudioPackageStore).Assembly.GetManifestResourceStream($"DreamStudio.{id}.png");
                if (source is null) continue;
                using var bytes = new MemoryStream();
                source.CopyTo(bytes);
                if (!WriteAtomicIfMissing(path, bytes.ToArray())) continue;
                wroteAny = true;
                count++;
            }
        }

        if (!File.Exists(FileName))
        {
            byte[] data = PackageCodec.Encode(seed);
            if (WriteAtomicIfMissing(FileName, data))
                wroteAny = true;
        }

        if (!File.Exists(BodyFileName))
        {
            byte[] bodyData = JsonSerializer.SerializeToUtf8Bytes(BodyProfile.Defaults(), StudioJsonContext.Strict.BodyProfile);
            if (WriteAtomicIfMissing(BodyFileName, bodyData))
                wroteAny = true;
        }

        if (SeedCatalogEntries(partsDir, seed.Parts, p => p.Id, StudioJsonContext.Strict.Part))
            wroteAny = true;
        if (SeedCatalogEntries(outfitsDir, seed.Outfits, o => o.Id, StudioJsonContext.Strict.Outfit))
            wroteAny = true;
        if (SeedCatalogEntries(clipsDir, seed.Clips, c => c.Id, StudioJsonContext.Strict.Clip))
            wroteAny = true;

        return wroteAny;
    }


    private bool SeedDefaultSkinTexture()
    {
        string skin = Path.Combine(TexturesFolder, "skin.png");
        if (File.Exists(skin) || Directory.EnumerateFiles(TexturesFolder, "*.png")
            .Take(TextureStore.MaxTextureCount).Count() >= TextureStore.MaxTextureCount) return false;
        return DefaultSkin.Png is { } png && WriteAtomicIfMissing(skin, png);
    }

    public PackageCodec.Decoded Read()
    {
        var (decoded, bytes, body, warnings) = ReadFromFolder(Folder);
        _lastRead = bytes;
        CurrentBody = body;
        _lastWarnings = warnings;
        return decoded;
    }

    public PackageCodec.Decoded SwitchFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            throw new DirectoryNotFoundException("工作区文件夹路径不能为空");
        string normalized = NormalizeFolder(folder);
        if (!Directory.Exists(normalized))
            throw new DirectoryNotFoundException($"文件夹不存在：{normalized}");

        var (decoded, bytes, body, warnings) = ReadFromFolder(normalized);
        Folder = normalized;
        _lastRead = bytes;
        CurrentBody = body;
        _lastWarnings = warnings;
        return decoded;
    }

    public BodyProfile ReadBody(string folder)
    {
        var warnings = new List<string>();
        return ReadBody(folder, warnings);
    }

    private static BodyProfile ReadBody(string folder, List<string> warnings)
    {
        string bodyFile = Path.Combine(folder, "body.json");
        if (!File.Exists(bodyFile))
            return BodyProfile.Defaults();

        try
        {
            byte[] raw = ReadCatalogBytes(bodyFile);
            ReadOnlySpan<byte> span = raw;
            if (span.StartsWith("\uFEFF"u8))
                span = span[3..];
            BodyProfile? parsed = JsonSerializer.Deserialize(span, StudioJsonContext.Strict.BodyProfile);
            if (parsed is null)
                throw new InvalidDataException("JSON 为 null");
            BodyProfile.Validate(parsed);
            return parsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            warnings.Add($"body.json: {ex.Message}");
            return BodyProfile.Defaults();
        }
    }

    private static (PackageCodec.Decoded Decoded, byte[] StudioBytes, BodyProfile Body, string[] Warnings) ReadFromFolder(string folder)
    {
        string studioFile = Path.Combine(folder, "studio.json");
        var bytes = ReadBytes(studioFile);
        var decoded = PackageCodec.Decode(bytes);

        string catalogRoot = Path.Combine(folder, "catalog");
        var warnings = new List<string>();

        BodyProfile body = ReadBody(folder, warnings);

        var catalogParts = LoadCatalogEntries(
            Path.Combine(catalogRoot, "parts"), "catalog/parts", MaxCatalogPartFiles,
            StudioJsonContext.Strict.Part, p => p.Id, ValidateCatalogPart, warnings);

        var mergedParts = MergeById(decoded.Package.Parts, catalogParts, p => p.Id);

        var catalogOutfits = LoadCatalogEntries(
            Path.Combine(catalogRoot, "outfits"), "catalog/outfits", MaxCatalogOutfitFiles,
            StudioJsonContext.Strict.Outfit, o => o.Id,
            o => ValidateCatalogOutfit(o, mergedParts), warnings);

        var catalogClips = LoadCatalogEntries(
            Path.Combine(catalogRoot, "clips"), "catalog/clips", MaxCatalogClipFiles,
            StudioJsonContext.Strict.Clip, c => c.Id, ValidateCatalogClip, warnings);

        if (catalogParts.Count == 0 && catalogOutfits.Count == 0 && catalogClips.Count == 0)
            return (decoded, bytes, body, [.. warnings]);

        var mergedOutfits = MergeById(decoded.Package.Outfits, catalogOutfits, o => o.Id);
        var mergedClips = MergeById(decoded.Package.Clips, catalogClips, c => c.Id);

        var mergedPackage = decoded.Package with
        {
            Parts = mergedParts,
            Outfits = mergedOutfits,
            Clips = mergedClips
        };
        PackageRules.Validate(mergedPackage);
        return (decoded with { Package = mergedPackage }, bytes, body, [.. warnings]);
    }

    private static bool SeedCatalogEntries<T>(string directory, T[] items, Func<T, string> getId, JsonTypeInfo<T> typeInfo)
    {
        if (items.Length == 0 || HasJsonFiles(directory))
            return false;

        bool wroteAny = false;
        foreach (var item in items)
        {
            string id = getId(item);
            if (!IsSafeFileStem(id))
                throw new InvalidDataException($"catalog id 含非法路径字符：{id}");

            string path = Path.Combine(directory, $"{id}.json");
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(item, typeInfo);
            if (WriteAtomicIfMissing(path, data))
                wroteAny = true;
        }
        return wroteAny;
    }

    private static bool HasJsonFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return false;
        using var enumerator = Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly).GetEnumerator();
        return enumerator.MoveNext();
    }

    private static bool IsSafeFileStem(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80 || id is "." or "..")
            return false;
        if (id.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            return false;
        if (id.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (char ch in id)
        {
            if (char.IsControl(ch))
                return false;
        }
        return true;
    }

    private static bool WriteAtomicIfMissing(string targetPath, byte[] data)
    {
        if (File.Exists(targetPath))
            return false;

        string dir = Path.GetDirectoryName(targetPath)!;
        string staging = Path.Combine(dir, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(true);
            }
            if (File.Exists(targetPath))
                return false;
            File.Move(staging, targetPath);
            return true;
        }
        catch (IOException) when (File.Exists(targetPath))
        {
            return false;
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }

    private static List<T> LoadCatalogEntries<T>(
        string directory,
        string displayPrefix,
        int maxFiles,
        JsonTypeInfo<T> typeInfo,
        Func<T, string> getId,
        Action<T> validate,
        List<string> warnings) where T : class
    {
        var results = new List<T>();
        if (!Directory.Exists(directory))
            return results;

        string[] files = Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly);
        Array.Sort(files, static (a, b) => string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));

        int limit = Math.Min(files.Length, maxFiles);
        if (files.Length > maxFiles)
            warnings.Add($"{displayPrefix}: 文件数 {files.Length} 超出上限 {maxFiles}，已忽略多余 {files.Length - maxFiles} 个文件");

        var parsed = new List<(string RelPath, string Id, T Item)>(limit);
        var idFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        for (int i = 0; i < limit; i++)
        {
            string filePath = files[i];
            string relPath = $"{displayPrefix}/{Path.GetFileName(filePath)}";
            try
            {
                byte[] raw = ReadCatalogBytes(filePath);
                ReadOnlySpan<byte> span = raw;
                if (span.StartsWith("\uFEFF"u8))
                    span = span[3..];
                T? item = JsonSerializer.Deserialize(span, typeInfo);
                if (item is null)
                    throw new InvalidDataException("JSON 为 null");

                validate(item);
                string id = getId(item);
                parsed.Add((relPath, id, item));
                if (!idFiles.TryGetValue(id, out var list))
                {
                    list = [];
                    idFiles[id] = list;
                }
                list.Add(relPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                warnings.Add($"{relPath}: {ex.Message}");
            }
        }

        var duplicatedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, relPaths) in idFiles)
        {
            if (relPaths.Count > 1)
            {
                duplicatedIds.Add(id);
                warnings.Add($"{string.Join(" 与 ", relPaths)} 重复声明 id \"{id}\"，已跳过");
            }
        }

        foreach (var (_, id, item) in parsed)
        {
            if (!duplicatedIds.Contains(id))
                results.Add(item);
        }

        return results;
    }

    private static byte[] ReadCatalogBytes(string path)
    {
        using var file = File.OpenRead(path);
        PackageRules.Require(file.Length <= MaxCatalogFileBytes, $"fileSize > {MaxCatalogFileBytes}");
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static void ValidateCatalogPart(Part part)
    {
        PackageRules.Require(!string.IsNullOrWhiteSpace(part.Id) && part.Id.Length <= 80 && !part.Id.Any(char.IsControl), $"id: {part.Id}");
        PackageRules.Require(ValidCatalogName(part.Name), "name");
        PackageRules.Require(part.Slots is { Length: > 0 } && Wardrobe.Supports(part), $"slots / shape: {part.Shape}");
        PackageRules.Require(part.Color is { Length: 7 } && part.Color[0] == '#' && part.Color.Skip(1).All(char.IsAsciiHexDigit), "color");
        PackageRules.Require(part.Width is null || part.Shape == "sleeve" && part.Width is >= .20 and <= .75, "width");
        PackageRules.Require(part.Pleats is null || part.Shape is "pleatedSkirt" or "shortSkirt" or "dress" && part.Pleats is >= 4 and <= 32, "pleats");
    }

    private static void ValidateCatalogOutfit(Outfit outfit, Part[] availableParts)
    {
        PackageRules.Require(!string.IsNullOrWhiteSpace(outfit.Id) && outfit.Id.Length <= 80 && !outfit.Id.Any(char.IsControl), $"id: {outfit.Id}");
        PackageRules.Require(ValidCatalogName(outfit.Name), "name");
        PackageRules.Require(outfit.Wear is not null, "wear");
        Wardrobe.Bind(availableParts, outfit.Wear!, "wear");
    }

    private static void ValidateCatalogClip(Clip clip)
    {
        PackageRules.Require(!string.IsNullOrWhiteSpace(clip.Id) && clip.Id.Length <= 80 && !clip.Id.Any(char.IsControl), $"id: {clip.Id}");
        PackageRules.Require(clip.Tracks is not null, "tracks");
        PackageRules.ValidateClip(clip);
    }

    private static bool ValidCatalogName(string? name) => name == null ||
        name.Length <= 80 && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);

    private static T[] MergeById<T>(T[] baseItems, List<T> overrides, Func<T, string> getId)
    {
        if (overrides.Count == 0)
            return baseItems;

        var list = new List<T>(baseItems.Length + overrides.Count);
        var indexById = new Dictionary<string, int>(baseItems.Length + overrides.Count, StringComparer.Ordinal);

        for (int i = 0; i < baseItems.Length; i++)
        {
            list.Add(baseItems[i]);
            indexById[getId(baseItems[i])] = i;
        }

        foreach (var item in overrides)
        {
            string id = getId(item);
            if (indexById.TryGetValue(id, out int existingIndex))
                list[existingIndex] = item;
            else
            {
                indexById[id] = list.Count;
                list.Add(item);
            }
        }

        return [.. list];
    }

    private static string NormalizeFolder(string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    private static byte[] ReadBytes(string path)
    {
        using var file = File.OpenRead(path);
        PackageRules.Require(file.Length <= PackageCodec.MaxBytes, "studio.json > 4 MiB");
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    public bool NeedsConfirmation() => File.Exists(FileName) &&
        (_lastRead is null || new FileInfo(FileName).Length != _lastRead.Length || !_lastRead.AsSpan().SequenceEqual(ReadBytes(FileName)));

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
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }
}

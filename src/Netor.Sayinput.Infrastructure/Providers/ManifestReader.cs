using System.Text.Json;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 只做「文件 → 原始 JSON 模型 → 领域描述符」，**不做规则判定**（05 §8 由 ManifestValidator 负责）。
/// 严格 JSON：不允许注释、尾随逗号、命名浮点字面量；UTF-8 无 BOM。
/// </summary>
public sealed class ManifestReader : IManifestSource
{
    public ManifestReader(string speechsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(speechsRoot);
        SpeechsRoot = Path.GetFullPath(speechsRoot);
    }

    public string SpeechsRoot { get; }

    /// <summary>枚举 <c>speechs/</c> 下的 provider 子目录；不存在或不可读时返回空列表。</summary>
    public IReadOnlyList<string> EnumerateProviderDirectories()
    {
        if (!Directory.Exists(SpeechsRoot))
        {
            return [];
        }

        try
        {
            return Directory
                .EnumerateDirectories(SpeechsRoot)
                .OrderBy(d => d, StringComparer.Ordinal)
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>读取并解析指定目录下的 manifest；不判定可用性，只报告能否解析。</summary>
    public ManifestReadResult Read(string providerDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerDirectory);

        var path = Path.Combine(providerDirectory, ProviderManifest.FileName);
        if (!File.Exists(path))
        {
            return ManifestReadResult.Failure("manifest.json 不存在");
        }

        string json;
        try
        {
            json = DecodeUtf8WithoutBom(File.ReadAllBytes(path));
        }
        catch (IOException ex)
        {
            // 含 BOM 时 DecodeUtf8WithoutBom 抛 IOException，这里统一成可读原因。
            return ManifestReadResult.Failure($"manifest.json 读取失败：{ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return ManifestReadResult.Failure($"manifest.json 无权读取：{ex.Message}");
        }

        return Parse(json, providerDirectory);
    }

    /// <summary>解析 manifest 文本。供测试直接注入字符串。</summary>
    public ManifestReadResult Parse(string json, string providerDirectory)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerDirectory);

        ManifestJson? model;
        try
        {
            model = JsonSerializer.Deserialize(json, ProviderJsonContext.Default.ManifestJson);
        }
        catch (JsonException ex)
        {
            return ManifestReadResult.Failure($"manifest.json 格式错误：{ex.Message}");
        }

        if (model is null)
        {
            return ManifestReadResult.Failure("manifest.json 内容为空");
        }

        return ManifestReadResult.Success(ToDescriptor(model, providerDirectory));
    }

    /// <summary>
    /// UTF-8 无 BOM 严格解码（05 §1）：带 BOM 视为格式错误；
    /// 用 <c>throwOnInvalidBytes</c> 让非法字节抛，而不是替换成 U+FFFD 后静默通过。
    /// </summary>
    private static string DecodeUtf8WithoutBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            throw new IOException("manifest.json 含 UTF-8 BOM，契约要求无 BOM");
        }

        return new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(bytes);
    }

    private static ProviderDescriptor ToDescriptor(ManifestJson model, string providerDirectory)
    {
        return new ProviderDescriptor
        {
            Id = model.Id ?? string.Empty,
            Name = model.Name ?? string.Empty,
            Description = model.Description,
            Version = model.Version ?? string.Empty,
            ManifestVersion = model.ManifestVersion,
            Slot = ProviderSlotNames.Parse(model.Slot),
            DirectoryPath = Path.GetFullPath(providerDirectory),
            Runtimes = ToRuntimes(model.Runtimes),
            Capabilities = ToCapabilities(model.Capabilities),
            Fields = ManifestMapper.ToFields(model.Fields),
            Commands = ManifestMapper.ToCommands(model.Commands),
            ExtensionData = model.ExtensionData ?? new Dictionary<string, JsonElement>(),
        };
    }

    private static IReadOnlyList<ProviderRuntimeEntry> ToRuntimes(List<ManifestRuntimeJson>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        return items
            .Select(item => new ProviderRuntimeEntry
            {
                Rid = item.Rid ?? string.Empty,
                Entry = item.Entry ?? string.Empty,
            })
            .ToArray();
    }

    private static ProviderCapabilities ToCapabilities(ManifestCapabilitiesJson? json)
    {
        if (json is null)
        {
            return new ProviderCapabilities();
        }

        return new ProviderCapabilities
        {
            Partial = PartialModes.Parse(json.Partial),
            Streaming = json.Streaming ?? true,
            Audio = new ProviderAudioFormat
            {
                SampleRate = json.Audio?.SampleRate ?? ProviderAudioFormat.DefaultSampleRate,
                Channels = json.Audio?.Channels ?? ProviderAudioFormat.DefaultChannels,
                ChunkMs = json.Audio?.ChunkMs ?? ProviderAudioFormat.DefaultChunkMs,
            },
            Languages = json.Languages is { Count: > 0 } languages
                ? languages
                : [ProviderAudioFormat.DefaultLanguage],
        };
    }
}

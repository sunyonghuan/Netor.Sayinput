using System.Text;
using System.Text.RegularExpressions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// manifest 校验的**唯一规则源**（05 §8 规则 1–15）。运行期 <c>ProviderRegistry</c>、
/// 构建期一致性测试与发布脚本共用同一份判定，不各自实现一套。
/// 不抛异常、不写日志，只返回违规项；空集合表示通过。
/// </summary>
public sealed partial class ManifestValidator
{
    /// <summary>面向用户的固定文案（05 §8 表格）。测试逐条比对，不得随手改。</summary>
    public static class Messages
    {
        public const string InvalidJson = "manifest.json 格式错误";
        public const string UnsupportedVersion = "manifest 版本过高，请升级主程序";
        public const string IdMismatch = "id 与目录名不一致";
        public const string IdDuplicated = "id 与其他供应商重复";
        public const string RuntimesInvalid = "runtimes 无效";
        public const string EntryOutOfRange = "入口路径越界";
        public const string CapabilitiesIncomplete = "capabilities 声明不完整";
        public const string FieldInvalid = "字段声明无效";
        public const string FieldConstraintsInvalid = "字段约束无效";
        public const string CommandInvalid = "命令声明无效";
        public const string UnsupportedRuntime = "不支持当前系统";
        public const string ExecutableMissing = "缺少可执行文件";
        public const string NotAot = "入口不是 Native AOT 产物";
        public const string ArtifactOutOfRange = "产物包含其他 RID 或越界文件";
    }

    /// <summary>规则号与 05 §8 表格逐条对应。</summary>
    public static class Rules
    {
        public const int Json = 1;
        public const int Version = 2;
        public const int Id = 3;
        public const int IdUnique = 4;
        public const int Runtimes = 5;
        public const int Entry = 6;
        public const int Capabilities = 8;
        public const int Fields = 9;
        public const int FieldConstraints = 10;
        public const int Commands = 11;
        public const int CurrentRuntime = 12;
        public const int Executable = 13;
        public const int Aot = 14;
        public const int ReleaseArtifacts = 15;
    }

    [GeneratedRegex(ProviderManifest.IdPattern, RegexOptions.CultureInvariant)]
    private static partial Regex IdRegex();

    [GeneratedRegex(ProviderManifest.FieldKeyPattern, RegexOptions.CultureInvariant)]
    private static partial Regex FieldKeyRegex();

    [GeneratedRegex(ProviderManifest.CommandNamePattern, RegexOptions.CultureInvariant)]
    private static partial Regex CommandNameRegex();

    /// <summary>逐条执行规则，返回全部违规项。多条规则同时失败时全部列出，不只报第一条。</summary>
    public IReadOnlyList<ManifestViolation> Validate(ManifestValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 规则 1：解析失败即唯一结论，后续规则无输入可判。
        if (request.Descriptor is null)
        {
            return [Violate(Rules.Json, Messages.InvalidJson, request.ReadError)];
        }

        var provider = request.Descriptor;
        var violations = new List<ManifestViolation>();

        CheckVersion(provider, violations);
        CheckIdentity(provider, request, violations);
        var validRuntimes = CheckRuntimes(provider, request, violations);
        CheckCapabilities(provider, violations);
        ManifestFieldRules.CheckFields(provider.Fields, provider.Commands, violations);
        CheckCommands(provider, violations);
        CheckCurrentRuntime(provider, request, validRuntimes, violations);

        return violations;
    }

    /// <summary>规则 2：结构版本不得高于主程序支持的最高版本。</summary>
    private static void CheckVersion(ProviderDescriptor provider, List<ManifestViolation> violations)
    {
        if (provider.ManifestVersion > ProviderManifest.SupportedVersion)
        {
            violations.Add(Violate(Rules.Version, Messages.UnsupportedVersion, $"manifestVersion={provider.ManifestVersion}"));
        }
    }

    /// <summary>规则 3 / 4：id 格式、与目录名一致、全局唯一；同时校验展示字段长度。</summary>
    private static void CheckIdentity(
        ProviderDescriptor provider,
        ManifestValidationRequest request,
        List<ManifestViolation> violations)
    {
        if (!IdRegex().IsMatch(provider.Id))
        {
            violations.Add(Violate(Rules.Id, Messages.IdMismatch, $"id=\"{provider.Id}\" 不符合命名规则"));
            return;
        }

        if (!string.Equals(provider.Id, request.DirectoryName, StringComparison.Ordinal))
        {
            violations.Add(Violate(Rules.Id, Messages.IdMismatch, $"id={provider.Id}，目录={request.DirectoryName}"));
        }

        // 规则 4：ExistingIds 是「其他 provider 已占用的 id」集合，由调用方排除自身；
        // 这里只做序数比较，不能用 ReferenceEquals 排除（string 是值语义）。
        var duplicated = request.ExistingIds
            .Count(id => string.Equals(id, provider.Id, StringComparison.Ordinal));

        if (duplicated > 0)
        {
            violations.Add(Violate(Rules.IdUnique, Messages.IdDuplicated, $"id={provider.Id}"));
        }

        if (string.IsNullOrWhiteSpace(provider.Name) || provider.Name.Length > ProviderManifest.MaxNameLength)
        {
            violations.Add(Violate(Rules.Id, Messages.IdMismatch, $"name 缺失或超过 {ProviderManifest.MaxNameLength} 字符"));
        }

        if (provider.Description is { Length: > ProviderManifest.MaxDescriptionLength })
        {
            violations.Add(Violate(
                Rules.Id,
                Messages.IdMismatch,
                $"description 超过 {ProviderManifest.MaxDescriptionLength} 字符"));
        }

        if (string.IsNullOrWhiteSpace(provider.Version))
        {
            violations.Add(Violate(Rules.Id, Messages.IdMismatch, "version 缺失"));
        }
    }

    /// <summary>规则 5 / 6：runtimes 至少一条、RID 合法且不重复、entry 首段等于 rid 且不越界。</summary>
    /// <returns>通过规则 5 与 6 的 RID 集合。</returns>
    private static HashSet<string> CheckRuntimes(
        ProviderDescriptor provider,
        ManifestValidationRequest request,
        List<ManifestViolation> violations)
    {
        var accepted = new HashSet<string>(StringComparer.Ordinal);

        if (provider.Runtimes.Count == 0)
        {
            violations.Add(Violate(Rules.Runtimes, Messages.RuntimesInvalid, "runtimes 为空"));
            return accepted;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var runtime in provider.Runtimes)
        {
            if (!ProviderManifest.IsAllowedRid(runtime.Rid))
            {
                violations.Add(Violate(Rules.Runtimes, Messages.RuntimesInvalid, $"rid=\"{runtime.Rid}\" 不在允许集合"));
                continue;
            }

            if (!seen.Add(runtime.Rid))
            {
                // 同一 rid 重复：取第一条，记诊断（05 §3.2）。不作为失败。
                continue;
            }

            if (string.IsNullOrWhiteSpace(runtime.Entry))
            {
                violations.Add(Violate(Rules.Entry, Messages.EntryOutOfRange, $"rid={runtime.Rid} 的 entry 为空"));
                continue;
            }

            if (!EntryPath.TryResolve(request.DirectoryPath, runtime.Rid, runtime.Entry, out var entryPath, out var reason))
            {
                violations.Add(Violate(Rules.Entry, Messages.EntryOutOfRange, $"rid={runtime.Rid}：{reason}"));
                continue;
            }

            accepted.Add(runtime.Rid);

            if (request.SkipArtifactChecks)
            {
                continue;
            }

            CheckArtifact(runtime.Rid, entryPath!, request, violations);
        }

        return accepted;
    }

    /// <summary>规则 13 / 14：入口存在且为原生单文件。</summary>
    private static void CheckArtifact(
        string rid,
        string entryPath,
        ManifestValidationRequest request,
        List<ManifestViolation> violations)
    {
        if (!string.Equals(rid, request.CurrentRid, StringComparison.Ordinal))
        {
            // 非当前 RID 的产物不在本机验证范围内（05 §9.4：只对宿主 RID 做冒烟与存在性检查）。
            return;
        }

        if (!File.Exists(entryPath))
        {
            violations.Add(Violate(Rules.Executable, Messages.ExecutableMissing, entryPath));
            return;
        }

        if (!NativeExecutableProbe.LooksLikeNativeSingleFile(entryPath, out var reason))
        {
            violations.Add(Violate(Rules.Aot, Messages.NotAot, $"rid={rid}：{reason}"));
        }
    }

    /// <summary>规则 8：capabilities 必填齐备、partial 取值合法、语言候选非空。</summary>
    private static void CheckCapabilities(ProviderDescriptor provider, List<ManifestViolation> violations)
    {
        var capabilities = provider.Capabilities;

        if (capabilities is null)
        {
            violations.Add(Violate(Rules.Capabilities, Messages.CapabilitiesIncomplete, "capabilities 缺失"));
            return;
        }

        if (capabilities.Partial == PartialMode.None
            && capabilities.Audio is null)
        {
            violations.Add(Violate(Rules.Capabilities, Messages.CapabilitiesIncomplete, "audio 缺失"));
        }

        if (capabilities.Audio is { SampleRate: <= 0 })
        {
            violations.Add(Violate(Rules.Capabilities, Messages.CapabilitiesIncomplete, "audio.sampleRate 必须为正"));
        }

        if (capabilities.Audio is { Channels: <= 0 })
        {
            violations.Add(Violate(Rules.Capabilities, Messages.CapabilitiesIncomplete, "audio.channels 必须为正"));
        }

        if (capabilities.Audio is { ChunkMs: <= 0 })
        {
            violations.Add(Violate(Rules.Capabilities, Messages.CapabilitiesIncomplete, "audio.chunkMs 必须为正"));
        }

        if (capabilities.Languages.Count == 0)
        {
            violations.Add(Violate(Rules.Capabilities, Messages.CapabilitiesIncomplete, "languages 为空"));
        }

        if (provider.Slot == ProviderSlot.Unknown)
        {
            // 规则 7：未知槽位静默忽略，不展示、不报错（05 §8）。
            return;
        }
    }

    /// <summary>规则 11：命令名格式、唯一、不占用保留名，超时在区间内。</summary>
    private static void CheckCommands(ProviderDescriptor provider, List<ManifestViolation> violations)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var command in provider.Commands)
        {
            if (!CommandNameRegex().IsMatch(command.Name))
            {
                violations.Add(Violate(Rules.Commands, Messages.CommandInvalid, $"name=\"{command.Name}\" 格式无效"));
                continue;
            }

            if (string.Equals(command.Name, ProviderManifest.ReservedCommandName, StringComparison.Ordinal))
            {
                violations.Add(Violate(Rules.Commands, Messages.CommandInvalid, "serve 是保留命令名"));
                continue;
            }

            if (!seen.Add(command.Name))
            {
                violations.Add(Violate(Rules.Commands, Messages.CommandInvalid, $"name={command.Name} 重复"));
                continue;
            }

            if (command.TimeoutMs < ProviderManifest.MinCommandTimeoutMs
                || command.TimeoutMs > ProviderManifest.MaxCommandTimeoutMs)
            {
                violations.Add(Violate(
                    Rules.Commands,
                    Messages.CommandInvalid,
                    $"name={command.Name} 的 timeoutMs={command.TimeoutMs} 超出 "
                    + $"{ProviderManifest.MinCommandTimeoutMs}..{ProviderManifest.MaxCommandTimeoutMs}"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(command.Label)
                || command.Label.Length > ProviderManifest.MaxCommandLabelLength)
            {
                violations.Add(Violate(
                    Rules.Commands,
                    Messages.CommandInvalid,
                    $"name={command.Name} 的 label 缺失或超过 {ProviderManifest.MaxCommandLabelLength} 字符"));
            }

            if (!string.Equals(command.Progress, ProviderCommandProgress.None, StringComparison.Ordinal)
                && !string.Equals(command.Progress, ProviderCommandProgress.Stderr, StringComparison.Ordinal))
            {
                violations.Add(Violate(
                    Rules.Commands,
                    Messages.CommandInvalid,
                    $"name={command.Name} 的 progress=\"{command.Progress}\" 非法"));
            }

            // icon 缺省合法（回退文字按钮）；写了但不在白名单内是写错，拦在注册时。
            if (!string.IsNullOrWhiteSpace(command.Icon) && !ProviderCommandIcons.IsAllowed(command.Icon))
            {
                violations.Add(Violate(
                    Rules.Commands,
                    Messages.CommandInvalid,
                    $"name={command.Name} 的 icon=\"{command.Icon}\" 不在允许集合"));
            }


            // args 逐项必须是非空白字符串；{value} 占位符整项匹配，每条命令至多一次（09-配置与槽位契约 §4.3）。
            if (command.Args.Any(string.IsNullOrWhiteSpace))
            {
                violations.Add(Violate(Rules.Commands, Messages.CommandInvalid, $"name={command.Name} 的 args 存在空白项或非字符串项"));
            }

            if (command.Args.Count(a => string.Equals(a, ProviderCommand.ValuePlaceholder, StringComparison.Ordinal)) > 1)
            {
                violations.Add(Violate(Rules.Commands, Messages.CommandInvalid, $"name={command.Name} 的 args 中 {ProviderCommand.ValuePlaceholder} 超过一次"));
            }
        }
    }

    /// <summary>规则 12：当前 RID 必须在 runtimes 中；无法判定 RID 时同样按不支持处理。</summary>
    private static void CheckCurrentRuntime(
        ProviderDescriptor provider,
        ManifestValidationRequest request,
        HashSet<string> acceptedRids,
        List<ManifestViolation> violations)
    {
        if (request.CurrentRid is null)
        {
            violations.Add(Violate(Rules.CurrentRuntime, Messages.UnsupportedRuntime, "无法判定当前平台 RID"));
            return;
        }

        if (!acceptedRids.Contains(request.CurrentRid))
        {
            violations.Add(Violate(Rules.CurrentRuntime, Messages.UnsupportedRuntime, $"当前 RID={request.CurrentRid}"));
        }
    }

    private static ManifestViolation Violate(int rule, string message, string? subject) =>
        new() { Rule = rule, Message = message, Subject = subject };
}

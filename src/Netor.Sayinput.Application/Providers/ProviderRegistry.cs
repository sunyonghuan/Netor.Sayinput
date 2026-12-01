using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Application.Providers;

/// <summary>
/// 扫描 <c>speechs/*/manifest.json</c>，对每个目录跑 <see cref="ManifestValidator"/>，
/// 产出可用与不可用 provider 的完整列表（02 M17、05 §8）。只扫描一次，除非显式刷新。
/// </summary>
public sealed class ProviderRegistry : IProviderRegistry
{
    private readonly IManifestSource _source;
    private readonly ManifestValidator _validator;
    private readonly ILogger<ProviderRegistry> _logger;
    private readonly string? _currentRid;
    private readonly Dictionary<ProviderSlot, string> _active = new();
    private IReadOnlyList<RegisteredProvider>? _providers;

    public ProviderRegistry(
        IManifestSource source,
        ManifestValidator validator,
        ILogger<ProviderRegistry> logger,
        string? currentRid)
    {
        _source = source;
        _validator = validator;
        _logger = logger;
        _currentRid = currentRid ?? ProviderRuntimeId.Current;
    }

    public IReadOnlyList<RegisteredProvider> Providers => _providers ??= Scan();

    public IReadOnlyList<RegisteredProvider> Scan()
    {
        var directories = _source.EnumerateProviderDirectories();
        var read = new List<DirectoryRead>(directories.Count);

        foreach (var directory in directories)
        {
            read.Add(new DirectoryRead(
                Path.GetFileName(directory),
                Path.GetFullPath(directory),
                _source.Read(directory)));
        }

        var knownIds = read
            .Select(r => r.Result.Descriptor?.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToArray();

        var result = new List<RegisteredProvider>(read.Count);

        for (var index = 0; index < read.Count; index++)
        {
            var item = read[index];

            // ExistingIds 语义是「其他 provider 已占用的 id」，须排除本项自身（05 §8 规则 4）。
            var otherIds = knownIds
                .Where((_, i) => i != index)
                .ToArray();

            var request = new ManifestValidationRequest
            {
                DirectoryName = item.DirectoryName,
                DirectoryPath = item.DirectoryPath,
                CurrentRid = _currentRid,
                ExistingIds = otherIds,
                Descriptor = item.Result.Descriptor,
                ReadError = item.Result.Error,
            };

            var violations = _validator.Validate(request);

            if (item.Result.Descriptor is null)
            {
                _logger.LogWarning("供应商 {Directory} 不可用：{Error}", item.DirectoryName, item.Result.Error);
                continue;
            }

            var descriptor = item.Result.Descriptor;

            if (violations.Count > 0)
            {
                _logger.LogWarning(
                    "供应商 {Id} 校验未通过（{Count} 条）：{Violations}",
                    descriptor.Id,
                    violations.Count,
                    string.Join(" | ", violations.Select(v => v.ToString())));

                result.Add(new RegisteredProvider
                {
                    Descriptor = descriptor,
                    Availability = ProviderAvailability.Unavailable(violations[0].Message),
                });
                continue;
            }

            result.Add(new RegisteredProvider
            {
                Descriptor = descriptor,
                Availability = ProviderAvailability.Available,
            });
        }

        _providers = result;
        _logger.LogInformation(
            "供应商扫描完成：可用 {Available}，不可用 {Unavailable}，当前 RID={Rid}",
            result.Count(r => r.Availability.IsAvailable),
            result.Count(r => !r.Availability.IsAvailable),
            _currentRid ?? "(未知)");

        return result;
    }

    public ProviderDescriptor? Active(ProviderSlot slot)
    {
        if (!_active.TryGetValue(slot, out var id) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return Providers
            .FirstOrDefault(p => p.Availability.IsAvailable
                && p.Descriptor.Slot == slot
                && string.Equals(p.Descriptor.Id, id, StringComparison.Ordinal))
            ?.Descriptor;
    }

    public void SetActive(ProviderSlot slot, string? providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            _active.Remove(slot);
            return;
        }

        _active[slot] = providerId;
    }

    private sealed record DirectoryRead(string DirectoryName, string DirectoryPath, ManifestReadResult Result);
}
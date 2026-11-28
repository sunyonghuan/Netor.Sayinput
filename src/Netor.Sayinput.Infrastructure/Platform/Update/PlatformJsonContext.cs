using System.Text.Json.Serialization;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>模型清单和程序更新包用的源生成上下文。不走反射。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ModelIntegrityManifest))]
[JsonSerializable(typeof(ModelHashCache))]
[JsonSerializable(typeof(UpdateFeed))]
[JsonSerializable(typeof(PendingUpdate))]
[JsonSerializable(typeof(AppliedUpdate))]
public partial class PlatformJsonContext : JsonSerializerContext
{
}

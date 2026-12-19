using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

/// <summary>
/// 11 §6 定义的角色与服饰 PBR 材质槽位。
/// </summary>
internal enum MaterialRole
{
    Skin,
    Eye,
    Cloth,
    Hair,
    Lip,
    Brow,
}

/// <summary>
/// 角色皮肤、唇、眉、虹膜与光感微调参数。
/// </summary>
internal sealed record MaterialToneOptions
{
    /// <summary>皮肤底色乘数（默认纯白不偏色；无贴图回退或叠加染色时生效）。</summary>
    public ColorF SkinTint { get; init; } = ColorF.White;

    /// <summary>皮肤粗糙度覆盖（null 时沿用契约默认 0.62f）。</summary>
    public float? SkinRoughness { get; init; }

    /// <summary>虹膜/眼部色调乘数。</summary>
    public ColorF EyeTint { get; init; } = ColorF.White;

    /// <summary>唇部色调乘数。</summary>
    public ColorF LipTint { get; init; } = ColorF.White;

    /// <summary>眉部色调乘数。</summary>
    public ColorF BrowTint { get; init; } = ColorF.White;

    /// <summary>发丝色调乘数。</summary>
    public ColorF HairTint { get; init; } = ColorF.White;

    /// <summary>默认中性参数（不改变贴图原色，粗糙度与金属度遵循 11 §6）。</summary>
    public static MaterialToneOptions Default { get; } = new();
}

/// <summary>
/// 按 11 §6 契约管理 role → PBR <see cref="StandardMaterial"/>（以及可选回退 <see cref="PhongMaterial"/> 与半透明材质）。
/// 与 <see cref="Figure"/> 同生命周期；只释放自建材质，绝不修改或释放外部共享的 <c>_plaster</c> 或 <see cref="TextureStore"/>。
/// </summary>
internal sealed class MaterialCatalog : IDisposable
{
    public const float SkinRoughness = 0.62f;
    public const float EyeRoughness = 0.22f;
    public const float ClothRoughness = 0.78f;
    public const float HairRoughness = 0.55f;
    public const float LipRoughness = 0.35f;
    public const float BrowRoughness = 0.70f;

    private readonly TextureStore? _textures;
    private readonly MaterialToneOptions _tone;
    private readonly Dictionary<string, StandardMaterial> _pbr = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PhongMaterial> _fallbacks = new(StringComparer.Ordinal);
    private readonly List<Material> _owned = [];
    private bool _disposed;

    public MaterialCatalog(TextureStore? textures = null, MaterialToneOptions? tone = null)
    {
        _textures = textures;
        _tone = tone ?? MaterialToneOptions.Default;
    }

    /// <summary>当前生效的色调与光感参数。</summary>
    public MaterialToneOptions Tone => _tone;

    /// <summary>当前由本目录创建并持有的材质总数。</summary>
    public int OwnedCount => _owned.Count;

    /// <summary>是否已释放。</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// 按 11 §6 规则推导贴图 id：角色内置为 <c>&lt;role&gt;</c>（如 <c>skin</c>），
    /// 部件变体为 <c>&lt;role&gt;_&lt;variantId&gt;</c>（如 <c>cloth_jade</c>）。
    /// </summary>
    public static string ResolveTextureId(MaterialRole role, string? variantId = null)
    {
        string prefix = role switch
        {
            MaterialRole.Skin => "skin",
            MaterialRole.Eye => "eye",
            MaterialRole.Cloth => "cloth",
            MaterialRole.Hair => "hair",
            MaterialRole.Lip => "lip",
            MaterialRole.Brow => "brow",
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "未知材质角色"),
        };

        return string.IsNullOrWhiteSpace(variantId) ? prefix : $"{prefix}_{variantId}";
    }

    /// <summary>
    /// 返回各 <see cref="MaterialRole"/> 按 11 §6 规定的默认粗糙度。
    /// </summary>
    public static float DefaultRoughness(MaterialRole role) => role switch
    {
        MaterialRole.Skin => SkinRoughness,
        MaterialRole.Eye => EyeRoughness,
        MaterialRole.Cloth => ClothRoughness,
        MaterialRole.Hair => HairRoughness,
        MaterialRole.Lip => LipRoughness,
        MaterialRole.Brow => BrowRoughness,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "未知材质角色"),
    };

    /// <summary>
    /// 获取指定角色/变体的 PBR <see cref="StandardMaterial"/>。
    /// 当关联贴图存在时返回绑定了 <c>Map</c> 的 PBR 材质；缺图时返回 <c>null</c>，由调用方回退既有素模/色值材质路径。
    /// </summary>
    public StandardMaterial? TryGet(MaterialRole role, string? variantId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string key = ResolveTextureId(role, variantId);
        if (_pbr.TryGetValue(key, out var existing)) return existing;

        var texture = _textures?.Get(key);
        if (texture is null) return null;

        var material = CreateStandardMaterial(role, key, texture);
        _pbr.Add(key, material);
        _owned.Add(material);
        return material;
    }

    /// <summary>
    /// 获取指定角色的材质：有贴图时返回 PBR <see cref="StandardMaterial"/>；
    /// 缺图时按需创建独立的 <see cref="PhongMaterial"/> 回退实例（不触碰任何外部共享材质）。
    /// </summary>
    public Material GetOrFallback(MaterialRole role, ColorF fallbackColor, string? variantId = null, bool vertexColors = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var pbr = TryGet(role, variantId);
        if (pbr is not null) return pbr;

        string key = $"{ResolveTextureId(role, variantId)}:{fallbackColor.R:F4},{fallbackColor.G:F4},{fallbackColor.B:F4}:{(vertexColors ? 'v' : 'c')}";
        if (_fallbacks.TryGetValue(key, out var cached)) return cached;

        var fallback = new PhongMaterial
        {
            Name = $"fallback_{ResolveTextureId(role, variantId)}",
            Color = vertexColors ? ColorF.White : MultiplyColor(fallbackColor, ResolveTint(role)),
            VertexColors = vertexColors,
            Side = role is MaterialRole.Skin or MaterialRole.Cloth or MaterialRole.Hair ? Side.Double : Side.Front,
            Specular = role is MaterialRole.Eye or MaterialRole.Lip ? new ColorF(0.18f, 0.18f, 0.18f) : new ColorF(0.05f, 0.04f, 0.04f),
            Shininess = role is MaterialRole.Eye ? 64f : role is MaterialRole.Lip ? 36f : 18f,
        };

        _fallbacks.Add(key, fallback);
        _owned.Add(fallback);
        return fallback;
    }

    /// <summary>
    /// 创建半透明材质（如面纱 <c>veil</c>），配置 <c>Transparent = true</c>、<c>Opacity</c>、<c>DepthWrite = false</c> 与双面渲染。
    /// 当存在对应贴图时使用 <see cref="StandardMaterial"/>，否则回退为自建半透明 <see cref="PhongMaterial"/>。
    /// </summary>
    public Material CreateTranslucent(
        MaterialRole role,
        ColorF tint,
        float opacity,
        string? variantId = null,
        bool vertexColors = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        float clampedOpacity = Math.Clamp(opacity, 0.05f, 1f);
        bool isTransparent = clampedOpacity < 0.999f;
        string textureId = ResolveTextureId(role, variantId);
        var texture = _textures?.Get(textureId);

        Material material;
        if (texture is not null)
        {
            var std = CreateStandardMaterial(role, $"{textureId}_alpha", texture);
            std.Color = vertexColors ? ColorF.White : MultiplyColor(std.Color, tint);
            std.VertexColors = vertexColors || role == MaterialRole.Cloth;
            std.Side = Side.Double;
            std.Transparent = isTransparent;
            std.Opacity = clampedOpacity;
            std.DepthWrite = !isTransparent;
            material = std;
        }
        else
        {
            material = new PhongMaterial
            {
                Name = $"{textureId}_alpha_fallback",
                Color = vertexColors ? ColorF.White : tint,
                VertexColors = vertexColors,
                Side = Side.Double,
                Specular = new ColorF(0.04f, 0.04f, 0.04f),
                Shininess = 16f,
                Transparent = isTransparent,
                Opacity = clampedOpacity,
                DepthWrite = !isTransparent,
            };
        }

        _owned.Add(material);
        return material;
    }

    private StandardMaterial CreateStandardMaterial(MaterialRole role, string name, Texture map)
    {
        float roughness = role == MaterialRole.Skin && _tone.SkinRoughness is float r
            ? Math.Clamp(r, 0.04f, 1f)
            : DefaultRoughness(role);

        return new StandardMaterial
        {
            Name = name,
            Map = map,
            Color = ResolveTint(role),
            Roughness = roughness,
            Metalness = 0f,
            Side = role is MaterialRole.Skin or MaterialRole.Cloth or MaterialRole.Hair ? Side.Double : Side.Front,
            VertexColors = role == MaterialRole.Cloth,
        };
    }

    private ColorF ResolveTint(MaterialRole role) => role switch
    {
        MaterialRole.Skin => _tone.SkinTint,
        MaterialRole.Eye => _tone.EyeTint,
        MaterialRole.Lip => _tone.LipTint,
        MaterialRole.Brow => _tone.BrowTint,
        MaterialRole.Hair => _tone.HairTint,
        MaterialRole.Cloth => ColorF.White,
        _ => ColorF.White,
    };

    private static ColorF MultiplyColor(ColorF a, ColorF b) =>
        new(a.R * b.R, a.G * b.G, a.B * b.B);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var material in _owned)
        {
            if (!material.IsDisposed)
            {
                material.Dispose();
            }
        }
        _owned.Clear();
        _pbr.Clear();
        _fallbacks.Clear();
    }
}

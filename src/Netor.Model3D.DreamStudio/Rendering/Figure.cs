using System.Numerics;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;
using static System.MathF;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure : IDisposable
{
    private const uint Gold = 0xE4AE5E, Snow = 0xFFF4DB;
    private static readonly int[] Sides = [-1, 1];
    private readonly PhongMaterial _plaster = CreatePlaster();

    internal static PhongMaterial CreatePlaster() => new()
    {
        Color = ColorF.FromHex(0xC4C4C4), Specular = new(.013f, .013f, .013f), Shininess = 9, Side = Side.Double
    };
    private readonly Dictionary<uint, PhongMaterial> _materials = [];
    private readonly Dictionary<BufferGeometry, FigureSkin?> _owned = [];
    private readonly TextureStore _textures;
    private readonly MaterialCatalog _materialsCatalog;
    private readonly Dictionary<string, Part> _slots;
    private readonly BodyProfile _body;
    private readonly CharacterRig _rig;
    private readonly Character _actor;
    private readonly FigureBone _waist;
    private readonly Group _head;
    private readonly List<FigureBone> _bones = [];
    private readonly List<Action<Playback>> _pose = [];
    private readonly Dictionary<int, ArmChain> _arms = [];
    private readonly SphereGeometry _sphere = new(1, 28, 16, 0, Tau, 0, PI);
    private PhongMaterial? _silk;
    private PhongMaterial? _cloth;
    private Vector4 _lastPose = new(float.NaN);

    private readonly bool _ownsTextures;

    internal static TextureStore CreateTextures(string folder)
    {
        var store = new TextureStore(folder) { UseWorkspaceSkin = true };
        if (!File.Exists(Path.Combine(folder, "skin.png")) && DefaultSkin.Png is { } png)
            store.RegisterMemoryPng("skin", png);
        return store;
    }

    public Figure(Character actor, Dictionary<string, Part> slots, BodyProfile? body = null, TextureStore? textures = null)
    {
        _actor = actor;
        _slots = new(slots);
        _body = body ?? BodyProfile.Defaults();
        _rig = new(actor, _body);
        _ownsTextures = textures is null;
        _textures = textures ?? CreateTextures(Path.Combine(StudioPackageStore.DefaultFolder, "textures"));
        _materialsCatalog = new MaterialCatalog(_textures);
        Root.Scale = new(_rig.Scale);
        _waist = Bone(null, new(0, _rig.Waist, 0), "waist");
        _head = Joint(_waist.Joint, new(0, _rig.HeadY, .025f), "head");
        _head.Scale = _rig.HeadScale;
        try
        {
            foreach (int side in Sides) _arms.Add(side, Arm(side));
            Body();
            Face();
            if (_slots.Count > 0)
            {
                Clothes();
                Hair();
                foreach (int side in Sides) Accessories(side);
            }
            Pose(new Playback());
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public Group Root { get; } = new() { Name = "q-v1" };

    private PhongMaterial Silk => _silk ??= new()
    {
        VertexColors = true, Side = Side.Double, Specular = new(.05f, .04f, .03f)
    };

    // 贴身上衣与长裤用低反光布面，发型、配饰和丝绸裙装不受影响。
    private PhongMaterial Cloth => _cloth ??= new()
    {
        VertexColors = true, Side = Side.Double, Specular = new(.010f, .011f, .013f), Shininess = 14
    };

    private float Size(string name) => _actor.Size(name);
    private Part? Item(string slot) => _slots.GetValueOrDefault(slot);
    private static uint Dye(Part part) => Convert.ToUInt32(part.Color[1..], 16);
    private static string SideKey(int s) => s > 0 ? ".L" : ".R";

    private static Group Joint(Object3D parent, Vector3 at, string name = "")
    {
        var joint = new Group { Position = at, Name = name };
        parent.Add(joint);
        return joint;
    }

    private FigureBone Bone(FigureBone? parent, Vector3 at, string name)
    {
        var bone = new FigureBone(Joint(parent?.Joint ?? Root, at, name), parent);
        _bones.Add(bone);
        return bone;
    }

    private PhongMaterial Material(uint tint)
    {
        if (tint == 0) return _plaster;
        if (!_materials.TryGetValue(tint, out var mat))
        {
            mat = new PhongMaterial { Color = ColorF.FromHex(tint), Shininess = 24, Specular = new(.06f, .05f, .05f) };
            _materials.Add(tint, mat);
        }
        return mat;
    }

    private Mesh Bead(Object3D parent, Vector3 position, Vector3 radius, uint tint = 0, float angle = 0)
    {
        var mesh = new Mesh(_sphere, Material(tint)) { Position = position, Scale = radius, EulerAngles = new(0, 0, angle) };
        parent.Add(mesh);
        return mesh;
    }

    private Mesh Mount(Object3D parent, FigureSurface surface, string name, bool fabric = false)
    {
        var geometry = surface.Build(out var skin);
        _owned.Add(geometry, skin);
        Material material = _plaster;
        if (fabric)
        {
            bool matte = name == "upper.body" || (name == "lower.body" && Item(name)?.Shape == "trousers");
            material = matte ? Cloth : Silk;
        }
        // 皮肤网格统一使用皮肤 PBR 材质；手、脚与躯干同属 body 网格，耳、脸、脚趾是独立网格。
        // 缺图或解码失败时 TryGet 返回 null，回退既有素模材质，不中断。
        if (!fabric && (name is "body" or "face" || name.StartsWith("toes", StringComparison.Ordinal) || name.StartsWith("ear.mesh", StringComparison.Ordinal)))
            material = (Material?)_materialsCatalog.TryGet(MaterialRole.Skin) ?? _plaster;
        var mesh = new Mesh(geometry, material) { Name = name };
        parent.Add(mesh);
        return mesh;
    }

    private void Flower(Object3D parent, Vector3 at, float r, uint hue)
    {
        var joint = Joint(parent, at);
        for (int i = 0; i < 6; i++)
        {
            float a = Tau * i / 6;
            Bead(joint, new(r * Cos(a), r * Sin(a), 0), new(r, .72f * r, .50f * r), hue, a);
        }
        Bead(joint, new(0, 0, .38f * r), new(.60f * r), Gold);
    }

    public void Pose(Playback player)
    {
        float wave = player.Weight("wave"), bow = player.Weight("bow"), hop = player.Weight("hop");
        Root.Position = new(0, .47f * hop, 0);
        _waist.Joint.EulerAngles = new(.43f * bow, -.13f * wave, .012f * player.Breath);
        _head.EulerAngles = new(.19f * bow + .01f * player.Breath, .18f * wave, .10f * wave - .23f * player.Weight("listen"));
        foreach (var pose in _pose) pose(player);
        // 表情独立驱动。停播、定格和仅表情变化时复用已有的人体与衣层顶点。
        var poseKey = new Vector4(wave, bow, hop, player.Breath);
        if (_lastPose == poseKey) return;
        foreach (var bone in _bones) bone.Update();
        foreach (var skin in _owned.Values) skin?.Update();
        _lastPose = poseKey;
    }

    public void Dispose()
    {
        _materialsCatalog.Dispose();
        if (_ownsTextures) _textures.Dispose();
        _sphere.Dispose();
        _plaster.Dispose();
        _silk?.Dispose();
        _cloth?.Dispose();
        foreach (var mat in _materials.Values) mat.Dispose();
        foreach (var geometry in _owned.Keys) geometry.Dispose();
        _owned.Clear();
    }
}

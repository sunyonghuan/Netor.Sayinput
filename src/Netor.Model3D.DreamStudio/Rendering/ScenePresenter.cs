using System.Numerics;
using Avalonia.Media;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

internal enum FocusTarget { FullBody, Face, Waist, Knees, Eyes, Nose, Mouth, Arms }

internal readonly record struct FocusSnapshot(FocusTarget Target, Vector3 Center, float Radius,
    float Yaw, float Pitch, float Zoom, float Distance);

// 切区只替换当前镜头；存档始终来自首次进入局部前的全身视角。
internal sealed class FocusState
{
    private const float YawPerPixel = .011f, PitchPerPixel = .008f;
    private const float MinPitch = -.55f, MaxPitch = .92f;
    private static readonly FocusSnapshot Initial = new(FocusTarget.FullBody, WorkbenchCamera.FullBodyCenter(1), 0,
        WorkbenchCamera.InitialYaw, WorkbenchCamera.InitialPitch, 1, WorkbenchCamera.Distance);
    private static readonly string[] ArmJoints =
    [
        "shoulder.L", "elbow.L", "wrist.L", "palm.L",
        "shoulder.R", "elbow.R", "wrist.R", "palm.R"
    ];
    private FocusSnapshot _current = Initial;
    private FocusSnapshot? _savedBody;

    internal FocusSnapshot Snapshot => _current;
    internal float Zoom => _current.Zoom;
    internal bool FaceFocused => _current.Target is FocusTarget.Face or FocusTarget.Eyes or FocusTarget.Nose or FocusTarget.Mouth;

    internal void Focus(FocusTarget target)
    {
        if (target == FocusTarget.FullBody)
        {
            Reset();
            return;
        }
        if (target == _current.Target) return;
        if (_current.Target == FocusTarget.FullBody) _savedBody = _current;
        _current = new(target, default, 0, 0, 0, 1, WorkbenchCamera.Distance);
    }

    internal void FocusFace(bool enabled)
    {
        if (enabled) Focus(FocusTarget.Face);
        else if (_savedBody is { } saved)
        {
            _current = saved;
            _savedBody = null;
        }
    }

    internal void Reset()
    {
        _current = Initial;
        _savedBody = null;
    }

    internal void Angle(float radians)
    {
        if (!float.IsFinite(radians)) return;
        float pitch = _current.Target == FocusTarget.FullBody ? WorkbenchCamera.InitialPitch : 0;
        _current = _current with { Yaw = radians, Pitch = pitch };
    }

    internal void Rotate(float dx, float dy)
    {
        float yaw = _current.Yaw + dx * YawPerPixel;
        float pitch = _current.Pitch + dy * PitchPerPixel;
        if (!float.IsFinite(yaw) || !float.IsFinite(pitch)) return;
        _current = _current with { Yaw = yaw, Pitch = Math.Clamp(pitch, MinPitch, MaxPitch) };
    }

    internal void Magnify(float value)
    {
        if (!float.IsFinite(value)) return;
        bool local = _current.Target != FocusTarget.FullBody;
        float zoom = WorkbenchCamera.ClampZoom(value, local);
        Vector3 center = local ? _current.Center : WorkbenchCamera.FullBodyCenter(zoom);
        _current = _current with { Zoom = zoom, Center = center };
    }

    internal void Project(WorkbenchCamera camera, Figure? figure, float width, float height, float inset,
        Character? reference = null)
    {
        if (!WorkbenchCamera.ValidViewport(width, height)) return;
        if (_current.Target != FocusTarget.FullBody)
        {
            var (center, radius) = reference is not null && FaceFocused
                ? ReferenceFaceShape.FocusSphere(reference) : Measure(figure);
            if (WorkbenchCamera.ValidSphere(center, radius))
            {
                _current = _current with { Center = center, Radius = radius };
                camera.FrameFocus(width, height, inset, _current.Yaw, _current.Pitch, Zoom, center, radius);
                return;
            }
            Reset();
        }
        camera.Frame(width, height, inset, _current.Yaw, _current.Pitch, Zoom);
    }

    private (Vector3 Center, float Radius) Measure(Figure? figure)
    {
        if (figure is null) return default;
        var root = figure.Root;
        float scale = root.Scale.X;
        if (!float.IsFinite(scale) || scale <= 0) return default;
        if (FaceFocused && root.Find("head") is { } head) return HeadSphere(head, _current.Target);
        return _current.Target switch
        {
            FocusTarget.Waist when root.Find("waist") is { } waist => (waist.WorldPosition, .90f * scale),
            FocusTarget.Knees when root.Find("knee.L") is { } left && root.Find("knee.R") is { } right =>
                ((left.WorldPosition + right.WorldPosition) * .5f, .80f * scale),
            FocusTarget.Arms => ArmSphere(root, scale),
            _ => default
        };
    }

    private static (Vector3 Center, float Radius) HeadSphere(Object3D head, FocusTarget target)
    {
        // 世界轴长已含根缩放，减去原点以消除跳跃和关节平移。
        Vector3 origin = head.WorldPosition;
        float x = Vector3.Distance(origin, head.LocalToWorld(Vector3.UnitX));
        float y = Vector3.Distance(origin, head.LocalToWorld(Vector3.UnitY));
        float z = Vector3.Distance(origin, head.LocalToWorld(Vector3.UnitZ));
        float scale = Math.Max(x, Math.Max(y, z));
        return target switch
        {
            FocusTarget.Face => (origin, .46f * scale),
            FocusTarget.Eyes => (head.LocalToWorld(new Vector3(0, -.024f, .23f)), .24f * scale),
            FocusTarget.Nose => (head.LocalToWorld(new Vector3(0, -.129f, .31f)), .13f * scale),
            FocusTarget.Mouth => (head.LocalToWorld(new Vector3(0, -.225f, .24f)), .17f * scale),
            _ => default
        };
    }

    private static (Vector3 Center, float Radius) ArmSphere(Group root, float scale)
    {
        Span<Vector3> points = stackalloc Vector3[ArmJoints.Length];
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        for (int i = 0; i < points.Length; i++)
        {
            if (root.Find(ArmJoints[i]) is not { } joint) return default;
            points[i] = joint.WorldPosition;
            min = Vector3.Min(min, points[i]);
            max = Vector3.Max(max, points[i]);
        }
        Vector3 center = (min + max) * .5f;
        float radius = 0;
        foreach (var point in points) radius = Math.Max(radius, Vector3.Distance(center, point));
        return (center, radius + .60f * scale);
    }
}

internal sealed class ScenePresenter : IDisposable
{
    private readonly Scene _scene = new();
    private readonly WorkbenchCamera _camera = new();
    private readonly FocusState _focus = new();
    private readonly DirectionalLight _key = new(ColorF.FromHex(0xFCFCFF), 1.65f) { Position = new(-4, 6, 6) };
    private readonly CoordinateGrid _guides = new();
    private Figure? _figure;
    private WorkbenchReferenceLayer? _reference;
    private TextureStore? _previewTextures;
    private string? _textureFolder;
    private bool _reloadTextures;
    private float _inset;
    public CoordinateOverlay Coordinates { get; }
    public Viewport3D View { get; } = new()
    {
        RenderMode = Viewport3DRenderMode.OnDemand, ToneMapping = ToneMapping.None, Samples = 4,
        StageBrush = Brushes.Black, AutoAspect = false, Focusable = true
    };

    public bool ShowGrid
    {
        get => _guides.Grid.Visible;
        set { _guides.Grid.Visible = value; View.RequestRender(); }
    }

    public bool ShowAxes
    {
        get => _guides.Axes.Visible;
        set { _guides.Axes.Visible = Coordinates.IsVisible = value; View.RequestRender(); }
    }

    internal FocusSnapshot Snapshot => _focus.Snapshot;
    internal bool FaceFocused => _focus.FaceFocused;
    public float Zoom => _focus.Zoom;
    public float Light
    {
        get => _key.Intensity;
        set { _key.Intensity = value; View.RequestRender(); }
    }

    public ScenePresenter()
    {
        Coordinates = new CoordinateOverlay(_camera);
        _scene.Background = ColorF.Black;
        _scene.Add(_guides.Grid, _guides.Axes, _key, new HemisphereLight(ColorF.White, ColorF.FromHex(0xDFE6ED), 1.32f),
            new DirectionalLight(ColorF.FromHex(0xD0EBFF), .79f) { Position = new(5, 2, 5) },
            new DirectionalLight(ColorF.FromHex(0xE4EEFF), 1.41f) { Position = new(2, 4, -5) });
        View.Scene = _scene;
        View.Camera = _camera;
        View.SizeChanged += (_, _) => Project();
        Reset();
    }

    // 即使目录、人物和穿戴完全相同，显式重载也要重新读取 PNG。
    internal void ReloadTextures(string folder)
    {
        _textureFolder = folder;
        _reloadTextures = true;
    }

    public void ReservePanel(double width)
    {
        _inset = (float)width;
        Project();
    }

    internal void Focus(FocusTarget target)
    {
        _focus.Focus(target);
        Project();
    }

    internal void FocusFace(bool enabled)
    {
        _focus.FocusFace(enabled);
        Project();
    }

    public void Reset()
    {
        _focus.Reset();
        Project();
    }

    internal event Action<Character?>? ReferenceShapeRolledBack;
    internal string? ReferenceSourceSha256 => _reference?.SourceSha256;

    internal void ShowReferenceShape(Character actor)
    {
        var layer = _reference ?? throw new InvalidOperationException("模型尚未加载。");
        layer.ShowShape(actor);
        RenderReference(layer);
    }

    internal void ShowReference(ReferenceMesh mesh, Character? shape = null, string? sourceSha256 = null)
    {
        if (_figure is not null) throw new InvalidOperationException("Cannot replace an editable figure.");
        if (_reference is null)
        {
            _reference = new WorkbenchReferenceLayer(_scene);
            View.PropertyChanged += ReferenceRendererChanged;
        }
        _reference.Show(mesh, shape, sourceSha256);
        RenderReference(_reference);
    }

    private void RenderReference(WorkbenchReferenceLayer layer)
    {
        try
        {
            if (_focus.FaceFocused) Project();
            else View.RequestRender();
        }
        catch
        {
            if (layer.Current is { } failed) layer.Rollback(failed);
            throw;
        }
    }

    private void ReferenceRendererChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Viewport3D.RendererErrorProperty || View.RendererError is null ||
            _reference?.Current is not { } failed) return;

        // 渲染回调内不能改场景树；旧帧的错误不得撤回新请求或触碰已关闭的视口。
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_reference is not { } layer || View.RendererError is null || !layer.Rollback(failed)) return;
            ReferenceShapeRolledBack?.Invoke(layer.CurrentShape);
            Project();
        });
    }

    public void Show(Character actor, Part[] parts, Playback player, BodyProfile? body = null) =>
        ShowCore(actor, parts, player, body, false);

    internal void ShowShape(Character actor, Part[] parts, Playback player, BodyProfile? body) =>
        ShowCore(actor, parts, player, body, true);

    private void ShowCore(Character actor, Part[] parts, Playback player, BodyProfile? body, bool shape)
    {
        if (_reference is not null) throw new InvalidOperationException("The reference scene is read-only.");
        var slots = Wardrobe.Bind(parts, actor.Wear);
        if (!_reloadTextures && _figure?.TrySleeves(actor, slots, body) == true)
        {
            Update(player);
            return;
        }

        // 仅形体编辑复用贴图。新工作区或重新加载先构造候选，成功后才释放旧资源。
        string folder = _textureFolder ?? Path.Combine(StudioPackageStore.DefaultFolder, "textures");
        var textures = shape && !_reloadTextures && _previewTextures is not null
            ? _previewTextures : Figure.CreateTextures(folder);
        Figure? candidate = null;
        try
        {
            candidate = new Figure(actor, slots, body, textures);
            candidate.Pose(player);
            _scene.Add(candidate.Root);
        }
        catch
        {
            candidate?.Root.RemoveFromParent();
            candidate?.Dispose();
            if (!ReferenceEquals(textures, _previewTextures)) textures.Dispose();
            throw;
        }
        var previous = _figure;
        _figure = candidate;
        previous?.Root.RemoveFromParent();
        previous?.Dispose();
        if (!ReferenceEquals(textures, _previewTextures)) _previewTextures?.Dispose();
        _previewTextures = textures;
        _reloadTextures = false;
        Project();
    }

    public void Update(Playback player)
    {
        _figure?.Pose(player);
        Project();
    }

    public void Advance(Playback player)
    {
        _figure?.Pose(player);
        // 已在 FrameRendering 内，下一帧只由播放方调度。
        Project(requestRender: false);
    }

    public void Angle(float radians)
    {
        _focus.Angle(radians);
        Project();
    }

    public void Rotate(float dx, float dy)
    {
        _focus.Rotate(dx, dy);
        Project();
    }

    public void Magnify(float value)
    {
        _focus.Magnify(value);
        Project();
    }

    private void Project() => Project(requestRender: true);

    private void Project(bool requestRender)
    {
        var bounds = View.Bounds;
        float width = (float)bounds.Width, height = (float)bounds.Height;
        if (!WorkbenchCamera.ValidViewport(width, height)) return;
        var before = Snapshot;
        _focus.Project(_camera, _figure, width, height, _inset, _reference?.CurrentShape);
        if (requestRender || before != Snapshot) Coordinates.InvalidateVisual();
        if (requestRender) View.RequestRender();
    }

    public void Dispose()
    {
        View.PropertyChanged -= ReferenceRendererChanged;
        _reference?.Dispose();
        _reference = null;
        _figure?.Dispose();
        _previewTextures?.Dispose();
        _guides.Dispose();
    }
}

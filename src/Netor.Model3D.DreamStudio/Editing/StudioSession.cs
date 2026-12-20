using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Editing;

internal sealed class StudioSession
{
    private readonly List<StudioPackage> _undo = [];
    private readonly Stack<StudioPackage> _redo = new();
    private StudioPackage? _saved;
    private string? _merge;
    public StudioPackage Package { get; private set; }
    public Character Actor { get; private set; }
    public Playback Player { get; } = new();
    public bool Dirty => !ReferenceEquals(Package, _saved);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public StudioSession(StudioPackage package, bool unsaved = false)
    {
        PackageRules.Validate(package);
        Package = package;
        _saved = unsaved ? null : package;
        Actor = package.Character;
    }

    public void Reload(StudioPackage candidate)
    {
        PackageRules.Validate(candidate);
        Package = candidate;
        Actor = candidate.Character;
        Player.Preview.Clear();
        Player.Rebind(candidate.Clips);
        _undo.Clear();
        _redo.Clear();
        MarkSaved();
    }

    public void MarkSaved()
    {
        _saved = Package;
        EndGesture();
    }

    public void EndGesture() => _merge = null;

    // 仅供静态参数预览恢复上一帧。快照不可变，复制历史引用，不复制网格或贴图。
    internal Action CaptureHistory()
    {
        var package = Package;
        var saved = _saved;
        var undo = _undo.ToArray();
        var redo = _redo.ToArray();
        return () =>
        {
            EndGesture();
            _undo.Clear();
            _undo.AddRange(undo);
            _redo.Clear();
            for (int i = redo.Length - 1; i >= 0; i--) _redo.Push(redo[i]);
            _saved = saved;
            Apply(package);
        };
    }

    private void Apply(StudioPackage candidate)
    {
        Package = candidate;
        Actor = Package.Character;
        Player.Rebind(Package.Clips);
    }

    public void Edit(StudioPackage candidate, string? gesture = null)
    {
        PackageRules.Validate(candidate);
        if (gesture == null || gesture != _merge)
        {
            if (_undo.Count >= 80) _undo.RemoveAt(0);
            _undo.Add(Package);
        }
        _merge = gesture;
        _redo.Clear();
        Apply(candidate);
    }

    public void EditActor(Character changed, string? gesture = null) => Edit(Package with { Character = changed }, gesture);

    public void EditClip(Clip changed) => Edit(Package with
    {
        Clips = Package.Clips.Select(c => c.Id == changed.Id ? changed : c).ToArray()
    });

    public void Wear(string[] additions, string? remove = null)
    {
        var wear = Wardrobe.Replace(Package.Parts, Actor.Wear, additions, remove);
        EditActor(Actor with { Wear = wear });
    }

    public void Undo()
    {
        if (!CanUndo) return;
        EndGesture();
        _redo.Push(Package);
        Apply(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        EndGesture();
        _undo.Add(Package);
        Apply(_redo.Pop());
    }
}

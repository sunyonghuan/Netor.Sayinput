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
        Actor = package.Characters.Single(c => c.Id == package.StartCharacter);
    }

    public void Choose(string id)
    {
        Actor = Package.Characters.Single(c => c.Id == id);
        Player.Stop();
        EndGesture();
    }

    public void Reload(StudioPackage candidate)
    {
        PackageRules.Validate(candidate);
        bool same = candidate.Characters.Any(c => c.Id == Actor.Id);
        Package = candidate;
        if (!same) Choose(candidate.StartCharacter);
        else
        {
            Actor = candidate.Characters.Single(c => c.Id == Actor.Id);
            Player.Preview.Clear();
            Player.Rebind(candidate.Clips);
        }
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

    private void Apply(StudioPackage candidate)
    {
        Package = candidate;
        Actor = Package.Characters.Single(c => c.Id == Actor.Id);
        Player.Rebind(Package.Clips);
    }

    public void Edit(StudioPackage candidate, string? gesture = null)
    {
        PackageRules.Validate(candidate);
        PackageRules.Require(candidate.Characters.Any(c => c.Id == Actor.Id), Actor.Id);
        if (gesture == null || gesture != _merge)
        {
            if (_undo.Count >= 80) _undo.RemoveAt(0);
            _undo.Add(Package);
        }
        _merge = gesture;
        _redo.Clear();
        Apply(candidate);
    }

    public void EditActor(Character changed, string? gesture = null) => Edit(Package with
    {
        Characters = Package.Characters.Select(c => c.Id == Actor.Id ? changed : c).ToArray()
    }, gesture);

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

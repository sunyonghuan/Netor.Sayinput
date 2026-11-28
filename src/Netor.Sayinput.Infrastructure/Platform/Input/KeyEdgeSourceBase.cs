using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal interface IKeyEdgeSource : IDisposable
{
    HotkeyAvailability Availability { get; }

    string? UnavailableReason { get; }

    void Start();

    bool TryRead(out KeyEdge edge);

    void Wait(TimeSpan timeout, CancellationToken cancellationToken);

    void SetWindowsSwallow(bool left, bool right);
    bool? IsKeyDown(string canonicalKey);

    bool CanOpenPermissionSettings { get; }

    void OpenPermissionSettings();

    void SetChord(IReadOnlyList<string> keys);
}

internal abstract class KeyEdgeSourceBase : IKeyEdgeSource
{
    private readonly KeyEdgeQueue _queue = new();
    private int _swallowMask;

    public HotkeyAvailability Availability { get; protected set; } = HotkeyAvailability.Unknown;

    public string? UnavailableReason { get; protected set; }

    public bool TryRead(out KeyEdge edge) => _queue.TryRead(out edge);

    public void Wait(TimeSpan timeout, CancellationToken cancellationToken) =>
        _queue.Wait(timeout, cancellationToken);

    public void SetWindowsSwallow(bool left, bool right)
    {
        var mask = (left ? 1 : 0) | (right ? 2 : 0);
        Volatile.Write(ref _swallowMask, mask);
    }
    public virtual bool? IsKeyDown(string canonicalKey) => null;

    public virtual bool CanOpenPermissionSettings => false;

    public virtual void OpenPermissionSettings()
    {
    }

    public virtual void SetChord(IReadOnlyList<string> keys)
    {
    }

    public abstract void Start();

    public abstract void Dispose();

    protected bool Publish(KeyEdge edge) => _queue.TryWrite(edge);

    protected bool SwallowLeftWindows => (Volatile.Read(ref _swallowMask) & 1) != 0;

    protected bool SwallowRightWindows => (Volatile.Read(ref _swallowMask) & 2) != 0;
}

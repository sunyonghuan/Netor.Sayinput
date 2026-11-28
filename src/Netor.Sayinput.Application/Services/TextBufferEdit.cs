namespace Netor.Sayinput.Application.Services;

/// <summary>面板编辑租约。Save 提交手改；直接释放视为取消（03 §10.4）。</summary>
public sealed class TextBufferEdit : IDisposable
{
    private readonly TextBufferService _owner;
    private readonly bool _hadRaw;
    private int _closed;

    internal TextBufferEdit(TextBufferService owner, bool hadRaw)
    {
        _owner = owner;
        _hadRaw = hadRaw;
    }

    /// <summary>进入编辑时还有未整理句子，保存后会再整理一次。</summary>
    public bool HadUnpolishedText => _hadRaw;

    public void Save(string text)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _owner.CommitEdit(text, _hadRaw);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _owner.CancelEdit();
    }
}

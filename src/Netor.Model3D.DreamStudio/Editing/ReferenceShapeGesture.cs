namespace Netor.Model3D.DreamStudio.Editing;

// 形变预览共用一个待刷新位置。切换参数时必须先交付前一项，迟到的失焦事件不能结束新项。
internal sealed class ReferenceShapeGesture
{
    public string? ActiveKey { get; private set; }

    public void Begin(string key, Action commitPrevious)
    {
        if (ActiveKey == key) return;
        bool switching = ActiveKey is not null;
        // 提交旧值时，面板会同步回填；此时应保护新滑块的输入，而不是旧滑块。
        ActiveKey = key;
        if (switching) commitPrevious();
    }

    public bool Owns(string key) => ActiveKey == key;

    public void Clear() => ActiveKey = null;
}

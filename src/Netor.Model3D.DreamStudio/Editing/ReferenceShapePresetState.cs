using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Editing;

// 保存基线同时绑定本地模型原始字节指纹；与是否修改过无关，状态按当前参数值判断。
internal sealed class ReferenceShapePresetState
{
    private Character? _saved;
    private string? _sourceSha256;
    private Character? _current;
    private string? _currentSha256;

    public string? SourceSha256 => _sourceSha256;
    public bool Dirty => !SameShape(_saved, _current) ||
        !string.Equals(_sourceSha256, _currentSha256, StringComparison.OrdinalIgnoreCase);

    public void Observe(Character current, string sourceSha256)
    {
        _current = current;
        _currentSha256 = sourceSha256;
    }

    public void SaveBaseline(Character saved, string sourceSha256)
    {
        _saved = saved;
        _sourceSha256 = sourceSha256;
    }

    private static bool SameShape(Character? left, Character? right)
    {
        if (left is null || right is null || left.Id != right.Id || left.Name != right.Name) return false;

        var leftBody = left.Body ?? [];
        var rightBody = right.Body ?? [];
        return leftBody.All(pair => pair.Value.Equals(rightBody.GetValueOrDefault(pair.Key, 1))) &&
            rightBody.All(pair => pair.Value.Equals(leftBody.GetValueOrDefault(pair.Key, 1)));
    }
}

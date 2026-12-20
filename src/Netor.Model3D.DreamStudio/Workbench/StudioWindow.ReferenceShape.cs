using System.Diagnostics;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private Action? _restoreShapeHistory;
    private readonly ReferenceShapeGesture _referenceGesture = new();
    private readonly ReferenceShapePresetState _shapePresetState = new();

    private void SetSavedShapeBaseline(Character actor, string hash)
    {
        _shapePresetState.SaveBaseline(actor, hash);
        _shapePresetState.Observe(Actor, _scene.ReferenceSourceSha256 ?? hash);
        UpdateShapeDirtyIndicator();
    }

    private void RefreshShapeDirtyIndicator()
    {
        if (_scene.ReferenceSourceSha256 is { } hash) _shapePresetState.Observe(Actor, hash);
        UpdateShapeDirtyIndicator();
    }

    private void CommitPreviousShape()
    {
        FlushBodyPreview();
        Editor.EndGesture();
    }

    private void UpdateShapeControls(string? gesture = null)
    {
        // 只锁模型内容。读取中仍可切换栏目、操作场景、再次重读。
        _page.IsEnabled = _tab == SceneTab || CanEditModel;
        if (_undo is not null) _undo.IsEnabled = CanShapeMesh && Editor.CanUndo;
        if (_redo is not null) _redo.IsEnabled = CanShapeMesh && Editor.CanRedo;
        if (_openPreset is not null) _openPreset.IsEnabled = CanShapeMesh;
        if (_savePreset is not null) _savePreset.IsEnabled = CanShapeMesh;
        _shape?.Fill(_referenceGesture.ActiveKey ?? gesture);
        if (IsShapeMesh && _shapeLoaded) RefreshShapeDirtyIndicator();
    }

    private bool TryShowReferenceShape(Character actor)
    {
        try
        {
            _scene.ShowReferenceShape(actor);
        }
        catch (Exception ex)
        {
            Trace.TraceError("Studio shape: {0}\n{1}", ex.GetType().Name, ex.StackTrace);
            ReferenceStatus($"调整失败，已保留原参数：{ex.Message}", error: true);
            return false;
        }
        ReferenceStatus("");
        return true;
    }

    private bool ApplyReferenceShape(Character next, string? gesture)
    {
        // 渲染层先校验并尝试替换。成功前不写历史，保留合并中的手势及重做栈。
        var restore = Editor.CaptureHistory();
        if (!TryShowReferenceShape(next))
        {
            if (_referenceGesture.ActiveKey == gesture) _referenceGesture.Clear();
            Editor.EndGesture();
            UpdateShapeControls();
            return false;
        }
        Editor.EditActor(next, gesture);
        _restoreShapeHistory = restore;
        RefreshShapeDirtyIndicator();
        UpdateShapeControls(gesture);
        return true;
    }

    private void MoveShapeHistory(bool redo)
    {
        if (!CanShapeMesh) return;
        EndShapeGesture();
        if (redo ? !Editor.CanRedo : !Editor.CanUndo) return;

        var restore = Editor.CaptureHistory();
        if (redo) Editor.Redo();
        else Editor.Undo();
        if (TryShowReferenceShape(Actor)) _restoreShapeHistory = restore;
        else restore();
        RefreshShapeDirtyIndicator();
        UpdateShapeControls();
    }

    private void RestoreReferenceShape(Character? previous)
    {
        if (_closing) return;
        CancelBodyPreview();
        _shapeLoaded = previous is not null;
        // 延迟错误可能跨越多次拖动或重读，不能用一次撤销猜测画面对应的参数。
        _restoreShapeHistory?.Invoke();
        _restoreShapeHistory = null;
        RefreshShapeDirtyIndicator();
        if (_tab is 0 or 1) DrawPage();
        else UpdateShapeControls();
        ReferenceStatus(previous is null
            ? "渲染失败，当前没有模型。请按 Ctrl+R 重读。"
            : "渲染失败，已恢复上一画面、参数和撤销历史。", error: true);
    }
}

using Avalonia.Controls;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private Grid CameraTools(string title)
    {
        var reset = ActionButton("回全身", _scene.Reset);
        ToolTip.SetTip(reset, "回到初始全身视角");
        return Columns("*,Auto,Auto,Auto", Label(title, 14, true),
            Tool("整脸近景", Arc.ArcIcons.Smile, () => _scene.FocusFace(true)),
            Tool("恢复聚焦前的全身视角", Arc.ArcIcons.ArrowLeft, () => _scene.FocusFace(false)), reset);
    }

    private void ModelPage()
    {
        Add(CameraTools("角色"));
        var list = Choices("角色", Pack.Characters.Select(c => c.Name).ToArray(),
            Array.IndexOf(Pack.Characters, Actor), i =>
            {
                string id = Pack.Characters[i].Id;
                if (id == Actor.Id) return;
                EndShapeGesture();
                Change(() => _editor.Choose(id));
            });
        Add(list, ActionButton(Actor.Id == Pack.StartCharacter ? "当前为启动角色" : "设为启动角色", () =>
        {
            if (Actor.Id != Pack.StartCharacter) Change(() => _editor.Edit(Pack with { StartCharacter = Actor.Id }));
        }));
        AddGroup(BodyGroup.Form);
        AddGroup(BodyGroup.Trunk);
        AddGroup(BodyGroup.Arms);
        AddGroup(BodyGroup.Legs);
    }

    private void FacePage()
    {
        Add(CameraTools("镜头"));
        Slot("发型", "head.hair");
        AddGroup(BodyGroup.Contour);
        AddGroup(BodyGroup.JawEar);
        AddGroup(BodyGroup.Eyes);
        AddGroup(BodyGroup.Brows);
        AddGroup(BodyGroup.Nose);
        AddGroup(BodyGroup.Lips);
        AddGroup(BodyGroup.Skin);
        AddGroup(BodyGroup.BrowColor);
        AddGroup(BodyGroup.IrisColor);
        AddGroup(BodyGroup.LipColor);
    }

    private static string GroupName(BodyGroup group) => group switch
    {
        BodyGroup.Form => "整体",
        BodyGroup.Trunk => "肩胸腰髋",
        BodyGroup.Arms => "臂手",
        BodyGroup.Legs => "腿足",
        BodyGroup.Contour => "头脸轮廓",
        BodyGroup.JawEar => "下颌与耳",
        BodyGroup.Eyes => "眼睑与虹膜",
        BodyGroup.Brows => "眉形",
        BodyGroup.Nose => "鼻形",
        BodyGroup.Lips => "唇形",
        BodyGroup.Skin => "皮肤材质",
        BodyGroup.BrowColor => "眉色",
        BodyGroup.IrisColor => "眼色",
        BodyGroup.LipColor => "唇色",
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    private static string SizeName(string key) => key switch
    {
        "height" => "身高 (cm)", "headScale" => "头部大小",
        "neckLength" => "颈长", "torsoLength" => "躯干长",
        "shoulderWidth" => "肩宽", "shoulderSlope" => "肩斜度",
        "chestWidth" => "胸廓宽度", "chestDepth" => "胸廓厚度",
        "waistWidth" => "腰宽", "waistDepth" => "腰厚",
        "hipWidth" => "髋宽", "hipDepth" => "髋厚",
        "upperArmLength" => "上臂长", "upperArmWidth" => "上臂粗细",
        "forearmLength" => "前臂长", "forearmWidth" => "前臂粗细",
        "palmWidth" => "掌宽", "fingerLength" => "指长",
        "legSpacing" => "腿距", "legLength" => "总腿长",
        "thighLength" => "大腿长", "thighWidth" => "大腿粗细",
        "calfLength" => "小腿长", "calfWidth" => "小腿粗细",
        "footLength" => "脚长", "footWidth" => "脚宽",
        "headWidth" => "头宽", "faceWidth" => "下脸宽", "faceLength" => "脸长",
        "foreheadHeight" => "额头高度", "foreheadDepth" => "额头前突",
        "cheekWidth" => "颧骨宽度", "cheekDepth" => "颧骨前突",
        "jawWidth" => "下颌宽度", "chinLength" => "下巴长度", "chinDepth" => "下巴前突",
        "earHeight" => "耳朵高度", "earSpread" => "耳朵外展",
        "eyeSpacing" => "眼距", "eyeSize" => "眼睛大小", "eyeTilt" => "眼角上扬",
        "eyeDepth" => "眼窝深度", "lidHeight" => "睑裂高度", "irisSize" => "虹膜大小",
        "browHeight" => "眉毛高度", "browArch" => "眉峰高度", "browLength" => "眉毛长度",
        "noseHeight" => "鼻高", "noseBridge" => "鼻梁高度",
        "noseWing" => "鼻翼宽度", "noseTip" => "鼻尖前突",
        "mouthWidth" => "嘴宽", "upperLip" => "上唇厚度", "lowerLip" => "下唇厚度",
        "lipCurve" => "唇峰弧度", "lipDepth" => "嘴唇前突",
        "skinR" => "肤色红", "skinG" => "肤色绿", "skinB" => "肤色蓝",
        "skinLight" => "明暗", "skinWarmth" => "暖度", "skinGloss" => "光泽",
        "browR" => "眉色红", "browG" => "眉色绿", "browB" => "眉色蓝",
        "irisR" => "虹膜红", "irisG" => "虹膜绿", "irisB" => "虹膜蓝",
        "lipR" => "唇色红", "lipG" => "唇色绿", "lipB" => "唇色蓝",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    private void ScenePage()
    {
        Add(Label("坐标参考", 14, true),
            Row(Toggle("地面网格", _scene.ShowGrid, show => _scene.ShowGrid = show),
                Toggle("坐标轴", _scene.ShowAxes, show => _scene.ShowAxes = show)),
            Label($"脚底 Y = 0。主格 {CharacterRig.CentimetersPerUnit:0} cm，每格分四小格。"),
            CameraTools("镜头"), Label("场景内拖动旋转，滚轮缩放。F6 开合面板。"),
            Row(ActionButton("正面", () => _scene.Angle(0)), ActionButton("侧面", () => _scene.Angle(MathF.PI / 2)),
                ActionButton("背面", () => _scene.Angle(MathF.PI))),
            Row(ActionButton("拉远", () => _scene.Magnify(_scene.Zoom / 1.2f)), ActionButton("靠近", () => _scene.Magnify(_scene.Zoom * 1.2f))),
            ActionButton("复位视角与动作", () => { _scene.Reset(); Stop(); }));
        var light = Label($"主光强度  {_scene.Light:0.00}", 14, true);
        Add(light, Range("主光强度", 0, 3, _scene.Light, .05, value =>
        {
            _scene.Light = (float)value;
            light.Text = $"主光强度  {value:0.00}";
        }), Label($"呈现：{_scene.View.Presentation}  ·  {_scene.View.Statistics.Triangles:N0} 三角形"));
    }
}

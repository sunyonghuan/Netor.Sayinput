using Avalonia.Controls;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private Arc.Button CameraMenu()
    {
        var menu = new MenuFlyout();
        void Item(string name, Action action)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (!IsReference || IsShapeMesh)
        {
            Item("整脸近景", () => _scene.FocusFace(true));
            Item("恢复聚焦前的全身视角", () => _scene.FocusFace(false));
        }
        Item("回全身", _scene.Reset);
        Item("正面", () => _scene.Angle(0));
        Item("侧面", () => _scene.Angle(MathF.PI / 2));
        Item("背面", () => _scene.Angle(MathF.PI));
        var button = FlatTool("视角", Arc.ArcIcons.Camera);
        button.Flyout = menu;
        ToolTip.SetTip(button, "切换视角");
        return button;
    }

    private void HairPage() => Slot("发型", "head.hair");

    private void ModelPage()
    {
        AddGroup(BodyGroup.Form);
        AddGroup(BodyGroup.Trunk);
        AddGroup(BodyGroup.Arms);
        AddGroup(BodyGroup.Legs);
        AddGroup(BodyGroup.Skin);
    }

    private void FacePage()
    {
        AddGroup(BodyGroup.Contour);
        AddGroup(BodyGroup.JawEar);
        AddGroup(BodyGroup.Eyes);
        AddGroup(BodyGroup.Brows);
        AddGroup(BodyGroup.Nose);
        AddGroup(BodyGroup.Lips);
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
        "chestWidth" => "胸廓宽度", "chestDepth" => "胸廓厚度", "bustSize" => "胸部大小",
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
        Add(Row(Toggle("地面网格", _scene.ShowGrid, show => _scene.ShowGrid = show),
                Toggle("坐标轴", _scene.ShowAxes, show => _scene.ShowAxes = show)));
        var light = Plain($"主光强度  {_scene.Light:0.00}");
        Add(light, Range("主光强度", 0, 3, _scene.Light, .05, value =>
        {
            _scene.Light = (float)value;
            light.Text = $"主光强度  {value:0.00}";
        }));
    }
}

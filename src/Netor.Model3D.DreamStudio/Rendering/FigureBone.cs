using System.Numerics;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Rendering;

// 每个挂点只求一次绑定姿态到当前姿态的矩阵。人物、衣层都用同一个变换；不包含 Root 的缩放和跳跃。
internal sealed class FigureBone
{
    private readonly FigureBone? _parent;

    public FigureBone(Group joint, FigureBone? parent = null)
    {
        Joint = joint;
        _parent = parent;
        Rest = joint.Position + (parent?.Rest ?? Vector3.Zero);
    }

    public Group Joint { get; }
    public Vector3 Rest { get; }
    public Matrix4x4 Skin { get; private set; }
    public Matrix4x4 ParentSkin => _parent?.Skin ?? Matrix4x4.Identity;

    public void Update()
    {
        var pose = Joint.LocalMatrix;
        if (_parent is not null) pose *= Matrix4x4.CreateTranslation(_parent.Rest) * _parent.Skin;
        Skin = Matrix4x4.CreateTranslation(-Rest) * pose;
    }
}

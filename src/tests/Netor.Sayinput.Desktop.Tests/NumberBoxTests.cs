using System.Reflection;
using Netor.Sayinput.Desktop.Controls;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// NumberBox 继承 TextBox 却没有自己的 ControlTheme。若未覆写 StyleKeyOverride，
/// Avalonia 会按 NumberBox 类型查找主题并失败，控件保留布局尺寸但不绘制任何像素，
/// 界面上表现为「这一行右侧是空白，没有输入框」。
/// </summary>
[TestClass]
public sealed class NumberBoxTests
{
    [TestMethod]
    public void StyleKey_IsOverriddenToReuseTextBoxTheme()
    {
        var property = typeof(NumberBox).GetProperty(
            "StyleKeyOverride",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.IsNotNull(property, "NumberBox 必须覆写 StyleKeyOverride，否则没有 ControlTheme 可用。");
        Assert.AreEqual(typeof(NumberBox), property!.DeclaringType, "StyleKeyOverride 必须在 NumberBox 上覆写。");
    }
}

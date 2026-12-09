using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MultiCards.Controls;

/// <summary>
/// Ribbon 里的一个功能组：上面是内容（一排大按钮 / 小控件），下面一行是组名。
/// 点组名右边的小箭头可以折叠——内容收起来，只留一条带组名的窄条，再点一下展开。
/// 折叠只影响这一组的宽度，组的高度不变，所以不会让整条工具栏跳动。
/// </summary>
public class RibbonGroup : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(RibbonGroup),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(RibbonGroup),
            new PropertyMetadata(null));

    public static readonly DependencyProperty IsCollapsedProperty =
        DependencyProperty.Register(nameof(IsCollapsed), typeof(bool), typeof(RibbonGroup),
            new PropertyMetadata(false));

    /// <summary>组名，显示在组底部（折叠后显示在窄条上）。</summary>
    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    /// <summary>组名前的图标（16×16 坐标系的线稿，颜色由模板决定）。</summary>
    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>是否折叠。</summary>
    public bool IsCollapsed
    {
        get => (bool)GetValue(IsCollapsedProperty);
        set => SetValue(IsCollapsedProperty, value);
    }
}
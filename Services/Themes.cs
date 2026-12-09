using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace MultiCards.Services;

/// <summary>一套皮肤：画布、工具栏、节点外壳、文本区、连线、强调色的完整配色。</summary>
public sealed class Skin
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool IsDark { get; init; }

    public required Brush WindowBg { get; init; }
    public required Brush Canvas { get; init; }
    public required Brush ToolbarBg { get; init; }
    public required Brush ToolbarFg { get; init; }
    public required Brush ToolbarBorder { get; init; }
    public required Brush BtnBg { get; init; }
    public required Brush BtnFg { get; init; }
    public required Brush BtnBorder { get; init; }
    public required Brush BtnHoverBg { get; init; }
    public required Brush BtnHoverBorder { get; init; }
    public required Brush BtnPressBg { get; init; }
    public required Brush Divider { get; init; }
    public required Brush StatusFg { get; init; }

    public required Brush NodeBg { get; init; }
    public required Brush NodeBorder { get; init; }
    public required Brush NodeBorderSelected { get; init; }
    public required Brush TitleBg { get; init; }
    public required Brush TitleBorder { get; init; }
    public required Brush TitleFg { get; init; }

    public required Brush EditorBg { get; init; }
    public required Brush EditorFg { get; init; }
    public required Brush PlaceholderFg { get; init; }
    public required Brush Splitter { get; init; }

    public required Brush PanelBg { get; init; }
    public required Brush PanelBorder { get; init; }
    public required Brush ChipBg { get; init; }
    public required Brush ChipFg { get; init; }
    public required Brush ChipBorder { get; init; }
    public required Brush ChipHover { get; init; }

    public required Brush Accent { get; init; }
    public required Brush Link { get; init; }
    public required Brush LinkSelected { get; init; }

    /// <summary>文本 / Markdown 源码区的默认等宽字体。</summary>
    public string EditorFont { get; init; } = "Consolas, Microsoft YaHei";

    /// <summary>Markdown 预览的正文字体。</summary>
    public string MarkdownFont { get; init; } = "'Segoe UI','Microsoft YaHei',sans-serif";

    public string NodeGlow { get; init; } = "";
}

public static class ThemeManager
{
    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;
    private static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush(C(hex));
        b.Freeze();
        return b;
    }

    private static Brush Gradient(string from, string to, string mid = "")
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        g.GradientStops.Add(new GradientStop(C(from), 0));
        if (!string.IsNullOrEmpty(mid)) g.GradientStops.Add(new GradientStop(C(mid), 0.55));
        g.GradientStops.Add(new GradientStop(C(to), 1));
        g.Freeze();
        return g;
    }

    /// <summary>画布底纹：底色 + 细网格（用于赛博朋克 / 终端风）。</summary>
    private static Brush Grid(Brush baseBrush, string lineColor, double step, double thickness)
    {
        var pen = new Pen(B(lineColor), thickness);
        pen.Freeze();
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(baseBrush, null, new RectangleGeometry(new Rect(0, 0, step, step))));
        drawing.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(step, 0))));
        drawing.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(0, step))));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            Viewport = new Rect(0, 0, step, step),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    private static readonly List<Skin> SkinList = new();

    public static IReadOnlyList<Skin> All => SkinList;

    public static Skin Current { get; private set; } = null!;

    public static Skin Default => SkinList[0];

    public static Skin? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : SkinList.Find(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    static ThemeManager()
    {
        SkinList.Add(new Skin
        {
            Id = "light",
            Name = "浅色",
            Description = "默认的清爽浅色皮肤",
            WindowBg = B("#EEF2F6"),
            Canvas = B("#E7ECF2"),
            ToolbarBg = B("#FFFFFF"),
            ToolbarFg = B("#243447"),
            ToolbarBorder = B("#DDE3EA"),
            BtnBg = B("#FFFFFF"),
            BtnFg = B("#243447"),
            BtnBorder = B("#CBD5E1"),
            BtnHoverBg = B("#EAF2FB"),
            BtnHoverBorder = B("#93C5FD"),
            BtnPressBg = B("#DCEAFB"),
            Divider = B("#E2E8F0"),
            StatusFg = B("#64748B"),
            NodeBg = B("#FFFFFF"),
            NodeBorder = B("#C4CFDB"),
            NodeBorderSelected = B("#3B82F6"),
            TitleBg = B("#F3F6FA"),
            TitleBorder = B("#E3E9F0"),
            TitleFg = B("#1E293B"),
            EditorBg = B("#FFFFFF"),
            EditorFg = B("#1F2937"),
            PlaceholderFg = B("#94A3B8"),
            Splitter = B("#E2E8F0"),
            PanelBg = B("#F8FAFC"),
            PanelBorder = B("#E3E9F0"),
            ChipBg = B("#FFFFFF"),
            ChipFg = B("#334155"),
            ChipBorder = B("#CBD5E1"),
            ChipHover = B("#E8EEF6"),
            Accent = B("#3B82F6"),
            Link = B("#64748B"),
            LinkSelected = B("#2563EB")
        });

        SkinList.Add(new Skin
        {
            Id = "dark",
            Name = "深色",
            Description = "低亮度护眼深色皮肤",
            IsDark = true,
            WindowBg = B("#0F1319"),
            Canvas = B("#14181E"),
            ToolbarBg = B("#1B222B"),
            ToolbarFg = B("#D7E1EC"),
            ToolbarBorder = B("#27313C"),
            BtnBg = B("#232C36"),
            BtnFg = B("#D7E1EC"),
            BtnBorder = B("#33414F"),
            BtnHoverBg = B("#2C3846"),
            BtnHoverBorder = B("#4B6076"),
            BtnPressBg = B("#374657"),
            Divider = B("#2A343F"),
            StatusFg = B("#8FA3B8"),
            NodeBg = B("#1E262F"),
            NodeBorder = B("#384656"),
            NodeBorderSelected = B("#60A5FA"),
            TitleBg = B("#232D38"),
            TitleBorder = B("#2F3B48"),
            TitleFg = B("#E2EBF5"),
            EditorBg = B("#1A222B"),
            EditorFg = B("#DCE6F2"),
            PlaceholderFg = B("#7C8EA3"),
            Splitter = B("#2C3743"),
            PanelBg = B("#1B232C"),
            PanelBorder = B("#2A343F"),
            ChipBg = B("#263140"),
            ChipFg = B("#CFDCEA"),
            ChipBorder = B("#3A4A5C"),
            ChipHover = B("#31404F"),
            Accent = B("#60A5FA"),
            Link = B("#7E93AB"),
            LinkSelected = B("#93C5FD")
        });

        SkinList.Add(new Skin
        {
            Id = "cyberpunk",
            Name = "赛博朋克",
            Description = "霓虹青 / 洋红，深空紫网格背景",
            IsDark = true,
            WindowBg = B("#08050F"),
            Canvas = Grid(Gradient("#0A0614", "#07121F", "#1A0B33"), "#2A0E4F", 44, 1),
            ToolbarBg = B("#0E0A1A"),
            ToolbarFg = B("#9FF7FF"),
            ToolbarBorder = B("#2A1147"),
            BtnBg = B("#160C26"),
            BtnFg = B("#8FF6FF"),
            BtnBorder = B("#3A1B5C"),
            BtnHoverBg = B("#23103A"),
            BtnHoverBorder = B("#FF2D95"),
            BtnPressBg = B("#2B1044"),
            Divider = B("#2A1147"),
            StatusFg = B("#B36BFF"),
            NodeBg = B("#0F0A1B"),
            NodeBorder = B("#00D5E8"),
            NodeBorderSelected = B("#FF2D95"),
            TitleBg = B("#170B28"),
            TitleBorder = B("#2E1350"),
            TitleFg = B("#FF4FD8"),
            EditorBg = B("#0C0716"),
            EditorFg = B("#B9F5FF"),
            PlaceholderFg = B("#6A4A99"),
            Splitter = B("#2A1147"),
            PanelBg = B("#120A20"),
            PanelBorder = B("#2A1147"),
            ChipBg = B("#1A0F2E"),
            ChipFg = B("#7FF2FF"),
            ChipBorder = B("#3A1B5C"),
            ChipHover = B("#290F44"),
            Accent = B("#00F0FF"),
            Link = B("#B14BFF"),
            LinkSelected = B("#FF2D95"),
            EditorFont = "Consolas, Microsoft YaHei",
            MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
        });

        SkinList.Add(new Skin
        {
            Id = "terminal",
            Name = "终端绿",
            Description = "黑底荧光绿，复古终端网格",
            IsDark = true,
            WindowBg = B("#040A06"),
            Canvas = Grid(Gradient("#06100A", "#04100B"), "#0E2A18", 40, 1),
            ToolbarBg = B("#0A1710"),
            ToolbarFg = B("#6BFF9E"),
            ToolbarBorder = B("#14301F"),
            BtnBg = B("#0E2015"),
            BtnFg = B("#7DFFA8"),
            BtnBorder = B("#1C3D28"),
            BtnHoverBg = B("#153024"),
            BtnHoverBorder = B("#2C7A48"),
            BtnPressBg = B("#1B4029"),
            Divider = B("#163524"),
            StatusFg = B("#4FBF79"),
            NodeBg = B("#08130D"),
            NodeBorder = B("#1E4A2E"),
            NodeBorderSelected = B("#33FF77"),
            TitleBg = B("#0C1D13"),
            TitleBorder = B("#1B3D26"),
            TitleFg = B("#9EFFBC"),
            EditorBg = B("#050C08"),
            EditorFg = B("#8CFFAE"),
            PlaceholderFg = B("#3F7A55"),
            Splitter = B("#163524"),
            PanelBg = B("#07120C"),
            PanelBorder = B("#163524"),
            ChipBg = B("#0C2116"),
            ChipFg = B("#8CFFAE"),
            ChipBorder = B("#1E4A2E"),
            ChipHover = B("#143324"),
            Accent = B("#33FF77"),
            Link = B("#2F8F55"),
            LinkSelected = B("#7CFFA5"),
            EditorFont = "Consolas, Microsoft YaHei",
            MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
        });

        SkinList.Add(new Skin
        {
            Id = "parchment",
            Name = "羊皮纸",
            Description = "暖米色纸感，适合长文阅读",
            WindowBg = B("#F3EBDA"),
            Canvas = B("#EDE3CF"),
            ToolbarBg = B("#F8F1E1"),
            ToolbarFg = B("#4A3B2A"),
            ToolbarBorder = B("#D9C9A8"),
            BtnBg = B("#FBF5E7"),
            BtnFg = B("#4A3B2A"),
            BtnBorder = B("#D6C4A2"),
            BtnHoverBg = B("#F1E5CC"),
            BtnHoverBorder = B("#C0A878"),
            BtnPressBg = B("#E9DBBE"),
            Divider = B("#DFD0AF"),
            StatusFg = B("#8A7458"),
            NodeBg = B("#FCF7EA"),
            NodeBorder = B("#C9B792"),
            NodeBorderSelected = B("#A9743A"),
            TitleBg = B("#F2E8D2"),
            TitleBorder = B("#DCCCA9"),
            TitleFg = B("#3E2F20"),
            EditorBg = B("#FDFAF1"),
            EditorFg = B("#3B2E1F"),
            PlaceholderFg = B("#A08F76"),
            Splitter = B("#DCCCA9"),
            PanelBg = B("#F7EFDD"),
            PanelBorder = B("#DFD0AF"),
            ChipBg = B("#FBF5E7"),
            ChipFg = B("#4A3B2A"),
            ChipBorder = B("#D6C4A2"),
            ChipHover = B("#F1E5CC"),
            Accent = B("#A9743A"),
            Link = B("#8A7458"),
            LinkSelected = B("#A9743A"),
            MarkdownFont = "'Georgia','Songti SC','SimSun',serif"
        });

        Current = SkinList[0];
    }

    /// <summary>把皮肤写入应用级资源，XAML 里用 {DynamicResource Theme.XXX} 取。</summary>
    public static void Apply(Skin skin)
    {
        Current = skin;
        var r = Application.Current?.Resources;
        if (r == null) return;

        r["Theme.WindowBg"] = skin.WindowBg;
        r["Theme.Canvas"] = skin.Canvas;
        r["Theme.ToolbarBg"] = skin.ToolbarBg;
        r["Theme.ToolbarFg"] = skin.ToolbarFg;
        r["Theme.ToolbarBorder"] = skin.ToolbarBorder;
        r["Theme.BtnBg"] = skin.BtnBg;
        r["Theme.BtnFg"] = skin.BtnFg;
        r["Theme.BtnBorder"] = skin.BtnBorder;
        r["Theme.BtnHoverBg"] = skin.BtnHoverBg;
        r["Theme.BtnHoverBorder"] = skin.BtnHoverBorder;
        r["Theme.BtnPressBg"] = skin.BtnPressBg;
        r["Theme.Divider"] = skin.Divider;
        r["Theme.StatusFg"] = skin.StatusFg;
        r["Theme.NodeBg"] = skin.NodeBg;
        r["Theme.NodeBorder"] = skin.NodeBorder;
        r["Theme.NodeBorderSelected"] = skin.NodeBorderSelected;
        r["Theme.TitleBg"] = skin.TitleBg;
        r["Theme.TitleBorder"] = skin.TitleBorder;
        r["Theme.TitleFg"] = skin.TitleFg;
        r["Theme.EditorBg"] = skin.EditorBg;
        r["Theme.EditorFg"] = skin.EditorFg;
        r["Theme.PlaceholderFg"] = skin.PlaceholderFg;
        r["Theme.Splitter"] = skin.Splitter;
        r["Theme.PanelBg"] = skin.PanelBg;
        r["Theme.PanelBorder"] = skin.PanelBorder;
        r["Theme.ChipBg"] = skin.ChipBg;
        r["Theme.ChipFg"] = skin.ChipFg;
        r["Theme.ChipBorder"] = skin.ChipBorder;
        r["Theme.ChipHover"] = skin.ChipHover;
        r["Theme.Accent"] = skin.Accent;
        r["Theme.Link"] = skin.Link;
        r["Theme.LinkSelected"] = skin.LinkSelected;
    }
}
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

        SkinList.Add(new Skin
        {
            Id = "aurora",
            Name = "极光",
            Description = "深青极夜，蓝紫渐变上的薄荷荧光",
            IsDark = true,
            WindowBg = B("#04121A"),
            Canvas = Grid(Gradient("#04121A", "#101033", "#0A2436"), "#123045", 46, 1),
            ToolbarBg = B("#071A24"),
            ToolbarFg = B("#9BFFE8"),
            ToolbarBorder = B("#12384A"),
            BtnBg = B("#0B2230"),
            BtnFg = B("#8FF7DA"),
            BtnBorder = B("#1A4E63"),
            BtnHoverBg = B("#12303F"),
            BtnHoverBorder = B("#4DF8C8"),
            BtnPressBg = B("#163A4C"),
            Divider = B("#12384A"),
            StatusFg = B("#5FBFD6"),
            NodeBg = B("#06161F"),
            NodeBorder = B("#1F7284"),
            NodeBorderSelected = B("#4DF8C8"),
            TitleBg = B("#0A202C"),
            TitleBorder = B("#154355"),
            TitleFg = B("#6BFFE0"),
            EditorBg = B("#05141A"),
            EditorFg = B("#D3FFF4"),
            PlaceholderFg = B("#4E8496"),
            Splitter = B("#154355"),
            PanelBg = B("#081C26"),
            PanelBorder = B("#12384A"),
            ChipBg = B("#0D2A38"),
            ChipFg = B("#A8FFEC"),
            ChipBorder = B("#1A4E63"),
            ChipHover = B("#133543"),
            Accent = B("#4DF8C8"),
            Link = B("#5B8CFF"),
            LinkSelected = B("#7C5CFF"),
            MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
        });

        SkinList.Add(new Skin
        {
            Id = "magma",
            Name = "熔岩",
            Description = "焦黑岩底，橙红余烬与炽热描边",
            IsDark = true,
            WindowBg = B("#120403"),
            Canvas = Grid(Gradient("#160504", "#2A0B02", "#1D0603"), "#3A1408", 46, 1),
            ToolbarBg = B("#1A0805"),
            ToolbarFg = B("#FFC48A"),
            ToolbarBorder = B("#41180B"),
            BtnBg = B("#26100A"),
            BtnFg = B("#FFB877"),
            BtnBorder = B("#5A2410"),
            BtnHoverBg = B("#341409"),
            BtnHoverBorder = B("#FF5A1F"),
            BtnPressBg = B("#3D170A"),
            Divider = B("#41180B"),
            StatusFg = B("#C2703A"),
            NodeBg = B("#140705"),
            NodeBorder = B("#6B2A10"),
            NodeBorderSelected = B("#FF6A00"),
            TitleBg = B("#20100A"),
            TitleBorder = B("#4E1F0D"),
            TitleFg = B("#FFB347"),
            EditorBg = B("#100503"),
            EditorFg = B("#FFD9B0"),
            PlaceholderFg = B("#8A5433"),
            Splitter = B("#4E1F0D"),
            PanelBg = B("#180906"),
            PanelBorder = B("#41180B"),
            ChipBg = B("#2A120B"),
            ChipFg = B("#FFC48A"),
            ChipBorder = B("#5A2410"),
            ChipHover = B("#3A1609"),
            Accent = B("#FF8A00"),
            Link = B("#C2410C"),
            LinkSelected = B("#FF3D00"),
            EditorFont = "Consolas, Microsoft YaHei",
            MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
        });

        SkinList.Add(new Skin
        {
            Id = "midnight",
            Name = "午夜蓝",
            Description = "深蓝极夜，冰蓝细线与冷静高光",
            IsDark = true,
            WindowBg = B("#050D1A"),
            Canvas = Grid(Gradient("#061021", "#0A1B33"), "#12294A", 44, 1),
            ToolbarBg = B("#0A1728"),
            ToolbarFg = B("#B6D9FF"),
            ToolbarBorder = B("#16304F"),
            BtnBg = B("#0E2036"),
            BtnFg = B("#A9CEF5"),
            BtnBorder = B("#1E3E63"),
            BtnHoverBg = B("#142A45"),
            BtnHoverBorder = B("#38BDF8"),
            BtnPressBg = B("#17314F"),
            Divider = B("#16304F"),
            StatusFg = B("#6E93BF"),
            NodeBg = B("#08182B"),
            NodeBorder = B("#1F4B78"),
            NodeBorderSelected = B("#38BDF8"),
            TitleBg = B("#0D2138"),
            TitleBorder = B("#17395C"),
            TitleFg = B("#7DD3FC"),
            EditorBg = B("#061324"),
            EditorFg = B("#CFE7FF"),
            PlaceholderFg = B("#4E729B"),
            Splitter = B("#17395C"),
            PanelBg = B("#0A1B2E"),
            PanelBorder = B("#16304F"),
            ChipBg = B("#102A44"),
            ChipFg = B("#B6D9FF"),
            ChipBorder = B("#1E3E63"),
            ChipHover = B("#16334F"),
            Accent = B("#38BDF8"),
            Link = B("#6366F1"),
            LinkSelected = B("#818CF8"),
            MarkdownFont = "'Segoe UI','Microsoft YaHei',sans-serif"
        });

        SkinList.Add(new Skin
        {
            Id = "vaporwave",
            Name = "蒸汽波",
            Description = "紫粉 / 青色渐变，霓虹网格的 80 年代 futurism",
            IsDark = true,
            WindowBg = B("#140826"),
            Canvas = Grid(B("#1E0A34"), "#3AFF71CE", 48, 1),
            ToolbarBg = B("#1C0A30"),
            ToolbarFg = B("#FFD6F5"),
            ToolbarBorder = B("#3D1360"),
            BtnBg = B("#26103F"),
            BtnFg = B("#FFC9F0"),
            BtnBorder = B("#52207D"),
            BtnHoverBg = B("#341452"),
            BtnHoverBorder = B("#FF71CE"),
            BtnPressBg = B("#3E1860"),
            Divider = B("#3D1360"),
            StatusFg = B("#B694E8"),
            NodeBg = B("#170A29"),
            NodeBorder = B("#6B2FA0"),
            NodeBorderSelected = B("#FF71CE"),
            TitleBg = B("#22103A"),
            TitleBorder = B("#3A1458"),
            TitleFg = B("#FF9DE2"),
            EditorBg = B("#120720"),
            EditorFg = B("#FFE3F7"),
            PlaceholderFg = B("#8A63B8"),
            Splitter = B("#3A1458"),
            PanelBg = B("#1A0B2C"),
            PanelBorder = B("#3D1360"),
            ChipBg = B("#2A1245"),
            ChipFg = B("#FFD6F5"),
            ChipBorder = B("#52207D"),
            ChipHover = B("#361552"),
            Accent = B("#00E5FF"),
            Link = B("#FF71CE"),
            LinkSelected = B("#00E5FF"),
            MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
        });

        SkinList.Add(new Skin
        {
            Id = "brass",
            Name = "蒸汽铜",
            Description = "暗铜与黄铜铆钉，维多利亚工坊质感",
            IsDark = true,
            WindowBg = B("#150F08"),
            Canvas = Grid(Gradient("#1A120A", "#2A1C0E"), "#3E2A12", 46, 1),
            ToolbarBg = B("#241A0F"),
            ToolbarFg = B("#E8C87A"),
            ToolbarBorder = B("#4A3418"),
            BtnBg = B("#2E2112"),
            BtnFg = B("#DCBB74"),
            BtnBorder = B("#6B4A1E"),
            BtnHoverBg = B("#3A2A17"),
            BtnHoverBorder = B("#D9A441"),
            BtnPressBg = B("#44311A"),
            Divider = B("#4A3418"),
            StatusFg = B("#9C7A45"),
            NodeBg = B("#1F170D"),
            NodeBorder = B("#7A5525"),
            NodeBorderSelected = B("#FFB000"),
            TitleBg = B("#2A1F10"),
            TitleBorder = B("#4E3717"),
            TitleFg = B("#E8C97A"),
            EditorBg = B("#171008"),
            EditorFg = B("#F0DDB3"),
            PlaceholderFg = B("#8A6E43"),
            Splitter = B("#4E3717"),
            PanelBg = B("#1B140B"),
            PanelBorder = B("#4A3418"),
            ChipBg = B("#332512"),
            ChipFg = B("#E8C87A"),
            ChipBorder = B("#6B4A1E"),
            ChipHover = B("#3F2D16"),
            Accent = B("#D9A441"),
            Link = B("#B8860B"),
            LinkSelected = B("#FFB000"),
            MarkdownFont = "'Georgia','Songti SC','SimSun',serif"
        });

        SkinList.Add(new Skin
        {
            Id = "sakura",
            Name = "樱粉",
            Description = "浅粉纸感，淡青点缀，适合白天长时间书写",
            WindowBg = B("#FDF2F6"),
            Canvas = B("#FBECF2"),
            ToolbarBg = B("#FFF7FA"),
            ToolbarFg = B("#5B2B41"),
            ToolbarBorder = B("#F0D2E0"),
            BtnBg = B("#FFFFFF"),
            BtnFg = B("#5B2B41"),
            BtnBorder = B("#EDC4D6"),
            BtnHoverBg = B("#FDE8F0"),
            BtnHoverBorder = B("#F472B6"),
            BtnPressBg = B("#FBD8E7"),
            Divider = B("#F0D2E0"),
            StatusFg = B("#A2718B"),
            NodeBg = B("#FFFFFF"),
            NodeBorder = B("#EFC5D8"),
            NodeBorderSelected = B("#EC4899"),
            TitleBg = B("#FDECF3"),
            TitleBorder = B("#F2D3E1"),
            TitleFg = B("#9D174D"),
            EditorBg = B("#FFFCFD"),
            EditorFg = B("#43202F"),
            PlaceholderFg = B("#C08FA6"),
            Splitter = B("#F2D3E1"),
            PanelBg = B("#FFF6FA"),
            PanelBorder = B("#F0D2E0"),
            ChipBg = B("#FFFFFF"),
            ChipFg = B("#5B2B41"),
            ChipBorder = B("#EDC4D6"),
            ChipHover = B("#FCE7F1"),
            Accent = B("#EC4899"),
            Link = B("#0EA5A4"),
            LinkSelected = B("#DB2777"),
            MarkdownFont = "'Segoe UI','Microsoft YaHei',sans-serif"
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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace MultiCards.Services;

/// <summary>一套皮肤：画布、工具栏、节点外壳、文本区、连线、强调色的完整配色。</summary>
public sealed class Skin
{
    public string Id { get; init; } = "light";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsDark { get; init; }

    /// <summary>画布底色（纯色或渐变），单独铺在整个视口上。配置里对应 canvas。</summary>
    public Brush CanvasBase { get; init; } = Brushes.White;
    /// <summary>画布网格线颜色；为空表示不要网格。配置里对应 grid。</summary>
    public string? CanvasGridColor { get; init; }
    /// <summary>网格步长（像素）。配置里对应 gridStep。</summary>
    public double CanvasGridStep { get; init; } = 44;
    /// <summary>画布底色刷。渐变要整块铺，所以网格单独一层画。</summary>
    public Brush Canvas => CanvasBase;
    /// <summary>画布网格层：只有线条的半透明底纹，没配网格就是透明的。</summary>
    public Brush CanvasGrid => string.IsNullOrWhiteSpace(CanvasGridColor)
        ? Brushes.Transparent
        : BrushFactory.GridLines(CanvasGridColor!, CanvasGridStep);

    public Brush WindowBg { get; init; } = Brushes.White;
    public Brush ToolbarBg { get; init; } = Brushes.White;
    public Brush ToolbarFg { get; init; } = Brushes.Black;
    public Brush ToolbarBorder { get; init; } = Brushes.Gray;
    public Brush BtnBg { get; init; } = Brushes.White;
    public Brush BtnFg { get; init; } = Brushes.Black;
    public Brush BtnBorder { get; init; } = Brushes.Gray;
    public Brush BtnHoverBg { get; init; } = Brushes.WhiteSmoke;
    public Brush BtnHoverBorder { get; init; } = Brushes.Gray;
    public Brush BtnPressBg { get; init; } = Brushes.LightGray;
    public Brush Divider { get; init; } = Brushes.Gray;
    public Brush StatusFg { get; init; } = Brushes.Gray;

    public Brush NodeBg { get; init; } = Brushes.White;
    public Brush NodeBorder { get; init; } = Brushes.Gray;
    public Brush NodeBorderSelected { get; init; } = Brushes.DodgerBlue;
    public Brush TitleBg { get; init; } = Brushes.WhiteSmoke;
    public Brush TitleBorder { get; init; } = Brushes.Gray;
    public Brush TitleFg { get; init; } = Brushes.Black;

    public Brush EditorBg { get; init; } = Brushes.White;
    public Brush EditorFg { get; init; } = Brushes.Black;
    public Brush PlaceholderFg { get; init; } = Brushes.Gray;
    public Brush Splitter { get; init; } = Brushes.Gray;

    public Brush PanelBg { get; init; } = Brushes.White;
    public Brush PanelBorder { get; init; } = Brushes.Gray;
    public Brush ChipBg { get; init; } = Brushes.White;
    public Brush ChipFg { get; init; } = Brushes.Black;
    public Brush ChipBorder { get; init; } = Brushes.Gray;
    public Brush ChipHover { get; init; } = Brushes.WhiteSmoke;

    public Brush Accent { get; init; } = Brushes.DodgerBlue;
    public Brush Link { get; init; } = Brushes.Gray;
    public Brush LinkSelected { get; init; } = Brushes.DodgerBlue;

    /// <summary>
    /// 工具栏图标颜色。为空（默认）时跟随 <see cref="BtnFg"/>，所以配置里可以不写这一项；
    /// 想单独给图标上色时在 skins.xml 里加 &lt;Color key="ToolIcon"&gt;…&lt;/Color&gt;。
    /// </summary>
    public Brush? ToolIcon { get; init; }

    /// <summary>文本 / Markdown 源码区的默认等宽字体。</summary>
    public string EditorFont { get; init; } = "Consolas, Microsoft YaHei";

    /// <summary>Markdown 预览的正文字体。</summary>
    public string MarkdownFont { get; init; } = "'Segoe UI','Microsoft YaHei',sans-serif";
}

public static class ThemeManager
{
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
        SkinList.AddRange(SkinConfig.Load(CreateBuiltIns()));
        Current = SkinList[0];
    }

    /// <summary>重新读 skins.xml（用户在程序外改了配色后点工具栏的「重载」）。</summary>
    public static void Reload()
    {
        var currentId = Current?.Id;
        var skins = SkinConfig.Load(CreateBuiltIns());
        if (skins.Count == 0) return;

        SkinList.Clear();
        SkinList.AddRange(skins);
        Current = Find(currentId) ?? SkinList[0];
    }

    /// <summary>内置配色：既是没有配置文件时的兜底，也是第一次生成 skins.xml 的模板。</summary>
    private static List<Skin> CreateBuiltIns()
    {
        var b = BrushFactory.B;
        var gradient = BrushFactory.Gradient;

        return new List<Skin>
        {
            new()
            {
                Id = "light",
                Name = "浅色",
                Description = "默认的清爽浅色皮肤",
                CanvasBase = b("#E7ECF2"),
                WindowBg = b("#EEF2F6"),
                ToolbarBg = b("#FFFFFF"),
                ToolbarFg = b("#243447"),
                ToolbarBorder = b("#DDE3EA"),
                BtnBg = b("#FFFFFF"),
                BtnFg = b("#243447"),
                BtnBorder = b("#CBD5E1"),
                BtnHoverBg = b("#EAF2FB"),
                BtnHoverBorder = b("#93C5FD"),
                BtnPressBg = b("#DCEAFB"),
                Divider = b("#E2E8F0"),
                StatusFg = b("#64748B"),
                NodeBg = b("#FFFFFF"),
                NodeBorder = b("#C4CFDB"),
                NodeBorderSelected = b("#3B82F6"),
                TitleBg = b("#F3F6FA"),
                TitleBorder = b("#E3E9F0"),
                TitleFg = b("#1E293B"),
                EditorBg = b("#FFFFFF"),
                EditorFg = b("#1F2937"),
                PlaceholderFg = b("#94A3B8"),
                Splitter = b("#E2E8F0"),
                PanelBg = b("#F8FAFC"),
                PanelBorder = b("#E3E9F0"),
                ChipBg = b("#FFFFFF"),
                ChipFg = b("#334155"),
                ChipBorder = b("#CBD5E1"),
                ChipHover = b("#E8EEF6"),
                Accent = b("#3B82F6"),
                Link = b("#64748B"),
                LinkSelected = b("#2563EB")
            },
            new()
            {
                Id = "dark",
                Name = "深色",
                Description = "低亮度护眼深色皮肤",
                IsDark = true,
                CanvasBase = b("#14181E"),
                WindowBg = b("#0F1319"),
                ToolbarBg = b("#1B222B"),
                ToolbarFg = b("#D7E1EC"),
                ToolbarBorder = b("#27313C"),
                BtnBg = b("#232C36"),
                BtnFg = b("#D7E1EC"),
                BtnBorder = b("#33414F"),
                BtnHoverBg = b("#2C3846"),
                BtnHoverBorder = b("#4B6076"),
                BtnPressBg = b("#374657"),
                Divider = b("#2A343F"),
                StatusFg = b("#8FA3B8"),
                NodeBg = b("#1E262F"),
                NodeBorder = b("#384656"),
                NodeBorderSelected = b("#60A5FA"),
                TitleBg = b("#232D38"),
                TitleBorder = b("#2F3B48"),
                TitleFg = b("#E2EBF5"),
                EditorBg = b("#1A222B"),
                EditorFg = b("#DCE6F2"),
                PlaceholderFg = b("#7C8EA3"),
                Splitter = b("#2C3743"),
                PanelBg = b("#1B232C"),
                PanelBorder = b("#2A343F"),
                ChipBg = b("#263140"),
                ChipFg = b("#CFDCEA"),
                ChipBorder = b("#3A4A5C"),
                ChipHover = b("#31404F"),
                Accent = b("#60A5FA"),
                Link = b("#7E93AB"),
                LinkSelected = b("#93C5FD")
            },
            new()
            {
                Id = "cyberpunk",
                Name = "赛博朋克",
                Description = "霓虹青 / 洋红，深空紫网格背景",
                IsDark = true,
                CanvasBase = gradient("#0A0614", "#07121F", "#1A0B33"),
                CanvasGridColor = "#2A0E4F",
                CanvasGridStep = 44,
                WindowBg = b("#08050F"),
                ToolbarBg = b("#0E0A1A"),
                ToolbarFg = b("#9FF7FF"),
                ToolbarBorder = b("#2A1147"),
                BtnBg = b("#160C26"),
                BtnFg = b("#8FF6FF"),
                BtnBorder = b("#3A1B5C"),
                BtnHoverBg = b("#23103A"),
                BtnHoverBorder = b("#FF2D95"),
                BtnPressBg = b("#2B1044"),
                Divider = b("#2A1147"),
                StatusFg = b("#B36BFF"),
                NodeBg = b("#0F0A1B"),
                NodeBorder = b("#00D5E8"),
                NodeBorderSelected = b("#FF2D95"),
                TitleBg = b("#170B28"),
                TitleBorder = b("#2E1350"),
                TitleFg = b("#FF4FD8"),
                EditorBg = b("#0C0716"),
                EditorFg = b("#B9F5FF"),
                PlaceholderFg = b("#6A4A99"),
                Splitter = b("#2A1147"),
                PanelBg = b("#120A20"),
                PanelBorder = b("#2A1147"),
                ChipBg = b("#1A0F2E"),
                ChipFg = b("#7FF2FF"),
                ChipBorder = b("#3A1B5C"),
                ChipHover = b("#290F44"),
                Accent = b("#00F0FF"),
                Link = b("#B14BFF"),
                LinkSelected = b("#FF2D95"),
                MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
            },
            new()
            {
                Id = "terminal",
                Name = "终端绿",
                Description = "黑底荧光绿，复古终端网格",
                IsDark = true,
                CanvasBase = gradient("#06100A", "#04100B"),
                CanvasGridColor = "#0E2A18",
                CanvasGridStep = 40,
                WindowBg = b("#040A06"),
                ToolbarBg = b("#0A1710"),
                ToolbarFg = b("#6BFF9E"),
                ToolbarBorder = b("#14301F"),
                BtnBg = b("#0E2015"),
                BtnFg = b("#7DFFA8"),
                BtnBorder = b("#1C3D28"),
                BtnHoverBg = b("#153024"),
                BtnHoverBorder = b("#2C7A48"),
                BtnPressBg = b("#1B4029"),
                Divider = b("#163524"),
                StatusFg = b("#4FBF79"),
                NodeBg = b("#08130D"),
                NodeBorder = b("#1E4A2E"),
                NodeBorderSelected = b("#33FF77"),
                TitleBg = b("#0C1D13"),
                TitleBorder = b("#1B3D26"),
                TitleFg = b("#9EFFBC"),
                EditorBg = b("#050C08"),
                EditorFg = b("#8CFFAE"),
                PlaceholderFg = b("#3F7A55"),
                Splitter = b("#163524"),
                PanelBg = b("#07120C"),
                PanelBorder = b("#163524"),
                ChipBg = b("#0C2116"),
                ChipFg = b("#8CFFAE"),
                ChipBorder = b("#1E4A2E"),
                ChipHover = b("#143324"),
                Accent = b("#33FF77"),
                Link = b("#2F8F55"),
                LinkSelected = b("#7CFFA5"),
                MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
            },
            new()
            {
                Id = "parchment",
                Name = "羊皮纸",
                Description = "暖米色纸感，适合长文阅读",
                CanvasBase = b("#EDE3CF"),
                WindowBg = b("#F3EBDA"),
                ToolbarBg = b("#F8F1E1"),
                ToolbarFg = b("#4A3B2A"),
                ToolbarBorder = b("#D9C9A8"),
                BtnBg = b("#FBF5E7"),
                BtnFg = b("#4A3B2A"),
                BtnBorder = b("#D6C4A2"),
                BtnHoverBg = b("#F1E5CC"),
                BtnHoverBorder = b("#C0A878"),
                BtnPressBg = b("#E9DBBE"),
                Divider = b("#DFD0AF"),
                StatusFg = b("#8A7458"),
                NodeBg = b("#FCF7EA"),
                NodeBorder = b("#C9B792"),
                NodeBorderSelected = b("#A9743A"),
                TitleBg = b("#F2E8D2"),
                TitleBorder = b("#DCCCA9"),
                TitleFg = b("#3E2F20"),
                EditorBg = b("#FDFAF1"),
                EditorFg = b("#3B2E1F"),
                PlaceholderFg = b("#A08F76"),
                Splitter = b("#DCCCA9"),
                PanelBg = b("#F7EFDD"),
                PanelBorder = b("#DFD0AF"),
                ChipBg = b("#FBF5E7"),
                ChipFg = b("#4A3B2A"),
                ChipBorder = b("#D6C4A2"),
                ChipHover = b("#F1E5CC"),
                Accent = b("#A9743A"),
                Link = b("#8A7458"),
                LinkSelected = b("#A9743A"),
                MarkdownFont = "'Georgia','Songti SC','SimSun',serif"
            },
            new()
            {
                Id = "aurora",
                Name = "极光",
                Description = "深青极夜，蓝紫渐变上的薄荷荧光",
                IsDark = true,
                CanvasBase = gradient("#04121A", "#101033", "#0A2436"),
                CanvasGridColor = "#123045",
                CanvasGridStep = 46,
                WindowBg = b("#04121A"),
                ToolbarBg = b("#071A24"),
                ToolbarFg = b("#9BFFE8"),
                ToolbarBorder = b("#12384A"),
                BtnBg = b("#0B2230"),
                BtnFg = b("#8FF7DA"),
                BtnBorder = b("#1A4E63"),
                BtnHoverBg = b("#12303F"),
                BtnHoverBorder = b("#4DF8C8"),
                BtnPressBg = b("#163A4C"),
                Divider = b("#12384A"),
                StatusFg = b("#5FBFD6"),
                NodeBg = b("#06161F"),
                NodeBorder = b("#1F7284"),
                NodeBorderSelected = b("#4DF8C8"),
                TitleBg = b("#0A202C"),
                TitleBorder = b("#154355"),
                TitleFg = b("#6BFFE0"),
                EditorBg = b("#05141A"),
                EditorFg = b("#D3FFF4"),
                PlaceholderFg = b("#4E8496"),
                Splitter = b("#154355"),
                PanelBg = b("#081C26"),
                PanelBorder = b("#12384A"),
                ChipBg = b("#0D2A38"),
                ChipFg = b("#A8FFEC"),
                ChipBorder = b("#1A4E63"),
                ChipHover = b("#133543"),
                Accent = b("#4DF8C8"),
                Link = b("#5B8CFF"),
                LinkSelected = b("#7C5CFF"),
                MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
            },
            new()
            {
                Id = "magma",
                Name = "熔岩",
                Description = "焦黑岩底，橙红余烬与炽热描边",
                IsDark = true,
                CanvasBase = gradient("#160504", "#2A0B02", "#1D0603"),
                CanvasGridColor = "#3A1408",
                CanvasGridStep = 46,
                WindowBg = b("#120403"),
                ToolbarBg = b("#1A0805"),
                ToolbarFg = b("#FFC48A"),
                ToolbarBorder = b("#41180B"),
                BtnBg = b("#26100A"),
                BtnFg = b("#FFB877"),
                BtnBorder = b("#5A2410"),
                BtnHoverBg = b("#341409"),
                BtnHoverBorder = b("#FF5A1F"),
                BtnPressBg = b("#3D170A"),
                Divider = b("#41180B"),
                StatusFg = b("#C2703A"),
                NodeBg = b("#140705"),
                NodeBorder = b("#6B2A10"),
                NodeBorderSelected = b("#FF6A00"),
                TitleBg = b("#20100A"),
                TitleBorder = b("#4E1F0D"),
                TitleFg = b("#FFB347"),
                EditorBg = b("#100503"),
                EditorFg = b("#FFD9B0"),
                PlaceholderFg = b("#8A5433"),
                Splitter = b("#4E1F0D"),
                PanelBg = b("#180906"),
                PanelBorder = b("#41180B"),
                ChipBg = b("#2A120B"),
                ChipFg = b("#FFC48A"),
                ChipBorder = b("#5A2410"),
                ChipHover = b("#3A1609"),
                Accent = b("#FF8A00"),
                Link = b("#C2410C"),
                LinkSelected = b("#FF3D00"),
                MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
            },
            new()
            {
                Id = "midnight",
                Name = "午夜蓝",
                Description = "深蓝极夜，冰蓝细线与冷静高光",
                IsDark = true,
                CanvasBase = gradient("#061021", "#0A1B33"),
                CanvasGridColor = "#12294A",
                CanvasGridStep = 44,
                WindowBg = b("#050D1A"),
                ToolbarBg = b("#0A1728"),
                ToolbarFg = b("#B6D9FF"),
                ToolbarBorder = b("#16304F"),
                BtnBg = b("#0E2036"),
                BtnFg = b("#A9CEF5"),
                BtnBorder = b("#1E3E63"),
                BtnHoverBg = b("#142A45"),
                BtnHoverBorder = b("#38BDF8"),
                BtnPressBg = b("#17314F"),
                Divider = b("#16304F"),
                StatusFg = b("#6E93BF"),
                NodeBg = b("#08182B"),
                NodeBorder = b("#1F4B78"),
                NodeBorderSelected = b("#38BDF8"),
                TitleBg = b("#0D2138"),
                TitleBorder = b("#17395C"),
                TitleFg = b("#7DD3FC"),
                EditorBg = b("#061324"),
                EditorFg = b("#CFE7FF"),
                PlaceholderFg = b("#4E729B"),
                Splitter = b("#17395C"),
                PanelBg = b("#0A1B2E"),
                PanelBorder = b("#16304F"),
                ChipBg = b("#102A44"),
                ChipFg = b("#B6D9FF"),
                ChipBorder = b("#1E3E63"),
                ChipHover = b("#16334F"),
                Accent = b("#38BDF8"),
                Link = b("#6366F1"),
                LinkSelected = b("#818CF8"),
                MarkdownFont = "'Segoe UI','Microsoft YaHei',sans-serif"
            },
            new()
            {
                Id = "vaporwave",
                Name = "蒸汽波",
                Description = "紫粉 / 青色霓虹网格，80 年代复古未来",
                IsDark = true,
                CanvasBase = b("#1E0A34"),
                CanvasGridColor = "#3AFF71CE",
                CanvasGridStep = 48,
                WindowBg = b("#140826"),
                ToolbarBg = b("#1C0A30"),
                ToolbarFg = b("#FFD6F5"),
                ToolbarBorder = b("#3D1360"),
                BtnBg = b("#26103F"),
                BtnFg = b("#FFC9F0"),
                BtnBorder = b("#52207D"),
                BtnHoverBg = b("#341452"),
                BtnHoverBorder = b("#FF71CE"),
                BtnPressBg = b("#3E1860"),
                Divider = b("#3D1360"),
                StatusFg = b("#B694E8"),
                NodeBg = b("#170A29"),
                NodeBorder = b("#6B2FA0"),
                NodeBorderSelected = b("#FF71CE"),
                TitleBg = b("#22103A"),
                TitleBorder = b("#3A1458"),
                TitleFg = b("#FF9DE2"),
                EditorBg = b("#120720"),
                EditorFg = b("#FFE3F7"),
                PlaceholderFg = b("#8A63B8"),
                Splitter = b("#3A1458"),
                PanelBg = b("#1A0B2C"),
                PanelBorder = b("#3D1360"),
                ChipBg = b("#2A1245"),
                ChipFg = b("#FFD6F5"),
                ChipBorder = b("#52207D"),
                ChipHover = b("#361552"),
                Accent = b("#00E5FF"),
                Link = b("#FF71CE"),
                LinkSelected = b("#00E5FF"),
                MarkdownFont = "'Cascadia Mono','Consolas','Microsoft YaHei',monospace"
            },
            new()
            {
                Id = "brass",
                Name = "蒸汽铜",
                Description = "暗铜与黄铜铆钉，维多利亚工坊质感",
                IsDark = true,
                CanvasBase = gradient("#1A120A", "#2A1C0E"),
                CanvasGridColor = "#3E2A12",
                CanvasGridStep = 46,
                WindowBg = b("#150F08"),
                ToolbarBg = b("#241A0F"),
                ToolbarFg = b("#E8C87A"),
                ToolbarBorder = b("#4A3418"),
                BtnBg = b("#2E2112"),
                BtnFg = b("#DCBB74"),
                BtnBorder = b("#6B4A1E"),
                BtnHoverBg = b("#3A2A17"),
                BtnHoverBorder = b("#D9A441"),
                BtnPressBg = b("#44311A"),
                Divider = b("#4A3418"),
                StatusFg = b("#9C7A45"),
                NodeBg = b("#1F170D"),
                NodeBorder = b("#7A5525"),
                NodeBorderSelected = b("#FFB000"),
                TitleBg = b("#2A1F10"),
                TitleBorder = b("#4E3717"),
                TitleFg = b("#E8C97A"),
                EditorBg = b("#171008"),
                EditorFg = b("#F0DDB3"),
                PlaceholderFg = b("#8A6E43"),
                Splitter = b("#4E3717"),
                PanelBg = b("#1B140B"),
                PanelBorder = b("#4A3418"),
                ChipBg = b("#332512"),
                ChipFg = b("#E8C87A"),
                ChipBorder = b("#6B4A1E"),
                ChipHover = b("#3F2D16"),
                Accent = b("#D9A441"),
                Link = b("#B8860B"),
                LinkSelected = b("#FFB000"),
                MarkdownFont = "'Georgia','Songti SC','SimSun',serif"
            },
            new()
            {
                Id = "sakura",
                Name = "樱粉",
                Description = "浅粉纸感，淡青点缀，适合白天长时间书写",
                CanvasBase = b("#FBECF2"),
                WindowBg = b("#FDF2F6"),
                ToolbarBg = b("#FFF7FA"),
                ToolbarFg = b("#5B2B41"),
                ToolbarBorder = b("#F0D2E0"),
                BtnBg = b("#FFFFFF"),
                BtnFg = b("#5B2B41"),
                BtnBorder = b("#EDC4D6"),
                BtnHoverBg = b("#FDE8F0"),
                BtnHoverBorder = b("#F472B6"),
                BtnPressBg = b("#FBD8E7"),
                Divider = b("#F0D2E0"),
                StatusFg = b("#A2718B"),
                NodeBg = b("#FFFFFF"),
                NodeBorder = b("#EFC5D8"),
                NodeBorderSelected = b("#EC4899"),
                TitleBg = b("#FDECF3"),
                TitleBorder = b("#F2D3E1"),
                TitleFg = b("#9D174D"),
                EditorBg = b("#FFFCFD"),
                EditorFg = b("#43202F"),
                PlaceholderFg = b("#C08FA6"),
                Splitter = b("#F2D3E1"),
                PanelBg = b("#FFF6FA"),
                PanelBorder = b("#F0D2E0"),
                ChipBg = b("#FFFFFF"),
                ChipFg = b("#5B2B41"),
                ChipBorder = b("#EDC4D6"),
                ChipHover = b("#FCE7F1"),
                Accent = b("#EC4899"),
                Link = b("#0EA5A4"),
                LinkSelected = b("#DB2777"),
                MarkdownFont = "'Segoe UI','Microsoft YaHei',sans-serif"
            }
        };
    }

    /// <summary>把皮肤写入应用级资源，XAML 里用 {DynamicResource Theme.XXX} 取。</summary>
    public static void Apply(Skin skin)
    {
        Current = skin;
        var r = Application.Current?.Resources;
        if (r == null) return;

        r["Theme.WindowBg"] = skin.WindowBg;
        r["Theme.Canvas"] = skin.Canvas;
        r["Theme.CanvasGrid"] = skin.CanvasGrid;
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
        ApplyToolIcons(r, skin);
    }

    private static readonly Brush FallbackToolIcon = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0));

    /// <summary>
    /// 工具栏图标：玻璃亚克力底板 + 渐变描边的字形。
    /// 三个资源都由皮肤推导出来，配置里没有 toolIcon 就跟随按钮文字色，换皮肤整排图标自动变色。
    /// </summary>
    private static void ApplyToolIcons(ResourceDictionary r, Skin skin)
    {
        var fg = ResolveToolIcon(skin);
        var baseColor = (fg as SolidColorBrush)?.Color ?? Color.FromRgb(0xE0, 0xE0, 0xE0);
        var accentColor = (skin.Accent as SolidColorBrush)?.Color ?? baseColor;

        // 字形描边：文字色 → 掺了强调色的文字色，斜向渐变，做出亚克力图标里那根蓝青渐变的感觉
        var stroke = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        stroke.GradientStops.Add(new GradientStop(baseColor, 0));
        stroke.GradientStops.Add(new GradientStop(Mix(baseColor, accentColor, 0.55), 1));
        stroke.Freeze();
        r["Theme.ToolIcon"] = stroke;

        // 玻璃底板：很淡的一层，上缘略亮并混一点强调色（深色皮肤上是淡青玻璃，浅色皮肤上是灰玻璃）
        var plate = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.25, 1) };
        plate.GradientStops.Add(new GradientStop(WithAlpha(baseColor, 0x26), 0));
        plate.GradientStops.Add(new GradientStop(WithAlpha(accentColor, 0x12), 1));
        plate.Freeze();
        r["Theme.ToolIconPlate"] = plate;

        // 底板高光边
        var edge = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        edge.GradientStops.Add(new GradientStop(WithAlpha(baseColor, 0x48), 0));
        edge.GradientStops.Add(new GradientStop(WithAlpha(baseColor, 0x10), 1));
        edge.Freeze();
        r["Theme.ToolIconPlateEdge"] = edge;
    }

    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(0xFF,
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    /// <summary>
    /// 依次取 toolIcon → btnFg → toolbarFg：配置里没写图标色、或写的颜色完全透明（等于看不见）时，
    /// 自动退到按钮文字色，保证任何皮肤下工具栏图标都不会消失。
    /// </summary>
    private static Brush ResolveToolIcon(Skin skin)
    {
        foreach (var candidate in new[] { skin.ToolIcon, skin.BtnFg, skin.ToolbarFg })
        {
            if (candidate == null) continue;
            if (candidate is SolidColorBrush solid && solid.Color.A == 0) continue;
            if (candidate.Opacity <= 0.05) continue;
            return candidate;
        }
        return FallbackToolIcon;
    }
}
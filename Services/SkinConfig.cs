using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using System.Xml.Linq;

namespace MultiCards.Services;

/// <summary>
/// 皮肤配色的外部配置：%LOCALAPPDATA%\MultiCards\skins.xml。
/// 首次运行按内置配色生成，之后用户可以直接改这个文件，在程序里点「重载」即时生效。
/// 每项颜色支持纯色、带透明度、线性渐变、径向渐变，语法见 <see cref="BrushFactory"/>。
/// </summary>
public static class SkinConfig
{
    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiCards");

    public static string FilePath => Path.Combine(Folder, "skins.xml");

    private static readonly PropertyInfo[] BrushProps = typeof(Skin)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.PropertyType == typeof(Brush) && p.CanWrite)
        .OrderBy(p => p.Name, StringComparer.Ordinal)
        .ToArray();

    /// <summary>读配置；文件不存在就先按内置配色写一份。解析失败时退回内置配色。</summary>
    public static List<Skin> Load(IReadOnlyList<Skin> defaults)
    {
        try
        {
            if (!File.Exists(FilePath)) Save(defaults);
        }
        catch (Exception ex)
        {
            Log.Error("生成皮肤配置失败", ex);
        }

        try
        {
            if (!File.Exists(FilePath)) return defaults.ToList();
            var skins = Parse(File.ReadAllText(FilePath), defaults);
            return skins.Count > 0 ? skins : defaults.ToList();
        }
        catch (Exception ex)
        {
            Log.Error("解析皮肤配置失败，改用内置配色", ex);
            return defaults.ToList();
        }
    }

    public static void Save(IEnumerable<Skin> skins)
    {
        Directory.CreateDirectory(Folder);
        var text = BuildXml(skins);
        // 带 BOM，方便用户用记事本打开时正确识别中文
        File.WriteAllText(FilePath, text, new UTF8Encoding(true));
    }

    public static string BuildXml(IEnumerable<Skin> skins)
    {
        var root = new XElement("Skins");

        root.Add(new XComment(" MultiCards 皮肤配色。改完保存，在程序里点工具栏的「重载」即可生效。"));
        root.Add(new XComment(" 颜色写法：#RRGGBB / #AARRGGBB / linear(135): #00F0FF, #FF2D95 / radial: #FFF, #123 "));
        root.Add(new XComment(" canvas 是画布底色，grid 为网格线颜色（留空则无网格），gridStep 为网格大小（像素）。 "));

        foreach (var skin in skins)
        {
            var el = new XElement("Skin",
                new XAttribute("id", skin.Id),
                new XAttribute("name", skin.Name),
                new XAttribute("description", skin.Description),
                new XAttribute("dark", skin.IsDark ? "true" : "false"),
                new XAttribute("canvas", BrushFactory.ToText(skin.CanvasBase)),
                new XAttribute("editorFont", skin.EditorFont),
                new XAttribute("markdownFont", skin.MarkdownFont));

            if (!string.IsNullOrWhiteSpace(skin.CanvasGridColor))
            {
                el.Add(new XAttribute("grid", skin.CanvasGridColor!));
                el.Add(new XAttribute("gridStep", skin.CanvasGridStep.ToString("0.##")));
            }

            foreach (var prop in BrushProps)
            {
                if (string.Equals(prop.Name, "CanvasBase", StringComparison.OrdinalIgnoreCase)) continue;

                // 图标色默认不写：留空即跟随按钮文字色，写了才单独生效
                if (string.Equals(prop.Name, "ToolIcon", StringComparison.OrdinalIgnoreCase) &&
                    prop.GetValue(skin) is null)
                {
                    el.Add(new XComment(" 可选：这句取消注释即可单独指定工具栏图标颜色（不写则跟随 BtnFg）。 "));
                    el.Add(new XComment(" <Color key=\"ToolIcon\" value=\"#8AB4F8\" /> "));
                    continue;
                }

                el.Add(new XElement("Color",
                    new XAttribute("key", prop.Name),
                    new XAttribute("value", BrushFactory.ToText((Brush?)prop.GetValue(skin)))));
            }

            root.Add(el);
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
    }

    public static List<Skin> Parse(string xml, IReadOnlyList<Skin> defaults)
    {
        var result = new List<Skin>();
        if (defaults.Count == 0) return result;

        var doc = XDocument.Parse(xml);
        var root = doc.Root;
        if (root == null) return result;

        foreach (var el in root.Elements().Where(e => e.Name.LocalName.Equals("Skin", StringComparison.OrdinalIgnoreCase)))
        {
            var id = (string?)el.Attribute("id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            id = id!.Trim();

            var isDark = ParseBool((string?)el.Attribute("dark"), null);
            var template = defaults.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
                           ?? defaults.FirstOrDefault(s => s.IsDark == (isDark ?? true))
                           ?? defaults[0];

            // 以模板为底，未在 XML 里列出的项沿用模板
            var skin = Clone(template);
            var props = skin.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            Set(props, skin, "Id", id);
            Set(props, skin, "Name", (string?)el.Attribute("name") ?? template.Name);
            Set(props, skin, "Description", (string?)el.Attribute("description") ?? template.Description);
            if (isDark != null) Set(props, skin, "IsDark", isDark.Value);
            Set(props, skin, "EditorFont", (string?)el.Attribute("editorFont") ?? template.EditorFont);
            Set(props, skin, "MarkdownFont", (string?)el.Attribute("markdownFont") ?? template.MarkdownFont);

            var canvasText = (string?)el.Attribute("canvas");
            if (!string.IsNullOrWhiteSpace(canvasText))
            {
                var canvas = BrushFactory.Parse(canvasText);
                if (canvas != null) Set(props, skin, "CanvasBase", canvas);
                else Log.Warn($"皮肤 {id} 的 canvas「{canvasText}」看不懂，沿用模板");
            }

            var grid = (string?)el.Attribute("grid");
            if (grid != null)
            {
                grid = grid.Trim();
                Set(props, skin, "CanvasGridColor", grid.Length == 0 ? null : grid);
            }

            var stepText = (string?)el.Attribute("gridStep");
            if (!string.IsNullOrWhiteSpace(stepText) &&
                double.TryParse(stepText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var step) && step >= 4)
            {
                Set(props, skin, "CanvasGridStep", step);
            }

            foreach (var colorEl in el.Elements().Where(e => e.Name.LocalName.Equals("Color", StringComparison.OrdinalIgnoreCase)))
            {
                var key = ((string?)colorEl.Attribute("key"))?.Trim();
                var value = ((string?)colorEl.Attribute("value"))?.Trim();
                if (string.IsNullOrEmpty(key) || value == null) continue;

                if (string.Equals(key, "CanvasBase", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn($"皮肤 {id} 里的 CanvasBase 请改用 Skin 的 canvas 属性设置，已忽略");
                    continue;
                }

                var prop = props.FirstOrDefault(p =>
                    p.PropertyType == typeof(Brush) && p.CanWrite &&
                    string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));
                if (prop == null)
                {
                    Log.Warn($"皮肤 {id} 里有个不认识的配色项「{key}」，已忽略");
                    continue;
                }

                var brush = BrushFactory.Parse(value);
                if (brush == null)
                {
                    Log.Warn($"皮肤 {id} 的 {key}「{value}」解析失败，沿用模板值");
                    continue;
                }

                prop.SetValue(skin, brush);
            }

            result.Add(skin);
        }

        return result;
    }

    private static Skin Clone(Skin template)
    {
        var skin = new Skin();
        var props = typeof(Skin).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (var p in props)
        {
            if (p.CanWrite) Set(props, skin, p.Name, p.GetValue(template));
        }
        return skin;
    }

    private static void Set(PropertyInfo[] props, object target, string name, object? value)
    {
        var p = props.FirstOrDefault(x => x.Name == name && x.CanWrite);
        p?.SetValue(target, value);
    }

    private static bool? ParseBool(string? text, bool? fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        return text.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "yes" => true,
            "false" or "0" or "no" => false,
            _ => fallback
        };
    }
}
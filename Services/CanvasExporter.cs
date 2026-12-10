using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using MultiCards.Models;
using SkiaSharp;
using IOPath = System.IO.Path;

namespace MultiCards.Services;

/// <summary>一次导出需要画的东西：可见节点、它们之间的连线、当前皮肤、工程背景图。</summary>
public sealed class ExportScene
{
    public IReadOnlyList<GraphNode> Nodes { get; init; } = Array.Empty<GraphNode>();
    public IReadOnlyList<GraphLink> Links { get; init; } = Array.Empty<GraphLink>();
    public Skin Skin { get; init; } = ThemeManager.Current;

    /// <summary>工程画布背景图（原始字节，可为空）。</summary>
    public byte[]? CanvasBackground { get; init; }

    /// <summary>按 (nodeId, attachmentId) 取节点背景图，可为空。</summary>
    public Func<string, string, byte[]?>? LoadAttachment { get; init; }

    public bool IncludeGrid { get; init; } = true;

    /// <summary>四周留白（世界坐标）。</summary>
    public double Margin { get; init; } = 48;
}

/// <summary>
/// 把画布画成图片或 PDF。用 SkiaSharp 统一出图：PNG 是位图（默认 2 倍分辨率），
/// PDF 是矢量（文字可选可搜，适合打印）。
///
/// 注意：网页节点导不出网页内容（WebView2 的画面不在 WPF 的可渲染树里），
/// 所以这类节点画成「地址 + 说明」的占位，Markdown 节点导出的是去掉标记后的纯文本。
/// </summary>
public static class CanvasExporter
{
    private const float TitleBarHeight = 30f;
    private const float NodeRadius = 8f;
    private const float BodyPadding = 9f;

    #region 对外入口

    public static void ExportPng(string path, ExportScene scene, double scale = 2)
    {
        var bounds = ComputeBounds(scene);
        var width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));

        // 超大画布别把内存打爆：超过 8000 万像素就自动降倍率
        const long maxPixels = 80_000_000L;
        if ((long)width * height > maxPixels)
        {
            var factor = Math.Sqrt(maxPixels / (double)((long)width * height));
            width = Math.Max(1, (int)(width * factor));
            height = Math.Max(1, (int)(height * factor));
            scale = width / Math.Max(1.0, bounds.Width);
        }

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface == null) throw new InvalidOperationException("创建绘图表面失败（图幅可能过大）。");

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        canvas.Scale((float)scale);
        canvas.Translate(-bounds.Left, -bounds.Top);

        Draw(canvas, scene, bounds, maxImageSide: 3200);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data == null) throw new InvalidOperationException("PNG 编码失败。");
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    public static void ExportPdf(string path, ExportScene scene)
    {
        var bounds = ComputeBounds(scene);

        using var stream = File.Create(path);
        using var document = SKDocument.CreatePdf(stream);
        if (document == null) throw new InvalidOperationException("创建 PDF 文档失败。");

        var canvas = document.BeginPage(bounds.Width, bounds.Height);
        canvas.Clear(SKColors.White);
        canvas.Translate(-bounds.Left, -bounds.Top);
        Draw(canvas, scene, bounds, maxImageSide: 2400);
        document.EndPage();
        document.Close();
    }

    #endregion

    #region 场景绘制

    private static SKRect ComputeBounds(ExportScene scene)
    {
        if (scene.Nodes.Count == 0)
            return new SKRect(0, 0, 480, 320);

        var minX = scene.Nodes.Min(n => n.X);
        var minY = scene.Nodes.Min(n => n.Y);
        var maxX = scene.Nodes.Max(n => n.X + n.Width);
        var maxY = scene.Nodes.Max(n => n.Y + EffectiveHeight(n));
        var m = (float)scene.Margin;
        return new SKRect((float)minX - m, (float)minY - m, (float)maxX + m, (float)maxY + m);
    }

    private static void Draw(SKCanvas canvas, ExportScene scene, SKRect bounds, int maxImageSide = int.MaxValue)
    {
        // 1. 画布底色（可能是渐变）
        using (var bg = FillFor(scene.Skin.Canvas, bounds))
        {
            canvas.DrawRect(bounds, bg);
        }

        // 2. 网格
        if (scene.IncludeGrid) DrawGrid(canvas, scene, bounds);

        // 3. 工程背景图（cover 铺满）
        if (scene.CanvasBackground is { Length: > 0 } bytes)
        {
            using var bitmap = SKBitmap.Decode(bytes);
            if (bitmap != null)
            {
                canvas.Save();
                canvas.ClipRect(bounds);
                using var scaled = Downscale(bitmap, maxImageSide);
                DrawCover(canvas, scaled, bounds, 0.9f);
                canvas.Restore();
            }
        }

        // 4. 连线
        var byId = scene.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        using (var linkPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f })
        {
            linkPaint.Color = ToColor(scene.Skin.Link, SKColors.Gray);
            using var arrowPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            arrowPaint.Color = ToColor(scene.Skin.Link, SKColors.Gray);

            foreach (var link in scene.Links)
            {
                if (!byId.TryGetValue(link.SourceNodeId, out var source)) continue;
                if (!byId.TryGetValue(link.TargetNodeId, out var target)) continue;
                DrawLink(canvas, link, source, target, linkPaint, arrowPaint);
            }
        }

        // 5. 节点
        foreach (var node in scene.Nodes) DrawNode(canvas, scene, node);
    }

    private static void DrawGrid(SKCanvas canvas, ExportScene scene, SKRect bounds)
    {
        if (string.IsNullOrWhiteSpace(scene.Skin.CanvasGridColor)) return;
        var color = ParseColor(scene.Skin.CanvasGridColor) ?? SKColors.Transparent;
        if (color.Alpha == 0) return;

        var step = (float)Math.Max(8, scene.Skin.CanvasGridStep);
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        paint.Color = color;

        var startX = (float)Math.Floor(bounds.Left / step) * step;
        for (var x = startX; x <= bounds.Right; x += step)
            canvas.DrawLine(x, bounds.Top, x, bounds.Bottom, paint);

        var startY = (float)Math.Floor(bounds.Top / step) * step;
        for (var y = startY; y <= bounds.Bottom; y += step)
            canvas.DrawLine(bounds.Left, y, bounds.Right, y, paint);
    }

    private static void DrawLink(SKCanvas canvas, GraphLink link, GraphNode source, GraphNode target,
        SKPaint linePaint, SKPaint arrowPaint)
    {
        var start = AnchorPoint(source, link.SourceAnchor);
        var end = AnchorPoint(target, link.TargetAnchor);

        var startNormal = AnchorNormal(link.SourceAnchor);
        var endNormal = AnchorNormal(link.TargetAnchor);

        var distance = Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2));
        var strength = Math.Max(45, Math.Min(distance * 0.5, 240));
        var c1 = new SKPoint((float)(start.X + startNormal.X * strength), (float)(start.Y + startNormal.Y * strength));
        var c2 = new SKPoint((float)(end.X + endNormal.X * strength), (float)(end.Y + endNormal.Y * strength));

        using var path = new SKPath();
        path.MoveTo((float)start.X, (float)start.Y);
        path.CubicTo(c1, c2, new SKPoint((float)end.X, (float)end.Y));
        canvas.DrawPath(path, linePaint);

        // 箭头
        var dx = end.X - c2.X;
        var dy = end.Y - c2.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.1) { dx = endNormal.X; dy = endNormal.Y; len = 1; }
        dx /= len; dy /= len;
        var px = -dy;
        var py = dx;
        var tip = new SKPoint((float)end.X, (float)end.Y);
        var baseCenter = new SKPoint((float)(end.X - dx * 10), (float)(end.Y - dy * 10));

        using var arrow = new SKPath();
        arrow.MoveTo(tip);
        arrow.LineTo((float)(baseCenter.X + px * 4.5), (float)(baseCenter.Y + py * 4.5));
        arrow.LineTo((float)(baseCenter.X - px * 4.5), (float)(baseCenter.Y - py * 4.5));
        arrow.Close();
        canvas.DrawPath(arrow, arrowPaint);
    }

    private static void DrawNode(SKCanvas canvas, ExportScene scene, GraphNode node)
    {
        var height = (float)EffectiveHeight(node);
        var rect = new SKRect((float)node.X, (float)node.Y, (float)(node.X + node.Width), (float)(node.Y + height));

        // 外壳：节点自己的背景色 > 皮肤节点底色
        canvas.Save();
        using (var path = new SKPath())
        {
            path.AddRoundRect(new SKRoundRect(rect, NodeRadius));
            canvas.ClipPath(path, antialias: true);

            using var fill = node.BackgroundColor != null
                ? Solid(ParseColor(node.BackgroundColor) ?? SKColors.White)
                : FillFor(scene.Skin.NodeBg, rect);
            canvas.DrawRect(rect, fill);

            // 节点背景图 + 遮罩
            if (node.BackgroundAttachmentId != null && scene.LoadAttachment != null)
            {
                var data = scene.LoadAttachment(node.Id, node.BackgroundAttachmentId);
                if (data is { Length: > 0 })
                {
                    using var bitmap = SKBitmap.Decode(data);
                    if (bitmap != null) DrawCover(canvas, bitmap, rect, 1f);

                    var overlay = ParseColor(node.BackgroundColor ?? "#000000") ?? SKColors.Black;
                    var alpha = (byte)Math.Clamp(Math.Round(node.BackgroundOverlay * 255), 0, 255);
                    using var mask = Solid(new SKColor(overlay.Red, overlay.Green, overlay.Blue, alpha));
                    canvas.DrawRect(rect, mask);
                }
            }

            // 标题栏
            var titleRect = new SKRect(rect.Left, rect.Top, rect.Right, rect.Top + TitleBarHeight);
            using (var titleFill = FillFor(scene.Skin.TitleBg, titleRect))
            {
                canvas.DrawRect(titleRect, titleFill);
            }
            using (var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1 })
            {
                line.Color = ToColor(scene.Skin.TitleBorder, SKColors.Gray);
                canvas.DrawLine(rect.Left, titleRect.Bottom, rect.Right, titleRect.Bottom, line);
            }

            // 标题文字
            var titleColor = ParseColor(node.TitleColor) ?? ToColor(scene.Skin.TitleFg, SKColors.Black);
            var titleSize = (float)(node.TitleFontSize ?? 12);
            var titleFamily = FirstFamily(node.TitleFontFamily) ?? FirstFamily(scene.Skin.EditorFont);
            DrawText(canvas, node.Title, new SKRect(rect.Left + 10, rect.Top, rect.Right - 10, titleRect.Bottom),
                titleSize, titleColor, titleFamily, TextAlign.LeftMiddle, 1);

            // 正文
            if (!node.IsCollapsed)
            {
                var bodyRect = new SKRect(rect.Left + BodyPadding, titleRect.Bottom + BodyPadding,
                    rect.Right - BodyPadding, rect.Bottom - BodyPadding);

                var bodyColor = ParseColor(node.FontColor)
                                ?? AutoTextColor(node)
                                ?? ToColor(scene.Skin.EditorFg, SKColors.Black);
                var bodySize = (float)(node.FontSize ?? 13);
                var bodyFamily = FirstFamily(node.FontFamily)
                                 ?? (node.NodeKind == NodeKind.Markdown ? FirstFamily(scene.Skin.MarkdownFont) : null)
                                 ?? FirstFamily(scene.Skin.EditorFont);

                var text = BodyTextOf(node);
                if (!string.IsNullOrEmpty(text))
                    DrawText(canvas, text, bodyRect, bodySize, bodyColor, bodyFamily, TextAlign.LeftTop, 0);
            }
        }

        // 外框
        using (var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1 })
        {
            border.Color = ToColor(scene.Skin.NodeBorder, SKColors.Gray);
            canvas.DrawRoundRect(rect, NodeRadius, NodeRadius, border);
        }

        canvas.Restore();
    }

    /// <summary>不同节点类型导出时的正文：文本原样、Markdown 去标记、网页给地址。</summary>
    private static string BodyTextOf(GraphNode node)
    {
        return node.NodeKind switch
        {
            NodeKind.Markdown => MarkdownToPlain(node.Content ?? ""),
            NodeKind.Web => string.IsNullOrWhiteSpace(node.Url)
                ? "（未设置地址）"
                : node.Url!.Trim() + "\n\n（网页内容不参与导出）",
            _ => node.Content ?? ""
        };
    }

    #endregion

    #region 文字

    private enum TextAlign { LeftTop, LeftMiddle }

    /// <summary>按宽度手工折行后逐行画；中文逐字折，英文优先在空格处折。</summary>
    private static void DrawText(SKCanvas canvas, string text, SKRect area, float size, SKColor color,
        string? family, TextAlign align, int maxLines = 0)
    {
        if (area.Width <= 4 || area.Height <= 4) return;

        using var typeface = ResolveTypefaceFor(family, text);
        using var font = new SKFont(typeface, size);
        using var paint = new SKPaint { IsAntialias = true, Color = color };

        var lines = WrapText(text, font, paint, area.Width);
        var lineHeight = size * 1.45f;

        var available = (int)Math.Floor(area.Height / lineHeight);
        var limit = maxLines > 0 ? Math.Min(maxLines, available) : available;
        if (limit <= 0) return;

        canvas.Save();
        canvas.ClipRect(area);
        for (var i = 0; i < lines.Count && i < limit; i++)
        {
            var baseline = align == TextAlign.LeftMiddle
                ? area.Top + (area.Height - size) / 2 + size * 0.85f
                : area.Top + i * lineHeight + size * 0.95f;
            canvas.DrawText(lines[i], area.Left, baseline, SKTextAlign.Left, font, paint);
        }
        canvas.Restore();
    }

    private static List<string> WrapText(string text, SKFont font, SKPaint paint, float maxWidth)
    {
        var result = new List<string>();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');

        foreach (var rawLine in normalized.Split('\n'))
        {
            if (rawLine.Length == 0) { result.Add(""); continue; }

            var line = new StringBuilder();
            var lastSpace = -1;

            foreach (var ch in rawLine)
            {
                line.Append(ch);
                if (ch == ' ') lastSpace = line.Length - 1;

                if (font.MeasureText(line.ToString(), paint) <= maxWidth) continue;

                // 超宽了：优先退到最近的空格，否则就在当前字符处断开
                if (lastSpace > 0)
                {
                    var head = line.ToString(0, lastSpace);
                    var tail = line.ToString(lastSpace + 1, line.Length - lastSpace - 1);
                    result.Add(head.TrimEnd());
                    line.Clear();
                    line.Append(tail);
                    lastSpace = -1;
                }
                else
                {
                    var cut = line.ToString(0, line.Length - 1);
                    if (cut.Length == 0) cut = ch.ToString();
                    result.Add(cut);
                    line.Clear();
                    if (cut.Length < 1) line.Append(ch);
                }
            }

            if (line.Length > 0) result.Add(line.ToString());
        }

        return result;
    }

    /// <summary>
    /// 按内容挑字体：纯英文/数字用节点自己的字体（Consolas 之类等宽更好看）；
    /// 一旦出现中文就换成中文字体，否则等宽字体会把汉字画成方框。
    /// </summary>
    private static SKTypeface ResolveTypefaceFor(string? family, string text)
    {
        return HasCjk(text) ? ResolveTypeface(null) : ResolveTypeface(family);
    }

    private static bool HasCjk(string text)
    {
        foreach (var ch in text)
        {
            if (ch > 0x7F) return true;
        }
        return false;
    }

    private static SKTypeface ResolveTypeface(string? family)
    {
        // 注意：SKTypeface.FromFamilyName 找不到字体时不会返回 null（给的是默认字体），
        // 所以必须用 MatchFamily 才能判断"这个字体到底存不存在"，否则中文会全画成方框。
        var manager = SKFontManager.Default;
        foreach (var candidate in new[] { FirstFamily(family), "Microsoft YaHei", "Microsoft YaHei UI", "Segoe UI", "SimSun" })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var tf = manager.MatchFamily(candidate.Trim());
            if (tf != null) return tf;
        }
        return SKTypeface.CreateDefault();
    }

    /// <summary>"Consolas, Microsoft YaHei" 这种 CSS 字体列表取第一个能用的。</summary>
    private static string? FirstFamily(string? list)
    {
        if (string.IsNullOrWhiteSpace(list)) return null;
        var first = list.Split(',')[0].Trim().Trim('\'', '"');
        return first.Length > 0 ? first : null;
    }

    /// <summary>深底自动配浅字，和 NodeView.AutoTextColor 保持一致。</summary>
    private static SKColor? AutoTextColor(GraphNode node)
    {
        var bg = ParseColor(node.BackgroundColor);
        if (bg == null) return null;

        var luma = (0.299 * bg.Value.Red + 0.587 * bg.Value.Green + 0.114 * bg.Value.Blue) / 255.0;
        return luma < 0.5 ? new SKColor(0xF2, 0xF5, 0xF9) : new SKColor(0x1A, 0x1A, 0x1A);
    }

    private static readonly Regex MdCodeFence = new(@"```[a-zA-Z0-9_+-]*", RegexOptions.Compiled);
    private static readonly Regex MdHeading = new(@"^\s{0,3}#{1,6}\s*", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex MdQuote = new(@"^\s{0,3}>\s?", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex MdImage = new(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex MdLink = new(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex MdEmphasis = new(@"(\*\*|__|\*|_|~~|`)", RegexOptions.Compiled);
    private static readonly Regex MdHtml = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex MdRule = new(@"^\s*([-*_]\s*){3,}$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex MdBullet = new(@"^(\s*)[-*+]\s+", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>Markdown 去标记成纯文本（够导出看清内容就行，不追求完美排版）。</summary>
    private static string MarkdownToPlain(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";

        var text = markdown.Replace("\r\n", "\n");
        text = MdCodeFence.Replace(text, "");
        text = MdImage.Replace(text, "");
        text = MdLink.Replace(text, "$1");
        text = MdHeading.Replace(text, "");
        text = MdQuote.Replace(text, "");
        text = MdRule.Replace(text, "");
        text = MdBullet.Replace(text, "$1• ");
        text = MdEmphasis.Replace(text, "");
        text = MdHtml.Replace(text, "");

        // 压缩多余空行
        while (text.Contains("\n\n\n")) text = text.Replace("\n\n\n", "\n\n");
        return text.Trim();
    }

    #endregion

    #region 几何 / 颜色小工具

    private static double EffectiveHeight(GraphNode node) => node.IsCollapsed ? 30 : node.Height;

    private static (double X, double Y) AnchorPoint(GraphNode node, string side)
    {
        var h = EffectiveHeight(node);
        return side switch
        {
            "Left" => (node.X, node.Y + h / 2),
            "Right" => (node.X + node.Width, node.Y + h / 2),
            "Top" => (node.X + node.Width / 2, node.Y),
            "Bottom" => (node.X + node.Width / 2, node.Y + h),
            _ => (node.X, node.Y + h / 2)
        };
    }

    private static (double X, double Y) AnchorNormal(string side) => side switch
    {
        "Left" => (-1, 0),
        "Right" => (1, 0),
        "Top" => (0, -1),
        "Bottom" => (0, 1),
        _ => (1, 0)
    };

    private static SKPaint Solid(SKColor color) => new() { IsAntialias = true, Color = color };

    private static SKColor ToColor(Brush brush, SKColor fallback)
    {
        switch (brush)
        {
            case SolidColorBrush s:
                return new SKColor(s.Color.R, s.Color.G, s.Color.B, s.Color.A);
            case LinearGradientBrush g when g.GradientStops.Count > 0:
                var c = g.GradientStops[0].Color;
                return new SKColor(c.R, c.G, c.B, c.A);
            default:
                return fallback;
        }
    }

    /// <summary>把 WPF 的纯色 / 线性渐变刷转成 Skia 画笔（渐变按目标矩形映射）。</summary>
    private static SKPaint FillFor(Brush brush, SKRect rect)
    {
        if (brush is LinearGradientBrush gradient && gradient.GradientStops.Count > 1)
        {
            var colors = gradient.GradientStops
                .Select(s => new SKColor(s.Color.R, s.Color.G, s.Color.B, s.Color.A)).ToArray();
            var positions = gradient.GradientStops.Select(s => (float)s.Offset).ToArray();

            var start = new SKPoint(
                (float)(rect.Left + rect.Width * gradient.StartPoint.X),
                (float)(rect.Top + rect.Height * gradient.StartPoint.Y));
            var end = new SKPoint(
                (float)(rect.Left + rect.Width * gradient.EndPoint.X),
                (float)(rect.Top + rect.Height * gradient.EndPoint.Y));

            return new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(start, end, colors, positions, SKShaderTileMode.Clamp)
            };
        }

        return Solid(ToColor(brush, SKColors.White));
    }

    /// <summary>
    /// 背景图按最长边压缩。PDF 里整张原图会被塞进文件，一张 6K 壁纸就能让 PDF 变成十几兆，
    /// 而屏幕上它本来就被铺满裁切，用不到那个分辨率。
    /// </summary>
    private static SKBitmap Downscale(SKBitmap source, int maxSide)
    {
        if (maxSide <= 0 || maxSide == int.MaxValue) return source;

        var longest = Math.Max(source.Width, source.Height);
        if (longest <= maxSide) return source;

        var ratio = (float)maxSide / longest;
        var info = new SKImageInfo(Math.Max(1, (int)(source.Width * ratio)),
            Math.Max(1, (int)(source.Height * ratio)), SKColorType.Rgba8888, SKAlphaType.Premul);
        var target = new SKBitmap(info);

        using var canvas = new SKCanvas(target);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawBitmap(source, new SKRect(0, 0, info.Width, info.Height), paint);
        return target;
    }

    private static void DrawCover(SKCanvas canvas, SKBitmap bitmap, SKRect dest, float opacity)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return;

        var scale = Math.Max(dest.Width / bitmap.Width, dest.Height / bitmap.Height);
        var w = bitmap.Width * scale;
        var h = bitmap.Height * scale;
        var target = new SKRect(dest.Left + (dest.Width - w) / 2, dest.Top + (dest.Height - h) / 2,
            dest.Left + (dest.Width + w) / 2, dest.Top + (dest.Height + h) / 2);

        using var paint = new SKPaint { IsAntialias = true };
        if (opacity < 1f)
        {
            paint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255));
        }
        canvas.DrawBitmap(bitmap, target, paint);
    }

    /// <summary>#RRGGBB / #AARRGGBB（也接受不带 # 的写法）。</summary>
    private static SKColor? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var text = hex.Trim().TrimStart('#');
        try
        {
            if (text.Length == 6 &&
                uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                return new SKColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
            if (text.Length == 8 &&
                uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
            {
                return new SKColor((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24));
            }
        }
        catch
        {
            // 颜色写错就当没设
        }
        return null;
    }

    #endregion
}
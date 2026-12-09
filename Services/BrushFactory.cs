using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace MultiCards.Services;

/// <summary>
/// 颜色 / 画刷的文本化与解析。皮肤配置文件里所有颜色都用这里的语法：
///
///   #RRGGBB              纯色
///   #AARRGGBB            带透明度
///   linear(135): #00F0FF, #FF2D95        线性渐变，括号里是角度（0=从左到右，90=从上到下）
///   linear: #0A0614, #07121F, #1A0B33   渐变，角度默认 135
///   radial: #FFFFFF, #1E3A5F            径向渐变
/// </summary>
public static class BrushFactory
{
    public static Color Color(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;

    public static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush(Color(hex));
        b.Freeze();
        return b;
    }

    public static LinearGradientBrush Gradient(string from, string to, string mid = "", double angle = 45)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        ApplyAngle(brush, angle);
        brush.GradientStops.Add(new GradientStop(Color(from), 0));
        if (!string.IsNullOrEmpty(mid)) brush.GradientStops.Add(new GradientStop(Color(mid), 0.55));
        brush.GradientStops.Add(new GradientStop(Color(to), 1));
        brush.Freeze();
        return brush;
    }

    private static void ApplyAngle(LinearGradientBrush brush, double angle)
    {
        var rad = angle * Math.PI / 180.0;
        var dx = Math.Cos(rad);
        var dy = Math.Sin(rad);
        brush.StartPoint = new Point(0.5 - dx / 2, 0.5 - dy / 2);
        brush.EndPoint = new Point(0.5 + dx / 2, 0.5 + dy / 2);
    }

    /// <summary>画布底纹：只有网格线，底透空（底色单独铺，渐变才不会被切成方块）。</summary>
    public static Brush GridLines(string lineColor, double step, double thickness = 1)
    {
        var pen = new Pen(B(lineColor), thickness);
        pen.Freeze();
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(step, 0))));
        drawing.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(0, step))));
        drawing.Freeze();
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

    /// <summary>画布底纹：底色 + 细网格（整块铺满，不做平铺）。</summary>
    public static Brush Grid(Brush baseBrush, string lineColor, double step, double thickness = 1)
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

    /// <summary>把颜色文本解析成画刷；解析失败返回 null（调用方决定用默认值还是报错）。</summary>
    public static Brush? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();

        if (s.StartsWith("#", StringComparison.Ordinal))
            return TrySolid(s);

        var colon = s.IndexOf(':');
        var head = (colon >= 0 ? s[..colon] : s).Trim().ToLowerInvariant();
        var body = colon >= 0 ? s[(colon + 1)..] : "";

        if (head.StartsWith("linear", StringComparison.Ordinal))
        {
            var angle = 45.0;
            var open = head.IndexOf('(');
            var close = head.IndexOf(')');
            if (open >= 0 && close > open)
            {
                var inner = head[(open + 1)..close].Trim().TrimEnd('°', 'd', 'e', 'g');
                if (double.TryParse(inner, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)) angle = a;
            }

            var colors = SplitColors(body);
            if (colors.Count == 0) return null;
            if (colors.Count == 1) return TrySolid(colors[0]);

            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            ApplyAngle(brush, angle);
            for (var i = 0; i < colors.Count; i++)
                brush.GradientStops.Add(new GradientStop(Color(colors[i]), i / (double)(colors.Count - 1)));
            brush.Freeze();
            return brush;
        }

        if (head.StartsWith("radial", StringComparison.Ordinal))
        {
            var colors = SplitColors(body);
            if (colors.Count == 0) return null;
            if (colors.Count == 1) return TrySolid(colors[0]);

            var brush = new RadialGradientBrush { Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5), RadiusX = 0.75, RadiusY = 0.75 };
            for (var i = 0; i < colors.Count; i++)
                brush.GradientStops.Add(new GradientStop(Color(colors[i]), i / (double)(colors.Count - 1)));
            brush.Freeze();
            return brush;
        }

        // 兜底：交给 WPF 自己认（支持 red / White 这类名字）
        try
        {
            var brush = new SolidColorBrush(Color(s));
            brush.Freeze();
            return brush;
        }
        catch
        {
            return null;
        }
    }

    private static Brush? TrySolid(string hex)
    {
        try
        {
            var brush = new SolidColorBrush(Color(hex));
            brush.Freeze();
            return brush;
        }
        catch
        {
            return null;
        }
    }

    private static List<string> SplitColors(string body) =>
        body.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToList();

    /// <summary>把画刷写回文本，供生成默认配置文件时使用。</summary>
    public static string ToText(Brush? brush)
    {
        switch (brush)
        {
            case null:
                return "#00000000";
            case SolidColorBrush solid:
                return Hex(solid.Color);
            case LinearGradientBrush linear:
            {
                var angle = Math.Atan2(linear.EndPoint.Y - linear.StartPoint.Y, linear.EndPoint.X - linear.StartPoint.X) * 180 / Math.PI;
                var stops = string.Join(", ", linear.GradientStops.Select(g => Hex(g.Color)));
                return $"linear({Math.Round(angle)}): {stops}";
            }
            case RadialGradientBrush radial:
            {
                var stops = string.Join(", ", radial.GradientStops.Select(g => Hex(g.Color)));
                return $"radial: {stops}";
            }
            default:
                return "#00000000";
        }
    }

    public static string Hex(Color c) =>
        c.A == 255
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}
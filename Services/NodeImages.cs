using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace MultiCards.Services;

/// <summary>
/// 节点背景图加载：普通位图直接解码，SVG 用 Svg.Skia 光栅化后再交给 WPF。
/// WPF 自身不支持 SVG，所以这里先把矢量图渲染成位图，尺寸按长边 1200px 控制。
/// </summary>
public static class NodeImages
{
    private const int SvgTargetSize = 1200;

    /// <summary>判断字节流像不像 SVG（有 mime 时以 mime 为准）。</summary>
    public static bool IsSvg(byte[] data, string? mimeOrName)
    {
        if (!string.IsNullOrEmpty(mimeOrName))
        {
            var s = mimeOrName.ToLowerInvariant();
            if (s.Contains("svg")) return true;
        }

        // 嗅探文件头：跳过 BOM、空白、XML 声明与注释
        var limit = Math.Min(data.Length, 4096);
        var text = System.Text.Encoding.UTF8.GetString(data, 0, limit).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
               || (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
                   && text.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) > 0);
    }

    /// <summary>把图片字节转成冻结的 WPF 位图；失败返回 null。</summary>
    public static BitmapSource? Load(byte[] data, string? mimeOrName)
    {
        if (data.Length == 0) return null;
        try
        {
            return IsSvg(data, mimeOrName) ? RenderSvg(data) : DecodeBitmap(data);
        }
        catch (Exception ex)
        {
            Log.Error("背景图解码失败", ex);
            return null;
        }
    }

    private static BitmapSource? DecodeBitmap(byte[] data)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(data);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource? RenderSvg(byte[] data)
    {
        using var svg = new SKSvg();
        using (var stream = new MemoryStream(data))
        {
            svg.Load(stream);
        }

        var picture = svg.Picture;
        if (picture == null) return null;

        var bounds = picture.CullRect;
        var width = bounds.Width > 1 ? bounds.Width : 512;
        var height = bounds.Height > 1 ? bounds.Height : 512;
        var scale = SvgTargetSize / Math.Max(width, height);
        var pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scale));

        using var surface = SKSurface.Create(new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null) return null;

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Scale((float)scale);
        canvas.Translate(-bounds.Left, -bounds.Top);
        canvas.DrawPicture(picture);
        canvas.Flush();

        using var image = surface.Snapshot();
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded == null) return null;
        return DecodeBitmap(encoded.ToArray());
    }

    /// <summary>给 Markdown 预览用的 data URI（SVG 原样内嵌，Chromium 能直接渲染）。</summary>
    public static string ToDataUri(byte[] data, string? mimeOrName)
    {
        var mime = !string.IsNullOrEmpty(mimeOrName) && mimeOrName!.Contains('/')
            ? mimeOrName!
            : (IsSvg(data, mimeOrName) ? "image/svg+xml" : GuessMime(mimeOrName));
        return "data:" + mime + ";base64," + Convert.ToBase64String(data);
    }

    private static string GuessMime(string? nameOrMime)
    {
        var ext = Path.GetExtension(nameOrMime ?? "").ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };
    }

    /// <summary>背景图叠一层半透明遮罩，保证文字可读。</summary>
    public static Brush? BuildBrush(BitmapSource source, Color overlay, double overlayOpacity)
    {
        var group = new DrawingGroup();
        var w = Math.Max(1, source.PixelWidth);
        var h = Math.Max(1, source.PixelHeight);
        var bounds = new System.Windows.Rect(0, 0, w, h);
        group.Children.Add(new ImageDrawing(source, bounds));
        if (overlayOpacity > 0.001)
        {
            var color = overlay;
            color.A = (byte)Math.Clamp((int)Math.Round(overlayOpacity * 255), 0, 255);
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(color), null, new RectangleGeometry(bounds)));
        }

        var brush = new DrawingBrush(group)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center
        };
        brush.Freeze();
        return brush;
    }
}
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MultiCards.Services;

namespace MultiCards.Controls;

/// <summary>
/// 正文图片的独立预览窗口：脱离画布，不参与拖动/缩放，所以没有 airspace 闪烁问题。
/// 内部用 WebView2 承载，SVG 的 SMIL/CSS 动画、GIF 都能真的跑起来；
/// 换掉窗口就销毁，与画布状态零耦合。
/// 双击图片打开；WebView2 初始化失败时退化为系统默认查看器。
/// </summary>
internal sealed class ImagePreviewWindow : Window
{
    private readonly string _tempDir;
    private readonly string _htmlPath;
    private readonly string _imagePath;
    private WebView2? _webView;
    private bool _cleaned;

    private ImagePreviewWindow(MainWindow host, byte[] data, string? mime, string name)
    {
        Title = $"{name} — 预览";
        Width = 960;
        Height = 700;
        MinWidth = 320;
        MinHeight = 240;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = host;
        ShowInTaskbar = true;
        LayoutTransform = new ScaleTransform(1, 1);
        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x14, 0x18));

        _tempDir = Path.Combine(Path.GetTempPath(), "MultiCards.Preview", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _imagePath = Path.Combine(_tempDir, "image" + PickExtension(name, mime));
        _htmlPath = Path.Combine(_tempDir, "preview.html");

        File.WriteAllBytes(_imagePath, data);
        File.WriteAllText(_htmlPath, BuildHtml(Path.GetFileName(_imagePath)), new UTF8Encoding(false));

        var root = new Grid();
        var hint = new TextBlock
        {
            Text = "正在加载预览…",
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9C)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12
        };
        root.Children.Add(hint);
        Content = root;

        Loaded += async (_, _) =>
        {
            try
            {
                var env = await host.WebViews.GetEnvironmentAsync();
                var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x10, 0x14, 0x18) };
                _webView = view;
                root.Children.Add(view);
                await view.EnsureCoreWebView2Async(env);

                if (view.CoreWebView2 == null)
                {
                    hint.Text = "WebView2 初始化失败";
                    return;
                }

                view.NavigationCompleted += async (_, e) =>
                {
                    if (!e.IsSuccess)
                    {
                        hint.Text = "预览加载失败：" + (e.WebErrorStatus.ToString());
                        return;
                    }

                    hint.Visibility = Visibility.Collapsed;
                    try
                    {
                        // 点击图片切换「适应窗口 / 原始尺寸」
                        await view.CoreWebView2.ExecuteScriptAsync(
                            "document.body.addEventListener('click',function(){var i=document.getElementById('i');" +
                            "var fit=i.dataset.fit!=='0';i.dataset.fit=fit?'0':'1';" +
                            "i.style.maxWidth=fit?'none':'100%';i.style.maxHeight=fit?'none':'100%';" +
                            "i.style.cursor=fit?'zoom-out':'zoom-in';});");
                    }
                    catch
                    {
                        // 脚本注入失败不影响看图
                    }
                };
                view.Source = new Uri(_htmlPath);
            }
            catch (Exception ex)
            {
                Log.Error("图片预览窗口初始化失败，改用默认查看器", ex);
                OpenWithShell();
                Close();
            }
        };

        Closed += (_, _) => Cleanup();
    }

    /// <summary>打开一张附件的独立预览窗口。</summary>
    public static void Show(MainWindow host, byte[] data, string? mime, string name)
    {
        if (data.Length == 0) return;
        var window = new ImagePreviewWindow(host, data, mime, name);
        window.Show();
        window.Activate();
    }

    private static string PickExtension(string name, string? mime)
    {
        var ext = Path.GetExtension(name);
        if (!string.IsNullOrWhiteSpace(ext)) return ext.ToLowerInvariant();

        var m = (mime ?? "").ToLowerInvariant();
        if (m.Contains("svg")) return ".svg";
        if (m.Contains("gif")) return ".gif";
        if (m.Contains("webp")) return ".webp";
        if (m.Contains("bmp")) return ".bmp";
        if (m.Contains("jpeg") || m.Contains("jpg")) return ".jpg";
        if (m.Contains("ico")) return ".ico";
        return ".png";
    }

    private static string BuildHtml(string imageFile) => """
<!doctype html>
<html><head><meta charset="utf-8"><title>preview</title>
<style>
  html,body{margin:0;height:100%;background:#101418;}
  body{display:flex;align-items:center;justify-content:center;overflow:auto;}
  img{max-width:100%;max-height:100%;object-fit:contain;cursor:zoom-in;
      border-radius:6px;box-shadow:0 10px 48px rgba(0,0,0,.65);}
</style></head>
<body><img id="i" data-fit="1" src="__IMAGE__" /></body></html>
""".Replace("__IMAGE__", imageFile);

    private void OpenWithShell()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_imagePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("无法用默认程序打开图片", ex);
        }
    }

    private void Cleanup()
    {
        if (_cleaned) return;
        _cleaned = true;

        try
        {
            _webView?.Dispose();
        }
        catch
        {
            // 忽略
        }
        _webView = null;

        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时文件删不掉无所谓
        }
    }
}
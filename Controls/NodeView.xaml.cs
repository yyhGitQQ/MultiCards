using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Wpf;
using MultiCards.Models;
using MultiCards.Services;

namespace MultiCards.Controls;

public partial class NodeView : UserControl
{
    private const double MaxAttachmentBytes = 50L * 1024 * 1024;
    private const double NodeMinWidth = 200;
    private const double NodeMinHeight = 120;
    private const double CollapsedHeight = 30;

    /// <summary>当前是否允许把 WebView2 的 HWND 挂在界面上（卡片越出视口时为 false）。</summary>
    private bool _webContentAllowed = true;

    /// <summary>隐藏预览时代替显示的那句话。</summary>
    private string? _hiddenHint;

    /// <summary>调整尺寸的起点（世界坐标）与起始尺寸。</summary>
    private Point _resizeStartWorld;
    private Size _resizeStartSize;
    private Point _resizeStartPos;

    private readonly MainWindow _host;
    private readonly Debouncer _contentSaver;
    private readonly Debouncer _previewDebouncer;
    private readonly MarkdownPipeline _markdownPipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    private TextBox? _editor;
    private RichTextBox? _richEditor;
    private TextBox? _addressBox;
    private Grid? _webHost;
    private TextBlock? _webPlaceholder;
    private Grid? _mdHost;
    private TextBlock? _mdPlaceholder;
    private WebView2? _webView;
    private WebView2? _mdView;
    private bool _activating;
    private bool _webViewFailed;
    private bool _attachmentsOpen;
    private double _expandedHeight = 240;
    private bool _suppressStyleEvents;
    private BitmapSource? _backgroundBitmap;
    private byte[]? _backgroundBytes;
    private string? _backgroundName;
    private bool _isSelected;

    public GraphNodeRuntime Runtime { get; }
    public GraphNode Node => Runtime.Node;
    public bool IsCollapsed => Node.IsCollapsed;

    public string WebKey => "web:" + Node.Id;
    public string MarkdownKey => "md:" + Node.Id;

    public NodeView(GraphNodeRuntime runtime, MainWindow host)
    {
        Runtime = runtime;
        _host = host;

        InitializeComponent();

        _contentSaver = new Debouncer(TimeSpan.FromMilliseconds(500), SaveContent);
        _previewDebouncer = new Debouncer(TimeSpan.FromMilliseconds(300), RenderPreview);

        var isWeb = Node.NodeKind == NodeKind.Web;
        SaveAddressButton.Visibility = isWeb ? Visibility.Visible : Visibility.Collapsed;
        RestoreAddressButton.Visibility = isWeb ? Visibility.Visible : Visibility.Collapsed;
        StyleButton.Visibility = isWeb ? Visibility.Collapsed : Visibility.Visible;
        InsertImageButton.Visibility = isWeb ? Visibility.Collapsed : Visibility.Visible;

        TitleText.Text = string.IsNullOrWhiteSpace(Node.Title) ? DefaultTitle(Node.NodeKind) : Node.Title;

        BuildContent();
        BuildColorSwatches();
        BuildTitleColorSwatches();
        BuildBgColorSwatches();
        ApplyNodeStyle();
        RefreshChildToggle();
        RefreshAttachmentList();
        ApplyCollapsedVisual();
        UpdateDirtyBadge();
        SetWebContentVisible(true);
    }

    #region 内容构建

    private static string DefaultTitle(NodeKind kind) => kind switch
    {
        NodeKind.Web => "Web 节点",
        NodeKind.Markdown => "Markdown 节点",
        _ => "文本节点"
    };

    private void BuildContent()
    {
        switch (Node.NodeKind)
        {
            case NodeKind.Web:
                BuildWebContent();
                break;
            case NodeKind.Markdown:
                BuildMarkdownContent();
                break;
            default:
                BuildTextContent();
                break;
        }
    }

    private void BuildTextContent()
    {
        // 文本节点用 RichTextBox：正文里可以直接插图片（FlowDocument 的 InlineUIContainer）
        _richEditor = new RichTextBox
        {
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            Background = Brushes.White,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei"),
            FontSize = 13,
            AcceptsTab = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsDocumentEnabled = true
        };

        _richEditor.Document = LoadTextDocument(Node.Content);
        _richEditor.TextChanged += (_, _) => OnEditorChanged();

        _richEditor.AllowDrop = true;
        _richEditor.PreviewDragOver += RichEditor_DragOver;
        _richEditor.PreviewDrop += RichEditor_Drop;

        ContentHost.Children.Add(_richEditor);
    }

    private const string ImageMarkerPrefix = "[[img:";

    /// <summary>[[img:附件id]] 或带尺寸的 [[img:附件id|w=240|h=140]]。</summary>
    private static readonly Regex ImageMarkerRegex = new(
        @"\[\[img:([0-9A-Za-z]+)((?:\|[a-zA-Z]+=[0-9.]+)*)\]\]", RegexOptions.Compiled);

    /// <summary>
    /// 正文持久化格式：纯文本。文字与图片按顺序拼接，图片写成 [[img:附件id]]（可带 |w= |h=）。
    /// 这样内容始终是可读文本，也能被外部工具/数据库直接查看，不用 XAML 序列化。
    /// </summary>
    private string SerializeTextDocument(FlowDocument doc)
    {
        var sb = new System.Text.StringBuilder();
        var first = true;

        foreach (var block in doc.Blocks)
        {
            if (block is not Paragraph p) continue;

            if (!first) sb.Append('\n');
            first = false;

            foreach (var inline in p.Inlines)
            {
                switch (inline)
                {
                    case Run run:
                        sb.Append(run.Text);
                        break;
                    case LineBreak:
                        sb.Append('\n');
                        break;
                    case InlineUIContainer container:
                        AppendInlineUi(sb, container);
                        break;
                }
            }
        }

        return sb.ToString();
    }

    private void AppendInlineUi(System.Text.StringBuilder sb, InlineUIContainer container)
    {
        var image = FindImage(container.Child);
        if (image == null)
        {
            if (container.Child is TextBlock textBlock) sb.Append(textBlock.Text);
            return;
        }

        var imageId = image.Tag as string;

        // 直接 Ctrl+V 粘进来的图片没有附件 id，先落库再记 id
        if (string.IsNullOrEmpty(imageId) && image.Source is BitmapSource bitmapSource)
            imageId = StorePastedImage(image, bitmapSource);

        if (string.IsNullOrEmpty(imageId))
        {
            // 落库失败也不能静默吞掉内容，留个可读提示
            sb.Append("［图片未能保存］");
            return;
        }

        sb.Append(ImageMarkerPrefix).Append(imageId);
        if (image.Width > 0 && !double.IsNaN(image.Width))
        {
            sb.Append("|w=").Append(Math.Round(image.Width));
            if (image.Height > 0 && !double.IsNaN(image.Height))
                sb.Append("|h=").Append(Math.Round(image.Height));
        }
        sb.Append("]]");
    }

    private static Image? FindImage(object? element)
    {
        if (element is Image image) return image;
        if (element is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                var found = FindImage(child);
                if (found != null) return found;
            }
        }
        return null;
    }

    /// <summary>把剪贴板粘贴进来的图片转成 PNG 附件。</summary>
    private string? StorePastedImage(Image image, BitmapSource source)
    {
        try
        {
            if (!_host.HasProject) return null;

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            var data = ms.ToArray();

            var attachment = new NodeAttachment
            {
                Id = Guid.NewGuid().ToString("N"),
                NodeId = Node.Id,
                Name = $"粘贴图片-{DateTime.Now:HHmmss}.png",
                MimeType = "image/png",
                Size = data.Length,
                Data = data
            };
            _host.Db.InsertAttachment(attachment);
            Runtime.Attachments.Add(new NodeAttachment
            {
                Id = attachment.Id,
                NodeId = attachment.NodeId,
                Name = attachment.Name,
                MimeType = attachment.MimeType,
                Size = attachment.Size,
                Data = null
            });

            image.Tag = attachment.Id;
            return attachment.Id;
        }
        catch (Exception ex)
        {
            Log.Error("保存粘贴图片失败", ex);
            return null;
        }
    }

    /// <summary>正文内容可能是纯文本，也可能带 [[img:id]] 图片占位行。</summary>
    private FlowDocument LoadTextDocument(string? content) => BuildDocument(content ?? "");

    private FlowDocument BuildDocument(string text)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0) };

        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            AppendLine(paragraph, line);
            doc.Blocks.Add(paragraph);
        }

        return doc;
    }

    /// <summary>把一行内容拆成文字 / 图片，图片与文字可以混排在同一行。</summary>
    private void AppendLine(Paragraph paragraph, string line)
    {
        var position = 0;

        foreach (Match match in ImageMarkerRegex.Matches(line))
        {
            if (match.Index > position)
                paragraph.Inlines.Add(new Run(line[position..match.Index]));

            var attachmentId = match.Groups[1].Value;
            var width = ReadMarkerNumber(match.Groups[2].Value, "w");
            var height = ReadMarkerNumber(match.Groups[2].Value, "h");

            var loaded = LoadInlineImage(attachmentId);
            if (loaded != null)
            {
                var element = CreateInlineImage(attachmentId, loaded.Value.Image, width, height, loaded.Value.Name);
                paragraph.Inlines.Add(new InlineUIContainer(element)
                {
                    BaselineAlignment = BaselineAlignment.Top
                });
            }
            else
            {
                paragraph.Inlines.Add(new Run($"［图片附件缺失：{attachmentId}］")
                {
                    Foreground = Brushes.IndianRed,
                    FontSize = 11
                });
            }

            position = match.Index + match.Length;
        }

        if (position < line.Length)
            paragraph.Inlines.Add(new Run(line[position..]));
    }

    private static double? ReadMarkerNumber(string options, string key)
    {
        if (string.IsNullOrEmpty(options)) return null;

        foreach (var part in options.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !string.Equals(pair[0], key, StringComparison.OrdinalIgnoreCase)) continue;
            if (double.TryParse(pair[1], out var value) && value > 0) return value;
        }
        return null;
    }

    /// <summary>
    /// 正文图片：Grid 里放 Image + 右下角缩放手柄。手柄平时透明，鼠标移上去才出现，
    /// 拖它改宽高（按原图比例），松手就把 [[img:id|w=..|h=..]] 写回正文。
    /// </summary>
    private FrameworkElement CreateInlineImage(string attachmentId, BitmapSource bitmap, double? width, double? height, string? name)
    {
        var maxWidth = Math.Max(120, Node.Width - 40);

        var image = new Image
        {
            Source = bitmap,
            Tag = attachmentId,
            Stretch = Stretch.Fill,
            MaxHeight = 480,
            ToolTip = string.IsNullOrEmpty(name) ? "双击预览" : name + "（双击预览）"
        };

        // 圆角：与节点卡片一致（8），尺寸小时按短边收窄，避免圆角吃掉整张图
        image.SizeChanged += (_, e) => ApplyRoundedClip(image, e.NewSize);

        if (width is > 0)
        {
            image.Width = width.Value;
            image.Height = height is > 0 ? height.Value : width.Value * bitmap.PixelHeight / bitmap.PixelWidth;
        }
        else
        {
            image.MaxWidth = maxWidth;
        }

        var host = new Grid
        {
            Margin = new Thickness(2, 3, 2, 3),
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        host.Children.Add(image);

        var handle = new Thumb
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Opacity = 0,
            Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x00, 0xE5, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xE0, 0x0B, 0x12, 0x1A)),
            BorderThickness = new Thickness(1),
            ToolTip = "拖动缩放"
        };
        host.Children.Add(handle);

        host.MouseEnter += (_, _) => handle.Opacity = 0.95;
        host.MouseLeave += (_, _) => { if (!handle.IsDragging) handle.Opacity = 0; };

        // 双击图片：开一个脱离画布的独立预览窗口（SVG/GIF 在这里是活的，且与拖动无关）
        host.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            if (e.OriginalSource is Thumb) return;   // 右下角缩放手柄不当成双击
            e.Handled = true;
            OpenInlineImagePreview(attachmentId, name);
        };

        var ratio = bitmap.PixelHeight / (double)Math.Max(1, bitmap.PixelWidth);

        handle.DragStarted += (_, _) =>
        {
            // 把首帧实际尺寸固化下来，后续按增量算
            if (double.IsNaN(image.Width) || image.Width <= 0) image.Width = image.ActualWidth;
            if (double.IsNaN(image.Height) || image.Height <= 0) image.Height = image.ActualHeight;
            image.MaxWidth = double.PositiveInfinity;
            image.MaxHeight = double.PositiveInfinity;
        };

        handle.DragDelta += (_, e) =>
        {
            var limit = Math.Max(160, Node.Width - 40);
            var w = Math.Clamp(image.Width + e.HorizontalChange, 48, limit);
            image.Width = w;
            image.Height = Math.Max(32, w * ratio);
        };

        handle.DragCompleted += (_, _) =>
        {
            handle.Opacity = 0;
            PersistRichContent($"图片已缩放：{Math.Round(image.Width)}×{Math.Round(image.Height)}");
        };

        return host;
    }

    /// <summary>双击正文图片：拉到独立窗口预览（动画图和 GIF 在这里能真的播放）。</summary>
    private void OpenInlineImagePreview(string attachmentId, string? name)
    {
        try
        {
            if (!_host.HasProject) return;

            var loaded = _host.Db.LoadAttachmentData(attachmentId, Node.Id);
            if (loaded == null)
            {
                _host.SetStatusFor("图片附件不存在，无法预览");
                return;
            }

            ImagePreviewWindow.Show(_host, loaded.Value.Data, loaded.Value.Mime, name ?? "图片");
            _host.SetStatusFor("已打开图片预览窗口");
        }
        catch (Exception ex)
        {
            Log.Error("打开图片预览失败", ex);
        }
    }

    /// <summary>正文内嵌图片的统一圆角半径。</summary>
    public const double InlineImageCornerRadius = 4;

    /// <summary>给图片元素套一个圆角裁剪（Clip 用局部坐标，尺寸变了要重建）。</summary>
    private static void ApplyRoundedClip(FrameworkElement element, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        var radius = Math.Min(InlineImageCornerRadius, Math.Min(size.Width, size.Height) / 2);
        element.Clip = new RectangleGeometry(new Rect(0, 0, size.Width, size.Height), radius, radius);
    }

    /// <summary>把当前富文本内容序列化并立即入库（缩放、拖放图片后调用）。</summary>
    private void PersistRichContent(string? status = null)
    {
        if (_richEditor == null) return;

        Node.Content = SerializeTextDocument(_richEditor.Document);
        _contentSaver.Cancel();
        _host.SaveNodeContent(this);
        if (status != null) _host.SetStatusFor(status);
    }

    /// <summary>读取附件图片：返回位图与文件名。</summary>
    private (BitmapSource Image, string Name)? LoadInlineImage(string attachmentId)
    {
        try
        {
            var loaded = _host.HasProject ? _host.Db.LoadAttachmentData(attachmentId, Node.Id) : null;
            if (loaded == null) return null;
            var name = Runtime.Attachments
                .FirstOrDefault(a => string.Equals(a.Id, attachmentId, StringComparison.Ordinal))?.Name ?? "图片";
            var bitmap = NodeImages.Load(loaded.Value.Data, loaded.Value.Mime ?? name);
            return bitmap == null ? null : (bitmap, name);
        }
        catch (Exception ex)
        {
            Log.Error("读取正文图片失败", ex);
            return null;
        }
    }

    private void BuildWebContent()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new Grid { Margin = new Thickness(6, 4, 6, 4) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _addressBox = new TextBox
        {
            Text = Runtime.EffectiveAddress,
            FontSize = 11,
            Padding = new Thickness(4, 2, 4, 2),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        _addressBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                NavigateFromAddressBar();
                e.Handled = true;
            }
        };
        Grid.SetColumn(_addressBox, 0);
        bar.Children.Add(_addressBox);

        var go = new Button
        {
            Content = "前往",
            FontSize = 11,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(4, 0, 0, 0)
        };
        go.Click += (_, _) => NavigateFromAddressBar();
        Grid.SetColumn(go, 1);
        bar.Children.Add(go);

        _webHost = new Grid { Background = Brushes.White, ClipToBounds = true };
        _webPlaceholder = new TextBlock
        {
            Text = WebPlaceholderText,
            Foreground = Brushes.Gray,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(12)
        };
        _webHost.Children.Add(_webPlaceholder);

        grid.Children.Add(bar);
        Grid.SetRow(_webHost, 1);
        grid.Children.Add(_webHost);

        ContentHost.Children.Add(grid);
    }

    private void BuildMarkdownContent()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

        _editor = new TextBox
        {
            Text = Node.Content ?? "",
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            Background = Brushes.White,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei"),
            FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _editor.TextChanged += (_, _) => OnEditorChanged();
        _editor.AllowDrop = true;
        _editor.PreviewDragOver += MarkdownEditor_DragOver;
        _editor.PreviewDrop += MarkdownEditor_Drop;
        Grid.SetColumn(_editor, 0);
        grid.Children.Add(_editor);

        var splitter = new GridSplitter
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        // 分隔条跟皮肤走，避免深色皮肤里出现一条浅灰缝，看着像左右底色不一致
        splitter.SetResourceReference(GridSplitter.BackgroundProperty, "Theme.TitleBorder");
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);

        _mdHost = new Grid { Background = Brushes.Transparent, ClipToBounds = true, Margin = new Thickness(1, 0, 0, 0) };
        _mdPlaceholder = new TextBlock
        {
            Text = MdPlaceholderText,
            Foreground = Brushes.Gray,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12)
        };
        _mdHost.Children.Add(_mdPlaceholder);
        Grid.SetColumn(_mdHost, 2);
        grid.Children.Add(_mdHost);

        ContentHost.Children.Add(grid);
    }

    private void OnEditorChanged()
    {
        if (_richEditor != null)
        {
            Node.Content = SerializeTextDocument(_richEditor.Document);
            _contentSaver.Trigger();
            return;
        }

        if (_editor == null) return;
        Node.Content = _editor.Text;
        _contentSaver.Trigger();
        if (Node.NodeKind == NodeKind.Markdown) _previewDebouncer.Trigger();
    }

    private void SaveContent() => _host.SaveNodeContent(this);

    public void FlushPending()
    {
        _contentSaver.Flush();
        _previewDebouncer.Cancel();
    }

    #endregion

    #region Web / Markdown 视图生命周期

    /// <summary>节点进入视口 / 展开时调用：懒加载 WebView2。</summary>
    public async void Activate()
    {
        if (Node.IsCollapsed || _activating || _webViewFailed) return;
        _activating = true;
        try
        {
            if (Node.NodeKind == NodeKind.Web && _webView == null && _webHost != null)
            {
                var view = await _host.WebViews.AcquireAsync(WebKey, Node.Id, _webHost);
                if (view == null)
                {
                    _webViewFailed = true;
                    ShowWebError();
                    return;
                }

                _webView = view;
                Runtime.WebView = view;
                if (_webPlaceholder != null) _webPlaceholder.Visibility = Visibility.Collapsed;

                var target = Runtime.EffectiveAddress;
                if (string.IsNullOrWhiteSpace(target)) target = "about:blank";
                try { view.CoreWebView2.Navigate(AddressUtil.Normalize(target)); } catch { /* 忽略 */ }

                RefreshAddressBox();
            }
            else if (Node.NodeKind == NodeKind.Markdown && _mdView == null && _mdHost != null)
            {
                var view = await _host.WebViews.AcquireAsync(MarkdownKey, Node.Id, _mdHost);
                if (view == null)
                {
                    _webViewFailed = true;
                    ShowWebError();
                    return;
                }
                _mdView = view;
                if (_mdPlaceholder != null) _mdPlaceholder.Visibility = Visibility.Collapsed;
                RenderPreview();
            }
        }
        catch (Exception ex)
        {
            // async void 里抛出的异常会直接终结进程，这里必须兜住
            _webViewFailed = true;
            Log.Error($"节点 {Node.Title} 激活 WebView 失败", ex);
            var placeholder = Node.NodeKind == NodeKind.Web ? _webPlaceholder : _mdPlaceholder;
            if (placeholder != null)
            {
                placeholder.Text = "WebView2 初始化失败：" + ex.Message
                                   + "\n详细日志：data\\logs\\app.log";
                placeholder.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _activating = false;
            // AcquireAsync 是异步的，可能在主窗口判定"卡片越界、不许挂"之后才挂上，
            // 这里再补一刀，保证越界卡片的 HWND 永远不会盖到功能区上。
            if (!_webContentAllowed) SetWebContentVisible(false, _hiddenHint);
        }
    }

    /// <summary>显示 WebView2 初始化失败原因（含日志路径），避免只看到空白节点。</summary>
    private void ShowWebError()
    {
        var text = "WebView2 初始化失败：" + (WebViewManager.LastError ?? "未知原因")
                   + "\n详细日志：data\\logs\\app.log";

        if (Node.NodeKind == NodeKind.Web && _webPlaceholder != null)
        {
            _webPlaceholder.Text = text;
            _webPlaceholder.Visibility = Visibility.Visible;
        }
        else if (_mdPlaceholder != null)
        {
            _mdPlaceholder.Text = text;
            _mdPlaceholder.Visibility = Visibility.Visible;
        }
    }

    /// <summary>节点折叠 / 移出视口时调用：释放 WebView2。</summary>
    public void Deactivate()
    {
        if (_webView != null)
        {
            _host.WebViews.Release(WebKey);
            _webView = null;
            Runtime.WebView = null;
            if (_webPlaceholder != null)
            {
                _webPlaceholder.Text = "Web 视图已回收（节点移出视口或折叠）";
                _webPlaceholder.Visibility = Visibility.Visible;
            }
        }

        if (_mdView != null)
        {
            _host.WebViews.Release(MarkdownKey);
            _mdView = null;
            if (_mdPlaceholder != null) _mdPlaceholder.Visibility = Visibility.Visible;
        }
    }

    /// <summary>WebView 被 LRU 回收时由 MainWindow 转发。</summary>
    public void OnWebViewEvicted(string key)
    {
        if (string.Equals(key, WebKey, StringComparison.Ordinal))
        {
            _webView = null;
            Runtime.WebView = null;
            if (_webPlaceholder != null)
            {
                _webPlaceholder.Text = "Web 视图已被回收（同时存活实例超过上限）";
                _webPlaceholder.Visibility = Visibility.Visible;
            }
        }
        else if (string.Equals(key, MarkdownKey, StringComparison.Ordinal))
        {
            _mdView = null;
            if (_mdPlaceholder != null) _mdPlaceholder.Visibility = Visibility.Visible;
        }
    }

    /// <summary>拖动节点 / 调整大小时临时隐藏 WebView，避免 HWND 遮挡与闪烁。</summary>
    /// <param name="hint">隐藏时代替预览显示的一句话，不传就用默认的"拖动中"文案。</param>
    public void SetWebContentVisible(bool visible, string? hint = null)
    {
        _webContentAllowed = visible;
        _hiddenHint = hint;
        // WebView2 是 HWND（HwndHost）：父容器 Collapsed 并不能让它消失，
        // 卡片移动时 HWND 的屏幕坐标也不会跟着走，于是预览就“脱离”卡片留在原地。
        // 唯一可靠的隐藏方式是把它从可视树里摘下来，显示时再挂回去（同一控制器重挂，页面状态不丢）。
        try
        {
            if (visible)
            {
                AttachViewer(_mdHost, _mdView);
                AttachViewer(_webHost, _webView);

                if (_webHost != null) _webHost.Visibility = Visibility.Visible;
                if (_mdHost != null) _mdHost.Visibility = Visibility.Visible;
                if (_mdView != null && _mdPlaceholder != null)
                {
                    _mdPlaceholder.Text = MdPlaceholderText;
                    _mdPlaceholder.Visibility = Visibility.Collapsed;
                }
                if (_webView != null && _webPlaceholder != null)
                {
                    _webPlaceholder.Text = WebPlaceholderText;
                    _webPlaceholder.Visibility = Visibility.Collapsed;
                }
                UpdateLayout();
            }
            else
            {
                DetachViewer(_mdView);
                DetachViewer(_webView);

                // 卡片保持可见，用一句提示代替预览，避免拖动时出现一块空白
                if (_mdView != null && _mdPlaceholder != null)
                {
                    _mdPlaceholder.Text = hint ?? "拖动中，预览暂时隐藏";
                    _mdPlaceholder.Visibility = Visibility.Visible;
                }
                if (_webView != null && _webPlaceholder != null)
                {
                    _webPlaceholder.Text = hint ?? "拖动中，视图暂时隐藏";
                    _webPlaceholder.Visibility = Visibility.Visible;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("切换 WebView 可见性失败", ex);
        }
    }

    private static void AttachViewer(Grid? host, WebView2? view)
    {
        if (host == null || view == null) return;
        if (ReferenceEquals(view.Parent, host))
        {
            view.Visibility = Visibility.Visible;
            return;
        }
        if (view.Parent is Panel oldParent) oldParent.Children.Remove(view);
        host.Children.Add(view);
        view.Visibility = Visibility.Visible;
    }

    private static void DetachViewer(WebView2? view)
    {
        if (view?.Parent is Panel parent) parent.Children.Remove(view);
    }

    private const string MdPlaceholderText = "预览未激活（节点不可见时自动回收）";
    private const string WebPlaceholderText = "Web 视图未激活（节点不可见或已折叠时自动回收）";

    public void ApplyWebAddress(string url)
    {
        Runtime.CurrentWebAddress = url;
        UpdateDirtyBadge();
        RefreshAddressBox();
    }

    private void RefreshAddressBox()
    {
        if (_addressBox == null) return;
        if (_addressBox.IsKeyboardFocusWithin) return;
        _addressBox.Text = Runtime.EffectiveAddress;
    }

    private void UpdateDirtyBadge()
    {
        DirtyBadge.Visibility = Node.NodeKind == NodeKind.Web && Runtime.IsDirtyWebLocation
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void NavigateFromAddressBar()
    {
        if (_addressBox == null) return;
        NavigateTemporary(_addressBox.Text);
    }

    /// <summary>地址栏输入 / 节点内点击链接：只改变运行时地址，不写数据库。</summary>
    private void NavigateTemporary(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return;
        var normalized = AddressUtil.Normalize(address);
        Runtime.CurrentWebAddress = normalized;
        UpdateDirtyBadge();
        _webViewFailed = false;

        if (_webView?.CoreWebView2 != null)
        {
            try { _webView.CoreWebView2.Navigate(normalized); }
            catch (Exception ex) { MessageBox.Show("导航失败：" + ex.Message, "Web 节点", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        else
        {
            Activate();
        }
    }

    private void RenderPreview()
    {
        if (_mdView?.CoreWebView2 == null)
        {
            // 预览还没创建时，等 Activate 后会自动渲染
            return;
        }
        try
        {
            var html = MarkdownRenderer.ToHtml(Node.Content ?? "", _markdownPipeline, BuildMarkdownStyle());
            _mdView.CoreWebView2.NavigateToString(ResolveAttachmentImages(html));
        }
        catch
        {
            // 忽略渲染异常
        }
    }

    /// <summary>把正文里的 attachment://id 换成 data URI，预览是离线 HTML，不能直接访问自定义协议。</summary>
    private string ResolveAttachmentImages(string html)
    {
        return Regex.Replace(html, "attachment://([0-9A-Za-z]+)", match =>
        {
            var id = match.Groups[1].Value;
            try
            {
                var loaded = _host.HasProject ? _host.Db.LoadAttachmentData(id, Node.Id) : null;
                if (loaded == null) return match.Value;
                var name = Runtime.Attachments
                    .FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal))?.Name;
                return NodeImages.ToDataUri(loaded.Value.Data, loaded.Value.Mime ?? name);
            }
            catch (Exception ex)
            {
                Log.Error("预览内联图片失败", ex);
                return match.Value;
            }
        });
    }

    private MarkdownStyle BuildMarkdownStyle()
    {
        EnsureBackgroundLoaded();
        var background = _backgroundBytes != null
            ? NodeImages.ToDataUri(_backgroundBytes, _backgroundName)
            : null;

        return MarkdownStyle.Create(
            CurrentSkin,
            Node,
            background,
            string.IsNullOrWhiteSpace(Node.FontFamily) ? CurrentSkin.EditorFont : Node.FontFamily!);
    }

    #endregion

    #region 节点样式（字体 / 字色 / 背景图）

    private static Skin CurrentSkin => ThemeManager.Current;

    /// <summary>皮肤切换后由 MainWindow 调用，重新套用节点自身样式。</summary>
    public void ApplyTheme() => ApplyNodeStyle();

    private void ApplyNodeStyle()
    {
        var skin = CurrentSkin;

        if (_richEditor != null)
        {
            var family = string.IsNullOrWhiteSpace(Node.FontFamily) ? skin.EditorFont : Node.FontFamily!;
            try
            {
                _richEditor.FontFamily = new FontFamily(family);
            }
            catch
            {
                _richEditor.FontFamily = new FontFamily(skin.EditorFont);
            }

            _richEditor.FontSize = Node.FontSize ?? 13;

            var richColor = ParseColor(Node.FontColor);
            if (richColor != null)
                _richEditor.Foreground = new SolidColorBrush(richColor.Value);
            else if (AutoTextColor(Node) is { } richAuto)
                _richEditor.Foreground = new SolidColorBrush(richAuto);
            else
                _richEditor.SetResourceReference(RichTextBox.ForegroundProperty, "Theme.EditorFg");

            ApplyEditorBackground();
        }

        if (_editor != null)
        {
            var family = string.IsNullOrWhiteSpace(Node.FontFamily) ? skin.EditorFont : Node.FontFamily!;
            try
            {
                _editor.FontFamily = new FontFamily(family);
            }
            catch
            {
                _editor.FontFamily = new FontFamily(skin.EditorFont);
            }

            _editor.FontSize = Node.FontSize ?? 13;

            var color = ParseColor(Node.FontColor);
            if (color != null)
                _editor.Foreground = new SolidColorBrush(color.Value);
            else if (AutoTextColor(Node) is { } autoText)
                _editor.Foreground = new SolidColorBrush(autoText);
            else
                _editor.SetResourceReference(TextBox.ForegroundProperty, "Theme.EditorFg");

            ApplyEditorBackground();
        }

        ApplyTitleStyle(skin);

        if (Node.NodeKind == NodeKind.Markdown) RenderPreview();
    }

    /// <summary>标题栏文字的字体 / 字号 / 字色，与正文完全独立。</summary>
    private void ApplyTitleStyle(Skin skin)
    {
        var family = string.IsNullOrWhiteSpace(Node.TitleFontFamily) ? skin.EditorFont : Node.TitleFontFamily!;
        FontFamily fontFamily;
        try
        {
            fontFamily = new FontFamily(family);
        }
        catch
        {
            fontFamily = new FontFamily(skin.EditorFont);
        }

        var size = Node.TitleFontSize ?? 12;
        TitleText.FontFamily = fontFamily;
        TitleText.FontSize = size;
        TitleEdit.FontFamily = fontFamily;
        TitleEdit.FontSize = size;

        var color = ParseColor(Node.TitleColor);
        if (color != null)
        {
            var brush = new SolidColorBrush(color.Value);
            TitleText.Foreground = brush;
            TitleEdit.Foreground = brush;
        }
        else
        {
            TitleText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TitleFg");
            TitleEdit.SetResourceReference(TextBox.ForegroundProperty, "Theme.TitleFg");
        }
    }

    private void ApplyEditorBackground()
    {
        // 背景色是底色；设了背景图时，它同时充当压在图上的遮罩色（没有就按皮肤取黑/白）
        var color = ParseColor(Node.BackgroundColor);
        var bitmap = EnsureBackgroundLoaded();
        var overlay = color ?? (CurrentSkin.IsDark ? Colors.Black : Colors.White);

        if (_richEditor != null)
        {
            if (bitmap != null)
                _richEditor.Background = NodeImages.BuildBrush(bitmap, overlay, Node.BackgroundOverlay);
            else if (color != null)
                _richEditor.Background = new SolidColorBrush(color.Value);
            else
                _richEditor.SetResourceReference(RichTextBox.BackgroundProperty, "Theme.EditorBg");
        }

        if (_editor == null) return;

        if (bitmap != null)
            _editor.Background = NodeImages.BuildBrush(bitmap, overlay, Node.BackgroundOverlay);
        else if (color != null)
            _editor.Background = new SolidColorBrush(color.Value);
        else
            _editor.SetResourceReference(TextBox.BackgroundProperty, "Theme.EditorBg");

        // 预览宿主（WebView2 未渲染或内容不满一屏时露出的那层）跟源码框同色，
        // 否则默认状态下左边深、右边白，看着像两个节点拼在一起
        if (_mdHost != null)
        {
            if (color != null)
                _mdHost.Background = new SolidColorBrush(color.Value);
            else
                _mdHost.SetResourceReference(Panel.BackgroundProperty, "Theme.EditorBg");
        }
    }

    /// <summary>按附件 id 懒加载背景图（位图或 SVG 光栅化）。</summary>
    private BitmapSource? EnsureBackgroundLoaded()
    {
        if (_backgroundBitmap != null) return _backgroundBitmap;
        if (string.IsNullOrWhiteSpace(Node.BackgroundAttachmentId)) return null;

        try
        {
            var loaded = _host.HasProject
                ? _host.Db.LoadAttachmentData(Node.BackgroundAttachmentId!, Node.Id)
                : null;
            if (loaded == null) return null;

            _backgroundBytes = loaded.Value.Data;
            _backgroundName = Runtime.Attachments
                .FirstOrDefault(a => string.Equals(a.Id, Node.BackgroundAttachmentId, StringComparison.Ordinal))?.Name;
            _backgroundBitmap = NodeImages.Load(_backgroundBytes, loaded.Value.Mime ?? _backgroundName);
        }
        catch (Exception ex)
        {
            Log.Error($"节点 {Node.Title} 背景图加载失败", ex);
        }

        return _backgroundBitmap;
    }

    private void BuildColorSwatches()
    {
        string[] presets =
        {
            "#FFFFFF", "#0F172A", "#475569", "#94A3B8",
            "#2563EB", "#00E5FF", "#FF2D95", "#33FF77",
            "#FDE047", "#F97316", "#A855F7", "#B91C1C"
        };

        foreach (var hex in presets)
        {
            var color = ParseColor(hex) ?? Colors.Black;
            var swatch = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 5, 5),
                Background = new SolidColorBrush(color),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "Theme.ChipBorder");
            swatch.MouseLeftButtonDown += (_, e) =>
            {
                ApplyFontColor(color);
                e.Handled = true;
            };
            ColorSwatches.Children.Add(swatch);
        }
    }

    /// <summary>标题颜色色块（比正文少一些，够用即可）。</summary>
    private void BuildTitleColorSwatches()
    {
        string[] presets =
        {
            "#FFFFFF", "#0F172A", "#94A3B8", "#00E5FF",
            "#FF2D95", "#33FF77", "#FDE047", "#F97316"
        };

        foreach (var hex in presets)
        {
            var color = ParseColor(hex) ?? Colors.Black;
            var swatch = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 5, 5),
                Background = new SolidColorBrush(color),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "Theme.ChipBorder");
            swatch.MouseLeftButtonDown += (_, e) =>
            {
                ApplyTitleColor(color);
                e.Handled = true;
            };
            TitleColorSwatches.Children.Add(swatch);
        }
    }

    /// <summary>背景色色板：深色打底 + 几个高饱和，配合深色皮肤和浅色皮肤都能用。</summary>
    private void BuildBgColorSwatches()
    {
        string[] presets =
        {
            "#0B1020", "#111827", "#1E293B", "#334155",
            "#0F172A", "#F8FAFC", "#FDE68A", "#FBCFE8",
            "#0E4D64", "#3B0764", "#7F1D1D", "#14532D"
        };

        foreach (var hex in presets)
        {
            var color = ParseColor(hex) ?? Colors.Black;
            var swatch = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 5, 5),
                Background = new SolidColorBrush(color),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "Theme.ChipBorder");
            swatch.MouseLeftButtonDown += (_, e) =>
            {
                ApplyBackgroundColor(color);
                e.Handled = true;
            };
            BgColorSwatches.Children.Add(swatch);
        }
    }

    private void ChildToggleButton_Click(object sender, RoutedEventArgs e) => _host.ToggleChildren(this);

    /// <summary>被祖先卡片收起时整体隐藏（连线由 MainWindow 统一处理）。</summary>
    public void SetHidden(bool hidden)
    {
        if (hidden)
        {
            Deactivate();
            Visibility = Visibility.Collapsed;
            return;
        }

        Visibility = Visibility.Visible;
    }

    /// <summary>刷新标题栏上的「子卡片」按钮：没有子卡片就不显示。</summary>
    public void RefreshChildToggle()
    {
        var count = _host.ChildCount(Node.Id);
        if (count <= 0)
        {
            ChildToggleButton.Visibility = Visibility.Collapsed;
            return;
        }

        ChildToggleButton.Visibility = Visibility.Visible;
        ChildToggleButton.Content = Node.IsChildrenCollapsed ? $"⊞{count}" : "⊟";
        ChildToggleButton.ToolTip = Node.IsChildrenCollapsed
            ? $"展开 {count} 个子卡片"
            : $"收起 {count} 个子卡片";

        if (Node.IsChildrenCollapsed)
            ChildToggleButton.SetResourceReference(Control.ForegroundProperty, "Theme.Accent");
        else
            ChildToggleButton.ClearValue(Control.ForegroundProperty);
    }

    #region 正文插图

    private void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        if (!_host.HasProject)
        {
            MessageBox.Show("请先新建或打开一个工程。", "插入图片", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择要插入正文的图片",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        var info = new FileInfo(dialog.FileName);
        if (info.Length > 20L * 1024 * 1024)
        {
            MessageBox.Show("图片请控制在 20MB 以内。", "插入图片", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var data = File.ReadAllBytes(dialog.FileName);
        var mime = MimeTypes.FromFileName(info.Name);
        var bitmap = NodeImages.Load(data, mime);
        if (bitmap == null)
        {
            MessageBox.Show("这个文件无法作为图片解析。", "插入图片", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var attachmentId = StoreAttachment(info, data, mime);

        if (Node.NodeKind == NodeKind.Markdown)
        {
            InsertMarkdownImage(attachmentId, info.Name);
        }
        else
        {
            InsertRichImage(attachmentId, bitmap);
        }

        _host.SetStatusFor($"已插入图片：{info.Name}");
    }

    /// <summary>图片存成节点附件，正文里只留一个 id 引用，工程仍是单文件 db。</summary>
    private string StoreAttachment(FileInfo info, byte[] data, string mime)
    {
        var attachment = new NodeAttachment
        {
            Id = Guid.NewGuid().ToString("N"),
            NodeId = Node.Id,
            Name = info.Name,
            MimeType = mime,
            Size = data.Length,
            Data = data
        };
        _host.Db.InsertAttachment(attachment);
        Runtime.Attachments.Add(new NodeAttachment
        {
            Id = attachment.Id,
            NodeId = attachment.NodeId,
            Name = attachment.Name,
            MimeType = attachment.MimeType,
            Size = attachment.Size,
            Data = null
        });
        RefreshAttachmentList();
        return attachment.Id;
    }

    private void InsertRichImage(string attachmentId, BitmapSource bitmap)
    {
        if (_richEditor == null) return;

        var element = CreateInlineImage(attachmentId, bitmap, null, null, null);
        var caret = _richEditor.CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
        var container = new InlineUIContainer(element, caret) { BaselineAlignment = BaselineAlignment.Top };
        _richEditor.CaretPosition = container.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);

        // 不再强制换行：光标在行首时图片独占一行，光标在文字中间时图片和文字并排
        PersistRichContent("已插入图片（拖动右下角方块可缩放）");
    }

    #region 拖放图片

    private const string ImageFileFilter = "*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp";

    private static bool IsImageFile(string path)
        => ImageFileFilter.Contains("*" + Path.GetExtension(path).ToLowerInvariant(), StringComparison.Ordinal);

    private void RichEditor_DragOver(object sender, DragEventArgs e)
    {
        // 只接管图片拖放，文字内部拖动仍交给 RichTextBox 自己处理
        if (!CanAcceptImageDrop(e.Data)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private static bool CanAcceptImageDrop(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = data.GetData(DataFormats.FileDrop) as string[];
            return files != null && files.Any(IsImageFile);
        }
        return data.GetDataPresent(DataFormats.Bitmap);
    }

    private void RichEditor_Drop(object sender, DragEventArgs e)
    {
        if (_richEditor == null) return;
        if (!CanAcceptImageDrop(e.Data)) return;
        e.Handled = true;

        var point = e.GetPosition(_richEditor);
        var position = _richEditor.GetPositionFromPoint(point, true);
        if (position != null)
            _richEditor.CaretPosition = position.GetInsertionPosition(LogicalDirection.Forward);

        if (InsertImagesAtCaret(e.Data) > 0) _richEditor.Focus();
    }

    /// <summary>把拖入的数据里的图片插到光标处，返回插入张数。</summary>
    private int InsertImagesAtCaret(IDataObject data)
    {
        if (_richEditor == null) return 0;

        var inserted = 0;
        foreach (var (id, bitmap) in TakeDroppedImages(data))
        {
            var element = CreateInlineImage(id, bitmap, null, null, null);
            var caret = _richEditor.CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
            var container = new InlineUIContainer(element, caret) { BaselineAlignment = BaselineAlignment.Top };
            _richEditor.CaretPosition = container.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
            inserted++;
        }

        if (inserted > 0) PersistRichContent($"已插入 {inserted} 张图片");
        return inserted;
    }

    private void MarkdownEditor_DragOver(object sender, DragEventArgs e)
    {
        if (!CanAcceptImageDrop(e.Data)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void MarkdownEditor_Drop(object sender, DragEventArgs e)
    {
        if (_editor == null) return;
        if (!CanAcceptImageDrop(e.Data)) return;
        e.Handled = true;

        var point = e.GetPosition(_editor);
        var charIndex = _editor.GetCharacterIndexFromPoint(point, true);
        if (charIndex >= 0)
        {
            _editor.SelectionStart = charIndex;
            _editor.SelectionLength = 0;
        }

        var snippets = TakeDroppedImages(e.Data).Select(x => x.Marker).ToList();
        if (snippets.Count == 0) return;

        var sb = new System.Text.StringBuilder(_editor.Text);
        var at = Math.Clamp(_editor.SelectionStart, 0, sb.Length);
        var prefix = at > 0 && sb[at - 1] != '\n' ? "\n" : "";
        var suffix = at < sb.Length && sb[at] != '\n' ? "\n" : "";
        var block = prefix + string.Join("\n", snippets) + suffix;

        sb.Insert(at, block);
        _editor.Text = sb.ToString();
        _editor.SelectionStart = at + block.Length;
        _editor.Focus();
        OnEditorChanged();
        SaveContent();
        RenderPreview();
    }

    /// <summary>
    /// 处理拖进来的文件或位图：落库成附件，返回插入用的标记（文本节点是附件 id，Markdown 节点是 ![..](attachment://..)）与位图。
    /// </summary>
    private IEnumerable<(string Marker, BitmapSource Bitmap)> TakeDroppedImages(IDataObject data)
    {
        if (!_host.HasProject) yield break;

        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var path in files.Where(IsImageFile))
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                if (info.Length > 20L * 1024 * 1024)
                {
                    _host.SetStatusFor($"跳过超过 20MB 的图片：{info.Name}");
                    continue;
                }

                byte[] bytes;
                try { bytes = File.ReadAllBytes(path); }
                catch (Exception ex) { Log.Error("读取拖入图片失败", ex); continue; }

                var mime = MimeTypes.FromFileName(info.Name);
                var bitmap = NodeImages.Load(bytes, mime);
                if (bitmap == null) continue;

                var id = StoreAttachment(info, bytes, mime);
                if (_editor != null)
                {
                    // Markdown 节点：返回插入片段
                    var alt = Path.GetFileNameWithoutExtension(info.Name);
                    yield return ($"![{alt}](attachment://{id})", bitmap);
                }
                else
                {
                    yield return (id, bitmap);
                }
            }
            yield break;
        }

        if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource source)
        {
            var scoped = new Image { Source = source };
            var id = StorePastedImage(scoped, source);
            if (id != null) yield return (id, source);
        }
    }

    #endregion

    private void InsertMarkdownImage(string attachmentId, string name)
    {
        if (_editor == null) return;

        var alt = Path.GetFileNameWithoutExtension(name);
        var snippet = $"![{alt}](attachment://{attachmentId})";
        var start = _editor.SelectionStart;
        var length = _editor.SelectionLength;

        var text = _editor.Text;
        var before = text[..start];
        var after = text[(start + length)..];
        var prefix = before.Length == 0 || before.EndsWith('\n') ? "" : "\n";
        var suffix = after.StartsWith('\n') || after.Length == 0 ? "" : "\n";

        var inserted = prefix + snippet + suffix;
        _editor.Text = before + inserted + after;
        _editor.SelectionStart = before.Length + inserted.Length;
        _editor.SelectionLength = 0;
        _editor.Focus();

        OnEditorChanged();
        SaveContent();
        RenderPreview();
    }

    #endregion

    private void StyleButton_Click(object sender, RoutedEventArgs e)
    {
        PopulateStylePanel();
        StylePopup.PlacementTarget = StyleButton;
        StylePopup.Placement = PlacementMode.Bottom;
        StylePopup.IsOpen = true;
    }

    private void PopulateStylePanel()
    {
        _suppressStyleEvents = true;
        try
        {
            if (FontCombo.Items.Count == 0)
            {
                foreach (var family in Fonts.SystemFontFamilies.OrderBy(f => f.Source, StringComparer.CurrentCultureIgnoreCase))
                    FontCombo.Items.Add(family);
            }

            if (SizeCombo.Items.Count == 0)
            {
                foreach (var size in new double[] { 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 40, 48 })
                    SizeCombo.Items.Add(size);
            }

            if (TitleFontCombo.Items.Count == 0)
            {
                foreach (var family in Fonts.SystemFontFamilies.OrderBy(f => f.Source, StringComparer.CurrentCultureIgnoreCase))
                    TitleFontCombo.Items.Add(family);
            }

            if (TitleSizeCombo.Items.Count == 0)
            {
                foreach (var size in new double[] { 10, 11, 12, 13, 14, 16, 18, 20, 22 })
                    TitleSizeCombo.Items.Add(size);
            }

            TitleFontCombo.Text = string.IsNullOrWhiteSpace(Node.TitleFontFamily) ? CurrentSkin.EditorFont : Node.TitleFontFamily!;
            TitleSizeCombo.Text = (Node.TitleFontSize ?? 12).ToString("0.#");
            TitleHexBox.Text = Node.TitleColor ?? ColorToHex(CurrentSkin.TitleFg);

            StyleEditableCombo(TitleFontCombo);
            StyleEditableCombo(TitleSizeCombo);
            StyleEditableCombo(FontCombo);
            StyleEditableCombo(SizeCombo);

            FontCombo.Text = string.IsNullOrWhiteSpace(Node.FontFamily) ? CurrentSkin.EditorFont : Node.FontFamily!;
            SizeCombo.Text = (Node.FontSize ?? 13).ToString("0.#");
            HexBox.Text = Node.FontColor ?? ColorToHex(CurrentSkin.EditorFg);
            OverlaySlider.Value = Math.Clamp(Node.BackgroundOverlay, 0, 0.9);
            BgColorHexBox.Text = Node.BackgroundColor ?? "";

            var bitmap = EnsureBackgroundLoaded();
            BackgroundInfo.Text = string.IsNullOrWhiteSpace(Node.BackgroundAttachmentId)
                ? "未设置背景图片"
                : $"{_backgroundName ?? "背景图"}（{bitmap?.PixelWidth ?? 0}×{bitmap?.PixelHeight ?? 0}）";
        }
        finally
        {
            _suppressStyleEvents = false;
        }
    }

    /// <summary>可编辑 ComboBox 内嵌的 TextBox 是模板内部元素，必须单独套皮肤配色。</summary>
    private static void StyleEditableCombo(ComboBox combo)
    {
        combo.ApplyTemplate();
        if (combo.Template.FindName("PART_EditableTextBox", combo) is not TextBox inner) return;
        inner.SetResourceReference(TextBox.BackgroundProperty, "Theme.EditorBg");
        inner.SetResourceReference(TextBox.ForegroundProperty, "Theme.EditorFg");
        inner.SetResourceReference(TextBox.CaretBrushProperty, "Theme.EditorFg");
        inner.BorderThickness = new Thickness(0);
    }

    private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        if (FontCombo.SelectedItem is FontFamily family) SetFontFamily(family.Source);
    }

    private void FontCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        var text = (FontCombo.Text ?? "").Trim();
        if (text.Length > 0 && !string.Equals(text, Node.FontFamily, StringComparison.Ordinal))
        {
            try
            {
                _ = new FontFamily(text);
                SetFontFamily(text);
            }
            catch
            {
                // 非法字体名直接忽略
            }
        }
    }

    private void SetFontFamily(string family)
    {
        Node.FontFamily = NormalizeFont(family);
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    /// <summary>与当前皮肤默认字体相同的值视为「跟随皮肤」，避免皮肤切换后失效。</summary>
    private static string? NormalizeFont(string family)
    {
        var text = family.Trim();
        if (text.Length == 0) return null;
        return string.Equals(text, CurrentSkin.EditorFont.Trim(), StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    private void TitleFontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        if (TitleFontCombo.SelectedItem is FontFamily family) SetTitleFontFamily(family.Source);
    }

    private void TitleFontCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        var text = (TitleFontCombo.Text ?? "").Trim();
        if (text.Length > 0 && !string.Equals(text, Node.TitleFontFamily, StringComparison.Ordinal))
        {
            try
            {
                _ = new FontFamily(text);
                SetTitleFontFamily(text);
            }
            catch
            {
                // 非法字体名直接忽略
            }
        }
    }

    private void SetTitleFontFamily(string family)
    {
        Node.TitleFontFamily = NormalizeFont(family);
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    private void TitleSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        if (TitleSizeCombo.SelectedItem is double size) SetTitleFontSize(size);
    }

    private void TitleSizeCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        if (double.TryParse((TitleSizeCombo.Text ?? "").Trim(), out var size) && size >= 8 && size <= 22)
            SetTitleFontSize(size);
    }

    private void SetTitleFontSize(double size)
    {
        // 标题栏固定 30px 高，超过 22 会被裁切，因此上限压到 22。
        Node.TitleFontSize = Math.Abs(size - 12) < 0.01 ? null : Math.Round(size, 1);
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    private void TitleHexBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => CommitTitleHex();

    private void TitleHexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitTitleHex();
    }

    private void CommitTitleHex()
    {
        var color = ParseColor(TitleHexBox.Text);
        if (color == null) return;
        if (string.Equals(ColorToHex(color.Value), Node.TitleColor, StringComparison.OrdinalIgnoreCase)) return;
        ApplyTitleColor(color.Value);
    }

    private void ApplyTitleColor(Color color)
    {
        Node.TitleColor = ColorToHex(color);
        TitleHexBox.Text = Node.TitleColor;
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    private void SizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        if (SizeCombo.SelectedItem is double size) SetFontSize(size);
    }

    private void SizeCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_suppressStyleEvents) return;
        if (double.TryParse((SizeCombo.Text ?? "").Trim(), out var size) && size >= 8 && size <= 96)
            SetFontSize(size);
    }

    private void SetFontSize(double size)
    {
        Node.FontSize = Math.Abs(size - 13) < 0.01 ? null : Math.Round(size, 1);
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    private void ApplyHex_Click(object sender, RoutedEventArgs e)
    {
        var color = ParseColor(HexBox.Text);
        if (color == null)
        {
            MessageBox.Show("颜色格式应形如 #RRGGBB。", "节点样式", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ApplyFontColor(color.Value);
    }

    #region 系统调色板（comdlg32!ChooseColor）

    // 直接 P/Invoke 系统通用对话框，不经 WinForms：WinForms 会给产物注入 DPI 清单，
    // 与 WPF 的 Per-Monitor 缩放冲突（表现为整窗被放大、左上角被裁）。
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ChooseColorData
    {
        public int StructSize;
        public IntPtr Owner;
        public IntPtr Instance;
        public int Result;          // COLORREF：0x00BBGGRR
        public IntPtr CustomColors; // 16 个 COLORREF
        public int Flags;
        public IntPtr CustomData;
        public IntPtr Hook;
        public IntPtr TemplateName;
    }

    private const int CcRgbInit = 0x00000001;
    private const int CcFullOpen = 0x00000002;
    private const int CcEnableHook = 0x00000010;
    private const int CcAnyColor = 0x00000100;

    private const int WmInitDialog = 0x0110;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate IntPtr DialogHookProc(IntPtr hdlg, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChooseColor(ref ChooseColorData data);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    // 交给系统的只是一个函数指针，托管侧被 GC 掉就会在对话框回调时崩，必须静态持有。
    private static readonly DialogHookProc DialogHook = OnDialogMessage;

    /// <summary>本次取色的居中基准窗口（主窗口句柄）。</summary>
    private static IntPtr CenteringOwner;

    /// <summary>系统调色板自己不会居中（尤其从 Popup 里弹出来时），在 WM_INITDIALOG 里手动摆正并提到最上层。</summary>
    private static IntPtr OnDialogMessage(IntPtr hdlg, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmInitDialog) CenterOverOwner(hdlg, CenteringOwner);
        return IntPtr.Zero;
    }

    private static void CenterOverOwner(IntPtr dlg, IntPtr owner)
    {
        if (owner == IntPtr.Zero || !IsWindow(owner)) return;
        if (!GetWindowRect(dlg, out var d) || !GetWindowRect(owner, out var o)) return;

        int w = d.Right - d.Left, h = d.Bottom - d.Top;
        int x = o.Left + (o.Right - o.Left - w) / 2;
        int y = o.Top + (o.Bottom - o.Top - h) / 2;

        // WPF 的 Popup 是 WS_EX_TOPMOST 窗口，普通对话框会被它压在下面（样式面板正好盖住调色盘），
        // 所以把对话框也提升到 topmost 层：它比后出现的 Popup 更晚激活，自然浮在最上面。
        SetWindowPos(dlg, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
    }

    /// <summary>自定义颜色槽，跨调用保留（和系统对话框的行为一致）。</summary>
    private static readonly int[] CustomColors = new int[16];

    /// <summary>把 WPF 颜色打包成 COLORREF。</summary>
    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private static Color FromColorRef(int v)
        => Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));

    /// <summary>打开系统调色板，返回所选颜色；取消时返回 null。</summary>
    private Color? PickColor(Color initial)
    {
        // 样式面板是 StaysOpen=False 的 Popup，模态对话框一抢焦点就会被关掉；
        // 取色期间临时钉住，回来后再恢复，这样能连续取几个颜色。
        bool wasStaysOpen = StylePopup.StaysOpen;
        StylePopup.StaysOpen = true;

        IntPtr customHandle = IntPtr.Zero;
        try
        {
            customHandle = Marshal.AllocHGlobal(CustomColors.Length * sizeof(int));
            Marshal.Copy(CustomColors, 0, customHandle, CustomColors.Length);

            var owner = Window.GetWindow(this);
            var ownerHandle = owner == null
                ? IntPtr.Zero
                : new System.Windows.Interop.WindowInteropHelper(owner).Handle;

            var data = new ChooseColorData
            {
                StructSize = Marshal.SizeOf<ChooseColorData>(),
                Owner = ownerHandle,
                Result = ToColorRef(initial),
                CustomColors = customHandle,
                Flags = CcRgbInit | CcFullOpen | CcAnyColor | CcEnableHook,
                Hook = Marshal.GetFunctionPointerForDelegate(DialogHook)
            };

            CenteringOwner = ownerHandle;

            if (!ChooseColor(ref data)) return null;   // 用户取消或出错

            Marshal.Copy(customHandle, CustomColors, 0, CustomColors.Length);
            return FromColorRef(data.Result);
        }
        catch (Exception ex)
        {
            Log.Error("打开系统调色板失败", ex);
            return null;
        }
        finally
        {
            if (customHandle != IntPtr.Zero) Marshal.FreeHGlobal(customHandle);

            // 恢复延后一帧：此刻对话框还没彻底释放，立刻关 Popup 会打断鼠标状态
            Dispatcher.BeginInvoke(new Action(() => StylePopup.StaysOpen = wasStaysOpen),
                                   System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private void PickFontColor_Click(object sender, RoutedEventArgs e)
    {
        var current = ParseColor(Node.FontColor)
                      ?? ParseColor(HexBox.Text)
                      ?? Colors.Black;
        if (PickColor(current) is { } picked) ApplyFontColor(picked);
    }

    private void PickTitleColor_Click(object sender, RoutedEventArgs e)
    {
        var current = ParseColor(Node.TitleColor)
                      ?? ParseColor(TitleHexBox.Text)
                      ?? Colors.White;
        if (PickColor(current) is { } picked) ApplyTitleColor(picked);
    }

    private void PickBgColor_Click(object sender, RoutedEventArgs e)
    {
        var current = ParseColor(Node.BackgroundColor)
                      ?? ParseColor(BgColorHexBox.Text)
                      ?? Colors.Black;
        if (PickColor(current) is { } picked) ApplyBackgroundColor(picked);
    }

    #endregion

    private void ApplyFontColor(Color color)
    {
        Node.FontColor = ColorToHex(color);
        HexBox.Text = Node.FontColor;
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    private void ApplyBgColor_Click(object sender, RoutedEventArgs e)
    {
        var text = (BgColorHexBox.Text ?? "").Trim();
        if (text.Length == 0)
        {
            ClearBackgroundColor();
            return;
        }

        var color = ParseColor(text);
        if (color == null)
        {
            MessageBox.Show("颜色格式应形如 #RRGGBB。留空表示跟随皮肤。", "节点样式", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ApplyBackgroundColor(color.Value);
    }

    private void ClearBgColor_Click(object sender, RoutedEventArgs e) => ClearBackgroundColor();

    private void ApplyBackgroundColor(Color color)
    {
        Node.BackgroundColor = ColorToHex(color);
        BgColorHexBox.Text = Node.BackgroundColor;
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
        _host.SetStatusFor($"背景色：{Node.BackgroundColor}");
    }

    private void ClearBackgroundColor()
    {
        if (string.IsNullOrWhiteSpace(Node.BackgroundColor))
        {
            BgColorHexBox.Text = "";
            return;
        }
        Node.BackgroundColor = null;
        BgColorHexBox.Text = "";
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
        _host.SetStatusFor("背景色已恢复为跟随皮肤");
    }

    private void PickBackground_Click(object sender, RoutedEventArgs e)
    {
        if (!_host.HasProject) return;

        var dialog = new OpenFileDialog
        {
            Title = "选择节点背景图片",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.svg)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.svg|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 20L * 1024 * 1024)
            {
                MessageBox.Show("背景图片请控制在 20MB 以内。", "节点样式", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var data = File.ReadAllBytes(dialog.FileName);
            var mime = MimeTypes.FromFileName(info.Name);
            if (NodeImages.Load(data, mime) == null)
            {
                MessageBox.Show("这个文件无法作为图片解析。", "节点样式", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var attachment = new NodeAttachment
            {
                Id = Guid.NewGuid().ToString("N"),
                NodeId = Node.Id,
                Name = info.Name,
                MimeType = mime,
                Size = data.Length,
                Data = data
            };
            _host.Db.InsertAttachment(attachment);
            Runtime.Attachments.Add(new NodeAttachment
            {
                Id = attachment.Id,
                NodeId = attachment.NodeId,
                Name = attachment.Name,
                MimeType = attachment.MimeType,
                Size = attachment.Size,
                Data = null
            });

            Node.BackgroundAttachmentId = attachment.Id;
            _backgroundBitmap = null;
            _backgroundBytes = null;
            _backgroundName = info.Name;

            _host.SaveNodeStyle(this);
            ApplyNodeStyle();
            RefreshAttachmentList();
            PopulateStylePanel();
            _host.SetStatusFor($"已设置背景图片：{info.Name}");
        }
        catch (Exception ex)
        {
            MessageBox.Show("设置背景图片失败：" + ex.Message, "节点样式", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Node.BackgroundAttachmentId)) return;
        Node.BackgroundAttachmentId = null;
        _backgroundBitmap = null;
        _backgroundBytes = null;
        _backgroundName = null;
        _host.SaveNodeStyle(this);
        ApplyNodeStyle();
        PopulateStylePanel();
    }

    private void OverlaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressStyleEvents) return;
        if (Math.Abs(Node.BackgroundOverlay - e.NewValue) < 0.001) return;
        Node.BackgroundOverlay = Math.Round(e.NewValue, 2);
        ApplyNodeStyle();
        _host.SaveNodeStyle(this);
    }

    private void ResetStyle_Click(object sender, RoutedEventArgs e)
    {
        Node.FontFamily = null;
        Node.FontSize = null;
        Node.FontColor = null;
        Node.TitleFontFamily = null;
        Node.TitleFontSize = null;
        Node.TitleColor = null;
        Node.BackgroundColor = null;
        Node.BackgroundOverlay = 0.35;
        _host.SaveNodeStyle(this);
        ApplyNodeStyle();
        PopulateStylePanel();
    }

    /// <summary>
    /// 节点自己设了底色、却没指定字色时，按底色亮度自动挑一个能读的字色：
    /// 深底给浅字、浅底给深字。没设底色就返回 null，让调用方继续走皮肤的 EditorFg。
    /// </summary>
    internal static Color? AutoTextColor(GraphNode node)
    {
        var bg = ParseColor(node.BackgroundColor);
        if (bg == null) return null;

        var c = bg.Value;
        var luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        // 阈值取 0.5：深底（如 #0F172A）给近白字，浅底给近黑字
        return luma < 0.5 ? Color.FromRgb(0xF2, 0xF5, 0xF9) : Color.FromRgb(0x1A, 0x1A, 0x1A);
    }

    internal static Color? ParseColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        try
        {
            return (Color)ColorConverter.ConvertFromString(s)!;
        }
        catch
        {
            return null;
        }
    }

    internal static string ColorToHex(Brush brush)
    {
        if (brush is SolidColorBrush solid) return ColorToHex(solid.Color);
        if (brush is GradientBrush gradient && gradient.GradientStops.Count > 0)
            return ColorToHex(gradient.GradientStops[0].Color);
        return "#000000";
    }

    internal static string ColorToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    #endregion

    #region 标题栏交互

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _host.SelectNode(this);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (TitleEdit.Visibility == Visibility.Visible) return;
        e.Handled = true;
        _host.BeginNodeDrag(this, e);
    }

    private void TitleBar_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowNodeMenu();
    }

    private void RootBorder_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowNodeMenu();
    }

    private void ShowNodeMenu()
    {
        _host.SelectNode(this);

        var menu = new ContextMenu();
        var addAttachment = new MenuItem { Header = "添加附件…" };
        addAttachment.Click += (_, _) => _host.AddAttachments(this);
        var saveAsBase = new MenuItem { Header = "把当前地址保存为基准地址", IsEnabled = Node.NodeKind == NodeKind.Web };
        saveAsBase.Click += (_, _) => SaveAddressAsBase();
        var delete = new MenuItem { Header = "删除节点" };
        delete.Click += (_, _) => _host.DeleteNodeRequest(this);

        menu.Items.Add(addAttachment);
        menu.Items.Add(saveAsBase);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        menu.PlacementTarget = this;
        menu.IsOpen = true;
    }

    private void TitleText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            BeginTitleEdit();
            e.Handled = true;
        }
    }

    private void BeginTitleEdit()
    {
        TitleEdit.Text = Node.Title;
        TitleEdit.Visibility = Visibility.Visible;
        TitleText.Visibility = Visibility.Collapsed;
        TitleEdit.Focus();
        TitleEdit.SelectAll();
    }

    private void CommitTitleEdit()
    {
        if (TitleEdit.Visibility != Visibility.Visible) return;

        var text = (TitleEdit.Text ?? "").Trim();
        TitleEdit.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;

        if (!string.IsNullOrEmpty(text) && !string.Equals(text, Node.Title, StringComparison.Ordinal))
        {
            Node.Title = text;
            TitleText.Text = text;
            _host.SaveNodeTitle(this);
        }
        else
        {
            TitleText.Text = string.IsNullOrWhiteSpace(Node.Title) ? DefaultTitle(Node.NodeKind) : Node.Title;
        }
    }

    private void TitleEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitTitleEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            TitleEdit.Text = Node.Title;
            CommitTitleEdit();
            e.Handled = true;
        }
    }

    private void TitleEdit_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitTitleEdit();

    private void CollapseButton_Click(object sender, RoutedEventArgs e) => SetCollapsed(!Node.IsCollapsed, persist: true);

    public void SetCollapsed(bool collapsed, bool persist)
    {
        if (Node.IsCollapsed == collapsed) return;

        if (collapsed)
        {
            _expandedHeight = Math.Max(NodeMinHeight, Node.Height);
            Node.IsCollapsed = true;
            Deactivate();
        }
        else
        {
            Node.IsCollapsed = false;
        }

        ApplyCollapsedVisual();
        if (persist) _host.SaveNodeCollapsed(this);
        _host.OnNodeLayoutChanged(this);
    }

    private void ApplyCollapsedVisual()
    {
        if (Node.IsCollapsed)
        {
            _expandedHeight = Math.Max(NodeMinHeight, Node.Height);
            Height = CollapsedHeight;
            ContentHost.Visibility = Visibility.Collapsed;
            AttachmentPanel.Visibility = Visibility.Collapsed;
            ResizeThumb.Visibility = Visibility.Collapsed;
            // 折叠状态下改尺寸没意义，四边的拖拽条一起收掉，免得抢走"拖动卡片"的点击
            EdgeLayer.Visibility = Visibility.Collapsed;
            CollapseButton.Content = "▸";
        }
        else
        {
            Height = Math.Max(NodeMinHeight, Node.Height);
            ContentHost.Visibility = Visibility.Visible;
            ResizeThumb.Visibility = Visibility.Visible;
            EdgeLayer.Visibility = Visibility.Visible;
            AttachmentPanel.Visibility = _attachmentsOpen ? Visibility.Visible : Visibility.Collapsed;
            CollapseButton.Content = "▾";
        }
    }

    /// <summary>由 MainWindow 在设置 Width/Height 之后调用，按持久布局刷新。</summary>
    public void ApplyLayoutFromNode()
    {
        Width = Math.Max(NodeMinWidth, Node.Width);
        if (!Node.IsCollapsed) _expandedHeight = Math.Max(NodeMinHeight, Node.Height);
        ApplyCollapsedVisual();
    }

    private void SaveAddress_Click(object sender, RoutedEventArgs e) => SaveAddressAsBase();

    private void SaveAddressAsBase()
    {
        if (Node.NodeKind != NodeKind.Web) return;
        var current = string.IsNullOrWhiteSpace(Runtime.CurrentWebAddress) ? Node.Url : Runtime.CurrentWebAddress;
        if (string.IsNullOrWhiteSpace(current)) return;

        Node.Url = AddressUtil.Normalize(current);
        Runtime.CurrentWebAddress = Node.Url!;
        _host.SaveNodeUrl(this);
        UpdateDirtyBadge();
        RefreshAddressBox();
    }

    private void RestoreAddress_Click(object sender, RoutedEventArgs e)
    {
        if (Node.NodeKind != NodeKind.Web || string.IsNullOrWhiteSpace(Node.Url)) return;
        Runtime.CurrentWebAddress = Node.Url!;
        UpdateDirtyBadge();
        RefreshAddressBox();
        if (_webView?.CoreWebView2 != null)
        {
            try { _webView.CoreWebView2.Navigate(Node.Url!); } catch { /* 忽略 */ }
        }
        else
        {
            Activate();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => _host.DeleteNodeRequest(this);

    /// <summary>新建后直接进编辑态：文本进富文本框，Markdown 进左侧源码框。</summary>
    public void FocusContent()
    {
        if (Node.NodeKind == NodeKind.Markdown && _editor != null)
        {
            _editor.Focus();
            _editor.CaretIndex = _editor.Text.Length;
            return;
        }

        _richEditor?.Focus();
    }

    public void SetSelected(bool selected)
    {
        _isSelected = selected;
        SelectionGlow.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        RootBorder.BorderBrush = selected
            ? (Brush)FindResource("Theme.NodeBorderSelected")
            : (Brush)FindResource("Theme.NodeBorder");
    }

    /// <summary>切换皮肤后整套重刷：节点自身字体 / 背景图 + 选中态颜色。</summary>
    public void RefreshSkin()
    {
        ApplyNodeStyle();
        SetSelected(_isSelected);
        // 预览是自带的 HTML，背景色写在 CSS 里，换皮肤后必须重渲染，否则右半块还是旧皮肤的底色
        RenderPreview();
        BackgroundInfo.Text = string.IsNullOrWhiteSpace(Node.BackgroundAttachmentId)
            ? "未设置背景图片"
            : (_backgroundName ?? "背景图");
    }

    #endregion

    #region 锚点 / 尺寸

    private void Anchor_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is string side)
        {
            e.Handled = true;
            _host.BeginLinkDrag(this, side, e);
        }
    }

    /// <summary>
    /// 四个边和右下角共用同一套拖拽逻辑，方向由 Thumb 的 Tag 决定：
    /// 拖左边/上边是"反向"改尺寸，右键和底边是正向，角落两个方向一起。
    /// </summary>
    private void EdgeThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        SetWebContentVisible(false);
        // 记下起手位置（世界坐标，不受缩放影响）、起始尺寸和起始坐标，
        // 后面每次拖动都按"指针绝对位移"算，不做累加，缩放多少都 1:1 跟手。
        _resizeStartWorld = Mouse.GetPosition(_host.WorldCanvas);
        _resizeStartSize = new Size(Node.Width, Node.Height);
        _resizeStartPos = new Point(Node.X, Node.Y);
    }

    private void EdgeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (Node.IsCollapsed) return;

        var side = (sender as FrameworkElement)?.Tag as string ?? "";
        var p = Mouse.GetPosition(_host.WorldCanvas);
        var dx = p.X - _resizeStartWorld.X;
        var dy = p.Y - _resizeStartWorld.Y;

        var x = _resizeStartPos.X;
        var y = _resizeStartPos.Y;
        var width = _resizeStartSize.Width;
        var height = _resizeStartSize.Height;

        if (side == "Left")
        {
            // 左边被拖到最小宽度后，坐标不再跟着走，否则卡片会被"压着推"
            width = Math.Max(NodeMinWidth, _resizeStartSize.Width - dx);
            x = _resizeStartPos.X + (_resizeStartSize.Width - width);
        }
        else if (side is "Right" or "BottomRight")
        {
            width = Math.Max(NodeMinWidth, _resizeStartSize.Width + dx);
        }

        if (side is "Top")
        {
            height = Math.Max(NodeMinHeight, _resizeStartSize.Height - dy);
            y = _resizeStartPos.Y + (_resizeStartSize.Height - height);
        }

        if (side is "Bottom" or "BottomRight")
            height = Math.Max(NodeMinHeight, _resizeStartSize.Height + dy);

        _host.ResizeNode(this, x, y, width, height);
    }

    private void EdgeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SetWebContentVisible(true);
        _host.SaveNodeGeometryNow(this);
    }

    #endregion

    #region 附件面板

    private void AttachButton_Click(object sender, RoutedEventArgs e)
    {
        _attachmentsOpen = !_attachmentsOpen;
        AttachmentPanel.Visibility = _attachmentsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_attachmentsOpen) RefreshAttachmentList();
    }

    public void RefreshAttachmentList()
    {
        var rows = Runtime.Attachments.Select(a => new AttachmentRow(a)).ToList();
        AttachmentList.ItemsSource = rows;
        if (rows.Count > 0 && AttachmentList.SelectedIndex < 0) AttachmentList.SelectedIndex = 0;
    }

    public void NotifyAttachmentsChanged()
    {
        RefreshAttachmentList();
        _attachmentsOpen = true;
        AttachmentPanel.Visibility = Visibility.Visible;
    }

    private AttachmentRow? SelectedAttachment => AttachmentList.SelectedItem as AttachmentRow;

    private void AddAttachment_Click(object sender, RoutedEventArgs e) => _host.AddAttachments(this);

    private void OpenAttachment_Click(object sender, RoutedEventArgs e) => OpenSelectedAttachment();

    private void AttachmentList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelectedAttachment();

    private void OpenSelectedAttachment()
    {
        var row = SelectedAttachment;
        if (row == null) return;

        var loaded = _host.Db.LoadAttachmentData(row.Attachment.Id, Node.Id);
        if (loaded == null)
        {
            MessageBox.Show("附件数据读取失败（可能已被删除）。", "附件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "MultiCards", "attachments");
            Directory.CreateDirectory(dir);
            var safeName = row.Attachment.Id + Path.GetExtension(row.Attachment.Name);
            var file = Path.Combine(dir, safeName);
            File.WriteAllBytes(file, loaded.Value.Data);
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开附件失败：" + ex.Message, "附件", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveAttachmentAs_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedAttachment;
        if (row == null) return;

        var loaded = _host.Db.LoadAttachmentData(row.Attachment.Id, Node.Id);
        if (loaded == null) return;

        var dialog = new SaveFileDialog { FileName = row.Attachment.Name, Filter = "所有文件|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            File.WriteAllBytes(dialog.FileName, loaded.Value.Data);
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "附件", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteAttachment_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedAttachment;
        if (row == null) return;
        if (MessageBox.Show($"确定删除附件“{row.Attachment.Name}”？", "删除附件",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _host.Db.DeleteAttachment(row.Attachment.Id);
        Runtime.Attachments.RemoveAll(a => string.Equals(a.Id, row.Attachment.Id, StringComparison.Ordinal));

        // 删掉的正好是背景图时，同步解除背景引用
        if (string.Equals(Node.BackgroundAttachmentId, row.Attachment.Id, StringComparison.Ordinal))
        {
            Node.BackgroundAttachmentId = null;
            _backgroundBitmap = null;
            _backgroundBytes = null;
            _backgroundName = null;
            _host.SaveNodeStyle(this);
            ApplyNodeStyle();
        }

        RefreshAttachmentList();
    }

    private void CopyAttachmentLink_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedAttachment;
        if (row == null) return;
        try
        {
            Clipboard.SetText($"attachment://{Node.Id}/{row.Attachment.Id}");
        }
        catch
        {
            // 剪贴板偶尔被占用，忽略
        }
    }

    #endregion
}

/// <summary>附件列表行。</summary>
public sealed class AttachmentRow
{
    public NodeAttachment Attachment { get; }

    public AttachmentRow(NodeAttachment attachment) => Attachment = attachment;

    public string Display => $"{Attachment.Name}    {FormatUtil.FileSize(Attachment.Size)}";
}

public static class AddressUtil
{
    /// <summary>把用户输入的地址规范化成可导航的绝对 URI。</summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "about:blank";
        input = input.Trim().Trim('"');

        if (input.StartsWith("attachment://", StringComparison.OrdinalIgnoreCase)) return input;
        if (input.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return input;

        try
        {
            if (File.Exists(input)) return new Uri(Path.GetFullPath(input)).AbsoluteUri;
        }
        catch
        {
            // 忽略非法路径
        }

        if (Uri.TryCreate(input, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme is "http" or "https" or "file") return absolute.AbsoluteUri;
            if (absolute.Scheme.Length > 1) return absolute.AbsoluteUri;
        }

        return "https://" + input;
    }
}

/// <summary>Markdown 预览的配色 / 字体 / 背景图，由皮肤和节点样式合成。</summary>
public sealed class MarkdownStyle
{
    public string FontFamily { get; init; } = "'Segoe UI','Microsoft YaHei',sans-serif";
    public double FontSize { get; init; } = 13;
    public string Text { get; init; } = "#1f2937";
    public string Heading { get; init; } = "#0f172a";
    public string Link { get; init; } = "#2563eb";
    public string CodeBg { get; init; } = "#f1f5f9";
    public string CodeFg { get; init; } = "#0f172a";
    public string PreBg { get; init; } = "#0f172a";
    public string PreFg { get; init; } = "#e2e8f0";
    public string Border { get; init; } = "#e2e8f0";
    public string TableHead { get; init; } = "#f1f5f9";
    public string QuoteBg { get; init; } = "#f8fafc";
    public string QuoteFg { get; init; } = "#475569";
    public string? BackgroundImage { get; init; }
    /// <summary>节点背景色（#RRGGBB）。为空时预览用 skin 自己的底色。</summary>
    public string? BackgroundColor { get; init; }
    public string OverlayColor { get; init; } = "rgba(255,255,255,0.35)";

    public static MarkdownStyle Create(Skin skin, GraphNode node, string? backgroundDataUri, string fontFamily)
    {
        var text = node.FontColor ?? NodeView.ColorToHex(skin.EditorFg);
        var heading = node.FontColor ?? (skin.IsDark ? "#F8FAFC" : "#0F172A");
        // 节点设了底色却没设字色时，别让皮肤的深字压在深底上（浅色皮肤 + 深底节点会几乎看不见）
        // autoDark 表示"底色是深的、自动配了浅字"，代码块/表格头/引用这类次级底色也要跟着反过来
        var autoDark = false;
        if (node.FontColor == null && NodeView.AutoTextColor(node) is { } autoMd)
        {
            text = NodeView.ColorToHex(autoMd);
            heading = text;
            autoDark = autoMd.R > 0x80;
        }
        var darkSurface = skin.IsDark || autoDark;
        var border = NodeView.ColorToHex(skin.TitleBorder is SolidColorBrush b ? b.Color : Colors.Gray);
        var link = NodeView.ColorToHex(skin.Accent is SolidColorBrush a ? a.Color : Colors.DodgerBlue);
        var bgColor = node.BackgroundColor
                      ?? NodeView.ColorToHex(skin.EditorBg is SolidColorBrush eb ? eb.Color : Colors.White);
        var overlayBase = (bgColor != null ? NodeView.ParseColor(bgColor) : null)
                          ?? (skin.IsDark ? Colors.Black : Colors.White);

        return new MarkdownStyle
        {
            FontFamily = "'" + fontFamily.Replace("'", "") + "'," + skin.MarkdownFont,
            FontSize = node.FontSize ?? 13,
            Text = text,
            Heading = heading,
            Link = link,
            CodeBg = darkSurface ? "rgba(255,255,255,0.10)" : "#F1F5F9",
            CodeFg = node.FontColor ?? (darkSurface ? "#9EF7FF" : "#0F172A"),
            PreBg = darkSurface ? "rgba(0,0,0,0.45)" : "#0F172A",
            PreFg = "#E2E8F0",
            Border = border,
            TableHead = darkSurface ? "rgba(255,255,255,0.07)" : "#F1F5F9",
            QuoteBg = darkSurface ? "rgba(255,255,255,0.05)" : "#F8FAFC",
            QuoteFg = darkSurface ? "#B6C6D8" : "#475569",
            BackgroundImage = backgroundDataUri,
            BackgroundColor = bgColor,
            OverlayColor = $"rgba({overlayBase.R},{overlayBase.G},{overlayBase.B},{Math.Clamp(node.BackgroundOverlay, 0, 0.95):0.##})"
        };
    }

    private string BackgroundCss()
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(BackgroundColor)) parts.Add($"background-color:{BackgroundColor};");
        if (!string.IsNullOrEmpty(BackgroundImage))
        {
            parts.Add($"background-image:linear-gradient({OverlayColor},{OverlayColor}),url({BackgroundImage});" +
                      "background-size:cover;background-position:center center;background-repeat:no-repeat;");
        }
        return string.Concat(parts);
    }

    public string ToCss() => $$"""
        html,body{margin:0;padding:0;}
        body{font-family:{{FontFamily}};font-size:{{FontSize}}px;line-height:1.65;color:{{Text}};padding:10px 12px;box-sizing:border-box;min-height:100vh;word-wrap:break-word;{{BackgroundCss()}}}
        h1,h2,h3,h4{color:{{Heading}};line-height:1.3;margin:0.8em 0 0.4em;font-weight:600;}
        h1{font-size:1.5em;border-bottom:1px solid {{Border}};padding-bottom:4px;}
        h2{font-size:1.28em;border-bottom:1px solid {{Border}};padding-bottom:3px;}
        h3{font-size:1.12em;}
        p{margin:0.5em 0;}
        a{color:{{Link}};text-decoration:none;}
        a:hover{text-decoration:underline;}
        code{font-family:Consolas,monospace;background:{{CodeBg}};color:{{CodeFg}};padding:1px 4px;border-radius:3px;font-size:0.92em;}
        pre{background:{{PreBg}};color:{{PreFg}};padding:10px;border-radius:6px;overflow:auto;}
        pre code{background:transparent;color:inherit;padding:0;}
        blockquote{border-left:3px solid {{Border}};margin:0.6em 0;padding:2px 10px;color:{{QuoteFg}};background:{{QuoteBg}};}
        table{border-collapse:collapse;margin:0.6em 0;}
        th,td{border:1px solid {{Border}};padding:4px 8px;font-size:0.95em;}
        th{background:{{TableHead}};}
        img{max-width:100%;border-radius:4px;}
        ul,ol{padding-left:1.4em;margin:0.4em 0;}
        hr{border:none;border-top:1px solid {{Border}};margin:1em 0;}
        """;
}

public static class MarkdownRenderer
{
    public static string ToHtml(string markdown, MarkdownPipeline pipeline, MarkdownStyle? style = null)
    {
        style ??= new MarkdownStyle();
        string body;
        try
        {
            body = Markdown.ToHtml(markdown ?? "", pipeline);
        }
        catch (Exception ex)
        {
            body = "<p style=\"color:#b91c1c\">Markdown 渲染失败：" + System.Net.WebUtility.HtmlEncode(ex.Message) + "</p>";
        }
        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>" + style.ToCss() +
               "</style></head><body>" + body + "</body></html>";
    }
}
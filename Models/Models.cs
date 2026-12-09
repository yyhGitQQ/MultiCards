using System.Collections.Generic;
using Microsoft.Web.WebView2.Wpf;

namespace MultiCards.Models;

public enum NodeKind
{
    Web,
    Text,
    Markdown
}

/// <summary>持久模型：与 graph_node 表一一对应。</summary>
public class GraphNode
{
    public string Id { get; set; } = "";
    public long ProjectId { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 320;
    public double Height { get; set; } = 240;
    public string Title { get; set; } = "";
    public NodeKind NodeKind { get; set; } = NodeKind.Text;
    /// <summary>Web 节点的持久基准地址（file:// 本地 html 也允许）。</summary>
    public string? Url { get; set; }
    public string? Content { get; set; }
    public bool IsCollapsed { get; set; }

    /// <summary>字体族（为空表示跟随皮肤）。</summary>
    public string? FontFamily { get; set; }
    /// <summary>字号（为空表示跟随皮肤）。</summary>
    public double? FontSize { get; set; }
    /// <summary>文字颜色 #RRGGBB（为空表示跟随皮肤）。</summary>
    public string? FontColor { get; set; }
    /// <summary>背景图片对应的附件 id（附件存在 node_attachment 里，保持单 db 持久化）。</summary>
    public string? BackgroundAttachmentId { get; set; }
    /// <summary>背景色 #RRGGBB（为空表示跟随皮肤）。设了背景图时它会作为压在图上的遮罩色。</summary>
    public string? BackgroundColor { get; set; }
    /// <summary>背景图片之上的遮罩不透明度 0~0.9，越大文字越清楚。</summary>
    public double BackgroundOverlay { get; set; } = 0.35;

    /// <summary>标题字体（为空跟随皮肤）。</summary>
    public string? TitleFontFamily { get; set; }
    /// <summary>标题字号（为空用默认 12）。</summary>
    public double? TitleFontSize { get; set; }
    /// <summary>标题颜色 #RRGGBB（为空跟随皮肤）。</summary>
    public string? TitleColor { get; set; }

    /// <summary>是否收起自己的子卡片（沿连线方向的下游节点）。</summary>
    public bool IsChildrenCollapsed { get; set; }
}

public class GraphLink
{
    public string Id { get; set; } = "";
    public long ProjectId { get; set; }
    public string SourceNodeId { get; set; } = "";
    public string SourceAnchor { get; set; } = "Right";
    public string TargetNodeId { get; set; } = "";
    public string TargetAnchor { get; set; } = "Left";
}

/// <summary>附件。Data 为 null 时表示只加载了元信息（懒加载）。</summary>
public class NodeAttachment
{
    public string Id { get; set; } = "";
    public string NodeId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? MimeType { get; set; }
    public long Size { get; set; }
    public byte[]? Data { get; set; }
    public string? CreatedAt { get; set; }
}

/// <summary>运行时状态：当前临时浏览地址、已加载的附件元信息、WebView 实例等。</summary>
public class GraphNodeRuntime
{
    public GraphNode Node { get; set; } = new();

    /// <summary>运行时当前浏览地址，只存在内存里，不写库。</summary>
    public string CurrentWebAddress { get; set; } = "";

    /// <summary>当前地址与基准地址不一致时为脏状态（标题栏显示标记）。</summary>
    public bool IsDirtyWebLocation => !SameUrl(CurrentWebAddress, Node.Url);

    public List<NodeAttachment> Attachments { get; set; } = new();

    public WebView2? WebView { get; set; }

    public bool IsInViewport { get; set; }

    public Controls.NodeView? View { get; set; }

    /// <summary>优先使用临时地址，没有则退回基准地址。</summary>
    public string EffectiveAddress =>
        string.IsNullOrWhiteSpace(CurrentWebAddress) ? (Node.Url ?? "") : CurrentWebAddress;

    public static bool SameUrl(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b)) return true;
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        if (string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase)) return true;
        return System.Uri.TryCreate(a, System.UriKind.Absolute, out var ua)
               && System.Uri.TryCreate(b, System.UriKind.Absolute, out var ub)
               && string.Equals(ua.AbsoluteUri, ub.AbsoluteUri, System.StringComparison.OrdinalIgnoreCase);
    }
}
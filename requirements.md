# 需求文档：节点式浏览器画布编辑器
## 版本
V1.0
## 目标概述
开发 Windows C# 桌面图编辑器：画布上可以放置多个独立节点，节点支持多种类型，节点之间支持自由连线（不限父子、同级、跨分支）；支持 Web 浏览、文本/Markdown 编辑、节点附件；全部持久数据保存在单一 SQLite 文件，复制 db 文件即可迁移工程；区分【持久保存地址】和【临时浏览地址】。

## 技术栈约定
- UI：WPF
- Web 渲染：Microsoft.Web.WebView2（官方）
- 数据库：Microsoft.Data.Sqlite
- 编辑器：简单文本框 + Markdig（Markdown 转 HTML，复用 WebView2 预览）
- 附件存储：BLOB 存入 SQLite，附件二进制懒加载
- 语言：C# .NET

## 功能列表 & 优先级
FR-01 画布基础
优先级：高
- 空白画布，支持拖拽节点、选中节点、选中连线
- 节点可调整宽高
- 节点四周提供 4 个锚点：Top / Bottom / Left / Right
- 从锚点拖拽可以新建连线，连线吸附目标锚点
- 连线无约束：父子、同级、跨分支都允许，支持多条连线、双向连线
- 选中连线支持删除
- 画布支持平移（拖动空白），可选缩放

FR-02 节点类型
优先级：高
三种节点类型：
1. Web 节点：承载 WebView2
   - 持久基准 Url：http / https / file:// 本地 html
   - WebView 内跳转链接、地址栏输入新地址：仅内存临时状态，不修改数据库基准 Url
   - 提供按钮：保存当前浏览地址为节点默认地址；恢复为基准地址
2. Text 节点：纯文本简单编辑器
3. Markdown 节点：文本编辑 + WebView2 预览（Markdig 渲染）

FR-03 节点运行时规则
优先级：高
- 内存模型区分持久模型 GraphNode 和运行时状态 GraphNodeRuntime
- CurrentWebAddress：运行时当前浏览地址，不等于 Node.Url 时标记脏状态
- WebView2 懒加载：节点进入可视区/展开才创建；折叠、移出视口、长期闲置执行释放（LRU）
- 同时存活 WebView 实例上限 20，超出自动回收闲置
- 节点拖动过程临时隐藏 WebView，避免 HWND 遮挡、闪烁

FR-04 节点内容编辑
优先级：高
- Text：多行文本编辑
- Markdown：源码编辑，预览渲染
- 内容变更防抖保存（500ms）写入 SQLite
- 支持撤销/重做（可选，低优先级）

FR-05 节点附件
优先级：高
- 每个节点可挂载不限数量附件
- 附件元数据 + 二进制 BLOB 存入 node_attachment
- 附件二进制懒加载：加载工程只读取名称、mime、大小；打开附件时才读取 data
- 支持添加附件（选择本地文件）、删除附件、另存到本地、打开附件
- 实现虚拟协议 attachment://attachId，WebView2 拦截该请求，返回对应节点附件流
  - 安全限制：attachment:// 只允许访问所属节点的附件，禁止跨节点读取
- 节点删除时，级联删除全部附件

FR-06 工程持久化
优先级：高
- 所有持久数据存入 SQLite，单 .db 文件即可完整迁移工程
- 工程表、节点表、连线表、附件表
- 打开工程：加载全部节点元信息、连线、附件元信息；不预加载全部附件 BLOB
- 保存：事务批量写入，WAL 模式开启
- 临时浏览地址不随工程保存，重开工程恢复基准 Url

FR-07 本地文件浏览
优先级：高
- Web 节点基准地址支持 file:// 本地 html
- WebResourceRequested 拦截，处理本地相对资源路径，规避 file 协议限制
- 本地 html 可以通过 attachment:// 引用当前节点附件

FR-08 UI 交互
优先级：中
- 右键菜单：新建节点（选择类型）、删除节点、添加附件
- 节点标题栏展示标题 + 状态标记（临时地址已偏离基准）
- 附件面板：列表展示该节点全部附件
- 保存/另存工程、打开已有工程

FR-09 性能约束
优先级：中
- 大量节点视口外自动释放 WebView
- 附件 BLOB 不一次性全量加载
- 避免高频数据库刷新，使用防抖 + 批量事务

FR-10 导出（可选）
优先级：低
- 可选：导出画布快照图片；导出 Markdown / html

## 数据库表结构
```sql
PRAGMA journal_mode=WAL;

CREATE TABLE project (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    created_at TEXT DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE graph_node (
    id TEXT PRIMARY KEY,
    project_id INTEGER NOT NULL,
    x REAL NOT NULL DEFAULT 0,
    y REAL NOT NULL DEFAULT 0,
    width REAL NOT NULL DEFAULT 320,
    height REAL NOT NULL DEFAULT 240,
    title TEXT,
    node_type TEXT NOT NULL, -- "web","text","markdown"
    url TEXT,
    content TEXT,
    is_collapsed INTEGER DEFAULT 0,
    FOREIGN KEY(project_id) REFERENCES project(id)
);

CREATE TABLE graph_link (
    id TEXT PRIMARY KEY,
    project_id INTEGER NOT NULL,
    source_node_id TEXT NOT NULL,
    source_anchor TEXT NOT NULL, -- Left/Right/Top/Bottom
    target_node_id TEXT NOT NULL,
    target_anchor TEXT NOT NULL,
    FOREIGN KEY(project_id) REFERENCES graph_node(id)
);

CREATE TABLE node_attachment (
    id TEXT PRIMARY KEY,
    node_id TEXT NOT NULL,
    name TEXT NOT NULL,
    mime_type TEXT,
    size INTEGER NOT NULL DEFAULT 0,
    data BLOB NOT NULL,
    created_at TEXT DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY(node_id) REFERENCES graph_node(id) ON DELETE CASCADE
);

CREATE INDEX idx_node_project ON graph_node(project_id);
CREATE INDEX idx_link_project ON graph_link(project_id);
CREATE INDEX idx_attach_node ON node_attachment(node_id);

C# 核心模型

public enum NodeKind
{
    Web,
    Text,
    Markdown
}

public class GraphNode
{
    public string Id { get; set; }
    public long ProjectId { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string Title { get; set; }
    public NodeKind NodeKind { get; set; }
    public string Url { get; set; }
    public string Content { get; set; }
    public bool IsCollapsed { get; set; }
}

public class GraphLink
{
    public string Id { get; set; }
    public long ProjectId { get; set; }
    public string SourceNodeId { get; set; }
    public string SourceAnchor { get; set; }
    public string TargetNodeId { get; set; }
    public string TargetAnchor { get; set; }
}

public class NodeAttachment
{
    public string Id { get; set; }
    public string NodeId { get; set; }
    public string Name { get; set; }
    public string MimeType { get; set; }
    public long Size { get; set; }
    public byte[] Data { get; set; }
}

public class GraphNodeRuntime
{
    public GraphNode Node { get; set; }
    public string CurrentWebAddress { get; set; }
    public bool IsDirtyWebLocation => CurrentWebAddress != Node.Url;
    public List<NodeAttachment> Attachments { get; set; } = new();
    public WebView2 WebView { get; set; }
}

用户动作	是否写入 SQLite
新建节点，设置基准 url / 本地文件	✅
WebView 点击链接、输入新网址跳转	❌（仅内存 CurrentWebAddress）
点击【保存当前地址作为节点默认地址】	✅ 更新 graph_node.url
点击【恢复默认地址】	❌，仅导航回 Node.Url
Text / Markdown 编辑器修改内容	✅（防抖）
添加、删除附件	✅
拖动节点，修改位置大小	✅（按需防抖）
创建、删除连线	✅
关闭重开工程	❌ 不保留临时浏览地址，恢复基准状态

## 验收标准

1. 复制 db 文件到另一台机器，打开程序，节点、连线、附件均可正常加载
2. Web 节点内点击外链跳转，数据库 url 不变
3. 支持同级、跨分支任意两个锚点连线
4. 节点折叠后 WebView2 释放；展开重建
5. 附件打开时才读取 BLOB，工程加载不会一次性加载全部附件二进制
6. attachment:// 协议只能访问本节点附件
7. Markdown 编辑可实时预览
8. Web 节点支持 file:// 本地 html，html 可以引用附件
9. 节点拖动时 WebView 隐藏，无遮挡闪烁
10. 超过 20 个 WebView 实例时 LRU 回收闲置节点

## 开发顺序建议

1. 数据层：SQLite 表 + 仓储，单元测试读写节点、连线、附件（元数据 + 懒加载二进制）
2. 画布基础：节点、锚点、连线、拖拽，不引入 WebView
3. 节点编辑器：Text / Markdown
4. WebView2 集成、临时地址逻辑、attachment:// 拦截
5. 附件面板 UI
6. 整体联调、性能优化

## 待确定（开放项，实现时默认按上面规则）

- 单附件最大限制：默认 50MB，提示超大附件
- WebView 实例隔离策略：每个 WebView 独立上下文
- 撤销栈：非基础必做，后期追加
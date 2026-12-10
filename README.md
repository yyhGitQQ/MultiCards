# MultiCards — 节点式浏览器画布编辑器

按 `requirements.md` 实现的 Windows 桌面图编辑器：画布上可放置 Web / 文本 / Markdown 三类节点，节点之间可任意连线，
整个工程（含附件二进制）保存在单个 SQLite 文件里，复制 db 即可迁移。

## 运行

```powershell
dotnet build
dotnet run
```

要求：.NET 8 桌面运行时 + WebView2 运行时（Win10/11 一般已自带 Edge WebView2）。
首次启动会在 `data\Projects\未命名工程.db` 自动建一个空工程，
也可以在工具栏「新建工程 / 打开工程 / 另存为」里指定任意位置。

## 数据目录

数据目录按运行形态决定，优先级从高到低：

1. 环境变量 `MULTICARDS_DATA`（想强制指定位置时用，比如把库放到 D 盘）；
2. **MSIX / 商店版**：`%LOCALAPPDATA%\MultiCards` —— 打包后安装目录 `WindowsApps` 只读，写进去会被 MSIX 虚拟化到用户容器里，用户根本找不到自己的工程，所以必须显式换目录；
3. **便携版**：exe 旁边的 `data`；
4. 便携版所在位置不可写（`C:\Program Files` 等）时退回 `%LOCALAPPDATA%\MultiCards`。

判断有没有包标识用 `GetCurrentPackageFullName`：返回 `15700`（`APPMODEL_ERROR_NO_PACKAGE`）就是没打包，不用引 WinRT。当前形态会显示在「帮助 → 关于」里，跟实际路径一起列出来。

便携版（也是日常开发用的这一套）目录结构：

```
data\
├─ skins.xml            皮肤配色（首次运行自动生成）
├─ logs\app.log         运行日志
├─ Projects\            新建工程的默认位置
├─ session.json         会话快照（打开着哪些工程、各自视口、是否正常退出）
├─ backups\             每日工程快照（<工程名>-yyyyMMdd.db，留 7 天）
├─ open-projects.txt    上次打开的工程列表（老版本兼容）
├─ last-project.txt     上次激活的工程（老版本兼容）
└─ WebView2\            WebView2 缓存（占空间最多的一项）
```

- **工程路径按需存相对路径**：工程在 `data` 目录内（比如默认的 `data\Projects\xxx.db`）时，配置文件里记录的是相对 data 的路径（`Projects\xxx.db`），所以把整个程序目录拷到别的机器或盘符，双击就能接着用；`data` 之外的工程仍存绝对路径。
- 老版本的数据在 `%LOCALAPPDATA%\MultiCards`：首次启动新版会把 `skins.xml`、`last-project.txt`、`open-projects.txt` 复制过来（不覆盖已有文件）。老目录里的 `WebView2` 缓存确认新版正常后可以直接删掉腾出 C 盘空间。
- 想整个程序搬家：把 exe 和 `data` 一起拷走即可，工程 db 自带全部内容（背景图、附件都在库里）。
- **打 MSIX 时要注意**：打包产物里不要带 `data` 目录（那是运行期生成的），工程文件交给用户在 `%LOCALAPPDATA%\MultiCards\Projects` 里存放；数据路径的差异由 `AppPaths` 一处兜住，界面代码不用改。

## 自动保存与崩溃恢复

没有撤销/重做（画布这类编辑，撤销栈的收益远不如"永远不丢"），换来的是三层兜底：

1. **20 秒自动保存**：`DispatcherTimer` 定期把当前工程写库，并把"开着哪些工程、各自缩放和平移"写进 `session.json`。静默执行，失败只写日志。
2. **崩溃恢复**：启动时先写一次 `cleanExit=false` 心跳，正常关窗才置 `true`。下次启动若读到 `false`，弹窗问"要恢复上次这 2 个工程和各自的视口吗"，选否就从默认工程开始，工程文件本身不动。全局异常捕获里也会先调 `EmergencySave()` 抢救一遍再弹错误框。
3. **每日工程快照**：工程第一次打开时在 `data\backups` 留一份 `<工程名>-yyyyMMdd.db`（用 SQLite 的 `BackupTo`，不冒 WAL 拷贝的风险），保留 7 天。

`session.json` 是纯文本，误删也只是回到"重新打开工程"的状态：

```json
{
  "Projects": [ { "Path": "E:\\temp\\日记1.db", "Zoom": 0.85, "OffsetX": 120, "OffsetY": 80 } ],
  "Active": "E:\\temp\\日记1.db",
  "CleanExit": true,
  "SavedAt": "2026-12-10 08:15:12"
}
```

## 导出图片 / PDF

工具栏「工程 → 导出」：只导当前画布上**可见**的节点（收起的下游卡片不参与），连线两端都在导出集合里才画。两种格式：

| 格式 | 实现 | 说明 |
| --- | --- | --- |
| PNG | Skia 位图，默认 2 倍分辨率 | 超过 8000 万像素自动降倍率，防止爆内存 |
| PDF | `SKDocument.CreatePdf`，页尺寸 = 内容包围盒 | 文字仍是文字，可搜索、可打印 |

绘制顺序与界面一致：画布底色（渐变也照搬）→ 网格 → 工程背景图（cover，90% 不透明）→ 连线（同一套贝塞尔控制点算法）→ 节点（圆角 8、标题栏 30、边框 1、内边距 9）。深底自动转浅字也复刻了 `NodeView.AutoTextColor`。

两个已知取舍：

- 网页节点的网页内容导不出来（WebView2 的画面不在 WPF 可渲染树里），只画地址 + 一句说明；节点内的图片附件不参与导出；Markdown 导出为去标记的纯文本。
- PDF 会内嵌中文字体（Skia 不做子集化），文件通常 10 MB 上下；只在群里传图用 PNG 更合适。

## 技术栈

| 层 | 选型 |
| --- | --- |
| UI | WPF (net8.0-windows) |
| Web 渲染 | Microsoft.Web.WebView2 |
| 数据库 | Microsoft.Data.Sqlite（WAL） |
| Markdown | Markdig（渲染后交给 WebView2 预览） |
| 附件 | BLOB 存入 SQLite，懒加载 |
| SVG 光栅化 | Svg.Skia（WPF 不认 SVG，文本节点背景靠它转位图） |

## 代码结构

```
MultiCards.csproj
Assets/app.ico                应用图标（16/24/32/48/64/128/256 七帧；小尺寸用简化版图形，保证缩到 16px 还认得出）
App.xaml(.cs)                 入口
MainWindow.xaml(.cs)          工具栏、左侧工程列表、画布、平移缩放、连线绘制、多工程会话与生命周期调度
Controls/NodeView.xaml(.cs)   单个节点：标题栏、内容区、锚点、缩放柄、附件面板
Models/Models.cs              GraphNode / GraphLink / NodeAttachment / GraphNodeRuntime
Data/Database.cs              SQLite 表结构、仓储、事务保存、附件懒加载
Services/WebViewManager.cs    WebView2 懒加载 + LRU 回收 + attachment:// 拦截
Services/AppPaths.cs          数据目录解析（MSIX 走 %LOCALAPPDATA%，便携版走 exe 旁 data）与老配置搬运
Services/SessionState.cs      会话快照 data\session.json + 每日工程快照 data\backups
Services/CanvasExporter.cs    导出 PNG / PDF（Skia 绘制，与界面同一套布局算法）
ExportWindow.xaml(.cs)        导出选项小窗（格式 / 是否含网格）
Services/Debouncer.cs         防抖保存
Services/MimeTypes.cs         MIME 推断与大小格式化
Services/Themes.cs            皮肤目录（11 套配色 + 画布底纹）与资源注入
Services/SkinConfig.cs        skins.xml 读写：内置配色 ↔ 配置文件的序列化与解析
Services/BrushFactory.cs      颜色文本语法（纯色 / 线性渐变 / 径向渐变 / 网格线）的解析与回写
Services/NodeImages.cs        背景图加载：位图解码 + SVG 光栅化 + 遮罩合成
Resources/ToolIcons.xaml      工具栏图标的矢量线稿（只有形状，玻璃底板与渐变描边颜色由皮肤推导）
```

## 已实现的功能

**画布（FR-01）**：拖动节点、选中节点/连线、右下角缩放柄改尺寸、四向锚点（Top/Bottom/Left/Right）、
从锚点拖出连线并吸附到最近锚点、任意节点间连线（不限父子/同级/跨分支、可多条、可双向）、
选中连线按 Delete 删除、拖动空白平移、Ctrl+滚轮缩放（20%–250%）、滚轮纵向平移、适应视图 / 缩放输入框、
↑ 放大 / ↓ 缩小（以视口中心为锚点，按住 Ctrl 步进更大 —— 普通 1.1 倍、Ctrl 1.25 倍）、
← → 左右平移画布（内容跟着箭头方向走，普通 80、Ctrl 240 个屏幕像素，缩放比例不变）。

缩放比例是一个**可直接输入**的文本框（右侧 ▾ 弹常用档位）：点进去就能输任意百分比，回车生效、Esc 放弃，
输入 `135`、`135%`、`135.5` 都认；超出上下限会夹到边界并在状态栏提示，输入非数字则退回当前真实比例。
常用档是 25% / 50% / 75% / 100% / 125% / 150% / 200% / 250%，点一下即以视口中心为锚点缩放。
Ctrl+滚轮、方向键改比例后框里同步显示实际值（保留一位小数，133.5% 不会显示成 134%），
不会出现"显示 100%、实际是 157%"的错位。

节点坐标可以是负数：适应视图后内容居中，视口左上角对应的世界坐标通常是负值，所以拖动与新建都不做 0 下限夹取；
负坐标的节点照常渲染、照常命中。若某张卡片被拖到视野外，点「适应视图」即可按所有节点的包围盒重新框回。

**子卡片收起 / 展开**：卡片标题栏上的 `⊟` / `⊞N` 按钮。子卡片指顺着连线箭头方向（本节点为起点）能到达的所有下游节点，
递归计算——孙节点也算。收起时下游卡片与相关连线一起隐藏，按钮变成 `⊞N` 并高亮显示被藏起来的数量；
展开即恢复。状态存进 `graph_node.children_collapsed`，重开工程保持；隐藏的卡片不参与「适应视图」取景，
删除节点/连线或新建节点时会重新计算隐藏关系，环状连线不会把自己藏起来。

**节点类型（FR-02）**：Web（WebView2 + 地址栏）、文本（纯文本编辑）、Markdown（源码 + 右侧实时预览）。
Web 节点支持 http/https/file:// 本地 html；地址栏跳转、页内点链接、target=_blank 都只改运行时地址。

**运行时规则（FR-03）**：`GraphNode`（持久）与 `GraphNodeRuntime`（当前地址、附件元信息、WebView 引用）分离；
`CurrentWebAddress != Node.Url` 时标题栏亮橙色脏标记；WebView2 进入视口才创建，折叠/移出视口/超限回收；
同时存活上限 20（`WebViewManager.MaxLiveViews`）；拖动节点、拖拽缩放时临时隐藏 WebView 以避免 HWND 遮挡。

**内容编辑（FR-04）**：500ms 防抖写库；Markdown 300ms 防抖刷新预览。

**附件（FR-05）**：任意数量、单文件上限 50MB；只加载元信息，打开/另存时才读 BLOB；
删除节点级联删除附件；`attachment://{nodeId}/{attachmentId}` 由 WebView2 拦截返回字节流，
服务端再按 `id + node_id` 双条件查询，越权请求返回 403（`attachment://{attachmentId}` 简写也支持）。
顶层导航到 `attachment://` 时 Chromium 不允许，程序会透明地换成等价的虚拟 https 主机，链接依然可点开。

**工程持久化（FR-06）**：project / graph_node / graph_link / node_attachment 四张表，WAL 模式，
打开工程只读元信息，保存用单事务批量写入并清理孤儿行；临时浏览地址不落库，重开恢复基准地址。
另存为使用 SQLite Backup API，复制出的 db 文件含全部附件。

**本地文件（FR-07）**：`file://` 页面正常加载（附带 `--allow-file-access-from-files`），
页面里用 `attachment://` 引用同节点附件；已验证本地 html 内 `<img src="attachment://...">` 可正常显示。

**UI 交互（FR-08）**：空白右键新建三种节点；节点右键 / 标题栏右键可加附件、存址、删除节点；
标题栏显示标题（双击重命名）与状态标记；附件面板含 添加/打开/另存为/复制链接/删除；
工具栏是 Ribbon 风格：按「工程 / 节点 / 视图 / 外观 / 帮助」五组排开，组间细线分隔、底部有分组名。
每个动作是一个大按钮——44px 亚克力图标底板 + 底下文字；缩放、皮肤两个下拉框作为组内小控件垂直居中对齐。
悬停只改底色与边框颜色、不改边框厚度（`Bd` 常态就带 1px 透明边框），所以鼠标进出时按钮不会跳。
（旧版是 21px 图标 + 右侧文字的小按钮，会折两行；Ribbon 版单行铺满，图标更大更好点。）

分组可以折叠：点组名右边的小箭头，整组收成一条竖排组名的窄条，再点一下就展开（`Controls/RibbonGroup.cs`
是一个带 `Header` / `IsCollapsed` 的 ContentControl，模板在 `MainWindow.xaml` 的 `RibbonGroupStyle` 里）。
折叠只换内容区的可见性、组高不变，所以不会让整条工具栏跳动。

「帮助 → 关于」弹出关于窗口（`AboutWindow.xaml`）：显示应用图标、版本号、版权与 .NET 运行时信息，
另有一个「打开数据目录」按钮直达 `data`。版本号和版权取自 `MultiCards.csproj` 的
`<Version>` / `<Copyright>`，改文案只改这两行再编译。

**性能（FR-09）**：视口外自动释放、附件二进制懒加载、防抖 + 批量事务。

未实现：FR-10 导出（需求里标注为可选、低优先级）；撤销/重做（需求标注可选）。

## 多工程

左侧「已打开的工程」列表里放的是当前同时打开的若干个 db：

- 点列表项切换工程，右侧画布换成该工程的节点/连线/皮肤/缩放平移；每个工程有独立的数据库连接（`ProjectSession`）。
- 切走时不销毁界面：把 `NodeView` 从可视树摘下来暂存到会话里，并 `ReleaseAll` 掉 WebView2；
  切回来按暂存状态挂回，已创建的节点不重新从库里读，WebView 也只在需要时重建。每个工程的缩放、平移、皮肤各记一份。
- 列表项右侧的 `✕` 关闭单个工程；只剩一个时不允许关，状态栏提示「这是最后一个工程，先打开别的工程再关闭它」。
  「另存为」会把当前工程写成新文件，关掉旧会话、以新文件开一个新会话。
- 「打开工程」对话框支持多选，一次开多个，只有第一个成为当前工程。
- 启动时读 `data\open-projects.txt`（每行一个路径）逐个打开，再用 `last-project.txt` 决定激活哪个；
  两个文件都没有时回落到 `data\Projects\未命名工程.db`。
- 关窗口时所有打开着的工程都各自落库。只写真正加载过（在画布上出现过）的工程——没加载过的会话 `Views` 是空的，
  写下去会把库里的节点清空。

## 皮肤与节点样式

**皮肤（11 套）**：浅色、深色、赛博朋克、终端绿、羊皮纸，以及后来加的 6 套炫技款——极光（深青极夜 + 薄荷荧光）、
熔岩（焦黑岩底 + 橙红余烬）、午夜蓝（深蓝极夜 + 冰蓝）、蒸汽波（紫粉霓虹网格）、蒸汽铜（黄铜暗棕 + 衬线字）、
樱粉（浅粉纸感 + 淡青点缀）。工具栏「皮肤」下拉切换，立即生效并写入工程库
（`project.skin`），换机器打开同一 db 保持同一皮肤。皮肤覆盖窗口、工具栏、按钮、画布底纹（赛博朋克 / 终端绿 / 极光 /
熔岩 / 午夜蓝 / 蒸汽波 / 蒸汽铜带网格）、节点外壳与标题栏、文本区、强调色、连线色、Markdown 预览配色；羊皮纸 / 蒸汽铜 / 樱粉
会把 Markdown 预览和源码区换成衬线字体。

这 11 套只是出厂默认值：所有配色都在 `data\skins.xml` 里，改完点「重载」即时生效，
颜色支持纯色与渐变。详见下面的「皮肤配置文件」。

**节点字体**：文本 / Markdown 节点标题栏的「Aa」按钮打开样式面板，里面分成两组——**标题**和**正文**，
互不影响：

- 标题：字体（系统字体下拉，也可手输）、字号 8–22、颜色（8 个预设色块 + `#RRGGBB`）
- 正文：字体、字号 8–96、字色（12 个预设色块 + `#RRGGBB`）
- 背景图片：PNG / JPG / GIF / BMP / WebP / SVG，20MB 上限
- 背景色：12 个预设色块 + `#RRGGBB`，留空或点「跟随皮肤」恢复
- 背景遮罩：0–0.9 滑杆，越大文字越清楚

背景色单独设置时就是内容区的底色（文本节点铺在 `RichTextBox` 上、Markdown 节点铺在源码框和右侧预览的 `body` 上）；
同时设了背景图时，它改充当压在图上的遮罩色——这样"图 + 同色系蒙版"能直接调出来，不必再挑黑或白的遮罩。

标题字号上限压到 22 是因为标题栏固定 30px 高，再大就会被裁切；标题默认仍是 12px 半粗 + 皮肤标题色。
字体留空（或填成与皮肤默认字体相同的值）表示跟随皮肤，换皮肤时会一起变。

样式按节点保存到 `graph_node` 的
`font_family / font_size / font_color / title_font_family / title_font_size / title_color / bg_attachment_id / bg_overlay / bg_color` 列，
打开旧库时自动 `ALTER TABLE` 补列，旧数据不受影响。

样式面板里的可编辑下拉与滚动条都自绘了模板：系统 Aero2 模板把输入区和滚动条写死成白色，在深色/赛博朋克皮肤下会露白。

**背景图的实现差异**：Markdown 预览由 Chromium 渲染，SVG 直接作为 CSS `background-image` 内嵌 data URI；
文本节点的编辑器是 WPF `RichTextBox`，WPF 本身不支持 SVG，所以用 Svg.Skia 先把矢量图光栅化成长边 1200px 的位图，
再叠半透明遮罩合成 `DrawingBrush`。预览里的 SVG 保持矢量（缩放不糊），编辑器里是位图。
背景图本身存成该节点的附件（`node_attachment` BLOB），所以工程依然是一个 db 文件；在附件面板里删掉它，背景会自动解除引用。

## 皮肤配置文件（skins.xml）

上面 11 套皮肤只是"出厂默认"。真正的配色放在外部配置文件里：

```
data\skins.xml
```

首次运行会自动按内置配色生成一份（UTF-8 带 BOM，方便记事本打开中文不乱码），之后这个文件就是唯一数据源。
工具栏「XML」直接用系统默认程序打开它，「重载」重新读取并立即套用到当前工程，不用重启程序。

文件长这样，每套皮肤一个 `<Skin>`，颜色既可以写在 `canvas` 这类属性上，也可以写成 `<Color key="..." value="..."/>` 子元素：

```xml
<Skin id="cyberpunk" name="赛博朋克" dark="true"
      canvas="linear(45): #0A0614, #1A0B33, #07121F"
      grid="#2A0E4F" gridStep="44">
  <Color key="Accent" value="#00F0FF" />
  <Color key="TitleFg" value="#FF4FD8" />
  ...
</Skin>
```

**颜色值语法**（纯色与渐变混用，随手就能调出炫的效果）：

| 写法 | 含义 |
| --- | --- |
| `#RRGGBB` | 纯色 |
| `#AARRGGBB` | 带透明度的纯色（网格线常用半透明，如 `#3AFF71CE`） |
| `linear(45): #0077B6, #FF00FF` | 线性渐变，括号里是角度（0 = 从左到右，90 = 从上到下，可省略，默认 45） |
| `linear: #0A0614, #1A0B33, #07121F` | 三段渐变，颜色越多越平滑 |
| `radial: #FFFFFF, #123456` | 径向渐变 |

**属性说明**：`canvas` 是画布底色（纯色或渐变），`grid` 是网格线颜色（留空则没有网格），`gridStep` 是网格边长（像素），
`editorFont` / `markdownFont` 是文本区与 Markdown 预览的字体栈。属性里没写的项沿用内置值，`<Color>` 里不认识的 key
或解析不了的值不会被当成错误——只在 `data\logs\app.log` 里写一条警告，然后继续用默认值。

底色和网格是两层画的（底色铺满整个视口，网格是只有线条的透明平铺层），所以渐变不会被 44px 的方格切成棋盘。
顺序也是固定的：底色 → 网格 → 工程背景图 → 节点。

**工具栏图标颜色**：图标是 `Resources/ToolIcons.xaml` 里的矢量线稿（16×16 坐标系），只有形状没有颜色，
外面套一层玻璃亚克力底板，两者颜色都在运行时从皮肤推导：底板 = 按钮文字色（低透明度）+ 一点强调色，
字形描边 = 按钮文字色 → 强调色的斜向渐变。所以换皮肤时整排图标自动变色，不需要为每套皮肤准备图片。
配置里**可以不写** `ToolIcon`——不写就跟随按钮文字色 `BtnFg`；想单独指定图标基色时，在对应 `<Skin>` 里加一句：

```xml
<Color key="ToolIcon" value="#FFC400" />
```

取色顺序是 `ToolIcon` → `BtnFg` → `ToolbarFg` → 兜底浅灰，并且会跳过完全透明的颜色（透明度为 0 视为"看不见"自动往后退），
所以无论用户怎么改 xml，工具栏图标都不会消失。生成的 skins.xml 里每套皮肤都带一行注释掉的示例，取消注释即可启用。

## 工程画布背景图

工具栏「画布背景」或画布右键菜单「设置画布背景…」给当前工程挑一张背景图（PNG / JPG / GIF / WEBP / BMP / SVG，20MB 上限）。
存进 `project_asset` 表（`kind = 'canvas-bg'`，`data` 是 BLOB），随工程走：换机器只要拷 db，背景图照样在。
图固定在视口里，不随拖动平移、不随缩放变形，铺在底纹之上、节点之下；右键「清除画布背景」即可去掉。

## 正文插入图片

文本节点和 Markdown 节点的标题栏都有「图」按钮（Web 节点没有），点它选一张本地图片就会插到当前光标处：
PNG / JPG / GIF / BMP / WebP，20MB 上限。图片存成该节点的附件（`node_attachment` BLOB），工程照样只有一个 db 文件。

- **文本节点**：编辑器是 `RichTextBox`，图片是行内元素（`InlineUIContainer`），插在光标处，**和文字并排**：
  光标在行首时图片独占一行，光标在文字中间时文字在图片左右两侧流动。
- **拖放插图**：直接把图片文件从资源管理器拖进正文（文本节点或 Markdown 源码区）即可插入，支持多选；
  也能拖网页里的图片（位图数据）进来。超过 20MB 的文件会被跳过并在状态栏提示。
- **改大小**：鼠标移到正文图片上，右下角会出现一个方块手柄，拖它按原图比例缩放，最大到「节点宽 - 40」，松手立刻写库。
- **Markdown 节点**：源码里插入 `![文件名](attachment://<附件id>)`，右侧预览把 `attachment://` 换成 data URI 渲染，
  所以预览是离线的，不依赖自定义协议，也不会因为切节点而闪白。预览里的图片统一 `max-width:100%`，随卡片宽度自适应。
- **圆角**：正文图片四角都是 4px 圆角（卡片本身是 8px，图片用小一点更不抢眼）。文本节点用 `Image.Clip` 的圆角矩形裁剪（尺寸变化时重建，
  图小的时候半径按短边一半收窄）；Markdown 节点则在预览 CSS 里写 `img{border-radius:4px}`，由 Chromium 自己裁。
- **双击预览**：正文图片双击会开一个独立窗口（`ImagePreviewWindow`）看原图，窗口自带 WebView2，
  所以 **SVG 的 SMIL/CSS 动画、GIF 在这里是真的在动**；窗口里点图片可在「适应窗口 / 原始尺寸」之间切换。
  关键点是它完全脱离画布：不参与拖动/缩放/平移，也就不存在 HWND 跟不上变换的闪烁问题，关掉即销毁，
  临时文件放在 `%TEMP%\MultiCards.Preview\<guid>\`，窗口一关就连目录一起删。WebView2 起不来时退回系统默认查看器。
  正文本身继续显示静态位图（SVG 由 Svg.Skia 光栅化首帧），保证拖拽、导出、圆角裁剪都不受影响。
- 粘贴板里的图片（Ctrl+V）会自动编码成 PNG 落库，同样跟着工程走。

**正文内容怎么存**：正文始终是可读纯文本，文字和图片按出现顺序拼接，图片写成 `[[img:<附件id>]]`，
存过尺寸的写成 `[[img:<附件id>|w=265|h=155]]`（逻辑像素）。打开工程时按正则逐行解析，命中占位就重建图片元素并按记录恢复大小。
选这个格式而不是 XAML/RTF，是因为实测 `XamlWriter.Save` 会把 `InlineUIContainer` 写成裸 `<Image>`
塞进段落，重新加载拿不到图片；RTF 不支持内嵌位图。纯文本格式的好处是旧库零迁移、内容能被外部工具直接查看。

附件被删掉后，正文里的那张图会变成红色提示「［图片附件缺失：id］」，不会静默丢内容。

## WebView2 与拖动 / 平移

WebView2 在 WPF 里是个 HWND（`HwndHost`），两件事跟普通控件不一样：

1. 父容器 `Visibility=Collapsed` **不会**让它消失，HWND 还留在屏幕原处；
2. 卡片移动（改 `Canvas.Left/Top`）或画布平移/缩放（`RenderTransform`）时，HWND 的屏幕坐标不跟手。

表现就是：拖 Markdown 卡片时，右侧预览会脱离卡片、留在原地。现在统一处理成——拖动、平移、缩放期间把 WebView
从可视树里摘下来（格子里的提示文本换成「拖动中，预览暂时隐藏」），等交互结束（视口 120ms 防抖后）再挂回去并重新 `UpdateLayout()`，
HWND 落在新位置。摘挂不销毁控制器，页面状态还在，只是要重新对齐坐标。

1. 需求 DDL 里 `graph_link.project_id` 的外键写成了 `REFERENCES graph_node(id)`，这会让所有连线写入报
   `FOREIGN KEY constraint failed`。实现改为 `REFERENCES project(id)`，并对旧库做了自动迁移
   （检测到错误外键时重建 graph_link 表，数据保留）。
2. `attachment://` 顶层导航会被 Chromium 拒绝，因此做了上述虚拟主机映射；资源引用仍然走原生 `attachment://`。

## 日志与故障排查

运行日志：`data\logs\app.log`（启动时覆盖写入）。

WebView2 初始化做了三级降级，任何一级失败都会写日志并继续尝试下一级，不再让异常冒到 UI 线程：

1. 自定义协议环境 + `data\WebView2` 数据目录；
2. 去掉自定义协议注册（本机 WebView2 1.0.3351.48 / 运行时 148 上 `CoreWebView2EnvironmentOptions.CustomSchemeRegistrations`
   返回 null，此时 `attachment://` 只靠 `WebResourceRequested` 过滤，功能不受影响）；
3. 换到 `%TEMP%\MultiCards.WebView2\{pid}` 数据目录重试，最后退回系统默认环境。

全部失败时节点里会直接显示失败原因和日志路径，而不是白屏。

## 验收自测记录

用临时工程做过以下自动化/人工验证：

- 复制 db（另存为）后重新打开：节点、连线、附件（含 BLOB）都在。
- 页内跳转只改运行时地址，`graph_node.url` 不变；点「存址」才写库，点「回退」只导航。
- 三点连线：Web->Markdown、Web->Text、Text->Markdown 任意锚点均成功。
- 折叠 Web 节点：存活 WebView 2 -> 1；展开后 1 -> 2，高度恢复 330。
- 打开工程时附件元信息 `Data` 全为 null；按附件 ID + 节点 ID 查询才拿到字节。
- 跨节点读取 `attachment://{otherNode}/{attachmentId}` 被拒（`img` 加载失败）。
- Markdown 源码修改后右侧预览同步渲染（含表格）。
- 本地 `file://` html 通过 `attachment://` 引用图片成功加载。
- 把 `MaxLiveViews` 压到 3 并创建 5 个 Web 节点：存活数稳定为 3，被回收节点显示回收提示。
- 正文插图：文本节点写入 `[[img:<id>]]`、Markdown 写入 `![alt](attachment://<id>)`，重开工程后两者都能渲染出同一张图。
- 行内混排：同一段写成「左边文字［图］右边文字」，重开后元素顺序仍为 文字→图→文字，图片按 `|w=|h=` 恢复尺寸。
- 拖放插图：把图片文件拖到正文光标处，段落数不变、内容末尾追加新的 `[[img:<新id>]]`。
- 拖动 Markdown 卡片：拖动中预览显示「拖动中，预览暂时隐藏」，松手后预览回到卡片内部；画布平移、缩放同理。
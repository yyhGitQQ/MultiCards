using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using MultiCards.Controls;
using MultiCards.Data;
using MultiCards.Models;
using MultiCards.Services;
using IOPath = System.IO.Path;
using Path = System.Windows.Shapes.Path;

namespace MultiCards;

public partial class MainWindow : Window
{
    private sealed class LinkVisual
    {
        public required Path Hit { get; init; }
        public required Path Line { get; init; }
        public required Polygon Arrow { get; init; }
    }

    /// <summary>一个打开着的工程。切片切换时只换内存里的指针，不重建数据库连接。</summary>
    private sealed class ProjectSession
    {
        public required string Path { get; set; }
        public required Database Db { get; set; }
        public bool Loaded { get; set; }
        /// <summary>切走时把可视树上的 NodeView 暂存在这里，切回来直接挂回去。</summary>
        public Dictionary<string, NodeView> Views { get; } = new(StringComparer.Ordinal);
        public List<GraphLink> Links { get; } = new();
        public double Zoom { get; set; } = 1;
        public double OffsetX { get; set; } = 60;
        public double OffsetY { get; set; } = 60;
    }

    /// <summary>左侧列表的数据项。</summary>
    public sealed class ProjectListItem
    {
        public required string Name { get; init; }
        public required string Folder { get; init; }
        public required string FullPath { get; init; }
    }

    private static readonly string[] AnchorSides = { "Left", "Right", "Top", "Bottom" };

    private static Brush LinkBrush => ThemeManager.Current.Link;
    private static Brush LinkSelectedBrush => ThemeManager.Current.LinkSelected;

    private readonly Dictionary<string, NodeView> _nodeViews = new(StringComparer.Ordinal);
    private readonly List<GraphLink> _links = new();
    private readonly Dictionary<string, LinkVisual> _linkVisuals = new(StringComparer.Ordinal);
    private readonly HashSet<GraphNode> _pendingGeometry = new();

    private readonly Debouncer _geometryDebouncer;
    private readonly Debouncer _viewportDebouncer;

    /// <summary>自动保存节拍：定期把当前工程落库，并把会话/视口写进 session.json。</summary>
    private DispatcherTimer? _autosaveTimer;
    private static readonly TimeSpan AutosaveInterval = TimeSpan.FromSeconds(20);

    private Database? _db;

    /// <summary>打开着的工程，按路径索引；_activeSession 指向当前显示在画布上的那个。</summary>
    private readonly Dictionary<string, ProjectSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private ProjectSession? _activeSession;
    private bool _switchingProject;

    private double _zoom = 1;
    // 缩放下拉框的常用档位（百分比）；滚轮到非档位值时把实际比例临时插到列表首位
    private static readonly int[] ZoomPresets = { 25, 50, 75, 100, 125, 150, 200, 250 };
    // 缩放硬边界（百分比），滚轮、方向键、手输统一走这两个值
    private const double MinZoomPercent = 20;
    private const double MaxZoomPercent = 250;
    private NodeView? _selectedNode;
    private string? _selectedLinkId;

    private bool _isPanning;
    private Point _panStartScreen;
    private Point _panStartOffset;

    private NodeView? _dragNode;
    private Point _dragStartWorld;
    private Point _dragStartNodePos;

    private bool _isLinkDrag;
    private bool _suppressSkinEvent;
    private NodeView? _linkSourceNode;
    private string _linkSourceAnchor = "Right";
    private Path? _ghostPath;

    public WebViewManager WebViews { get; }

    public double Zoom => _zoom;
    public Database Db => _db ?? throw new InvalidOperationException("尚未打开工程。");
    public bool HasProject => _db != null;

    public MainWindow()
    {
        // 先落地默认皮肤，XAML 里的 DynamicResource 才有值
        ThemeManager.Apply(ThemeManager.Default);

        InitializeComponent();

        ReloadSkinCombo();
        SyncZoomCombo();

        WebViews = new WebViewManager(AppPaths.WebViewCache);
        WebViews.AttachmentLoader = (nodeId, attachmentId) => _db?.LoadAttachmentData(attachmentId, nodeId);
        WebViews.AddressChanged += OnWebAddressChanged;
        WebViews.Evicted += OnWebViewEvicted;
        WebViews.ViewFailed += OnWebViewFailed;

        _geometryDebouncer = new Debouncer(TimeSpan.FromMilliseconds(400), FlushGeometry);
        _viewportDebouncer = new Debouncer(TimeSpan.FromMilliseconds(120), UpdateViewportStates);

        _autosaveTimer = new DispatcherTimer { Interval = AutosaveInterval };
        _autosaveTimer.Tick += Autosave_Tick;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        // 切到别的程序时把浮层收掉，免得它作为独立窗口浮在别人上面（Popup 是置顶窗口）
        Deactivated += (_, _) =>
        {
            if (SearchPopup.IsOpen) SearchPopup.IsOpen = false;
            if (NewNodePopup.IsOpen) NewNodePopup.IsOpen = false;
        };

        SetStatus("启动中…");
    }

    #region 启动 / 工程生命周期

    private static string DataRoot => AppPaths.Data;

    /// <summary>新建工程默认落在 data\Projects，目录不存在就先建。</summary>
    private static string EnsureProjectsDirectory()
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.Projects);
            return AppPaths.Projects;
        }
        catch
        {
            return DataRoot;
        }
    }

    private static string LastProjectFile => IOPath.Combine(DataRoot, "last-project.txt");
    private static string OpenProjectsFile => IOPath.Combine(DataRoot, "open-projects.txt");

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 会话快照优先：里面有打开过的工程、各自的视口，以及「上次是不是正常退出」
        var state = SessionState.Load();
        var restore = new List<SessionProjectState>();
        string? activePath = null;

        if (state != null)
        {
            var alive = state.Projects
                .Where(p => !string.IsNullOrWhiteSpace(p.Path) && File.Exists(p.Path))
                .ToList();

            if (alive.Count > 0 && ConfirmRestore(state, alive))
            {
                restore = alive;
                activePath = state.Active;
            }
        }
        else
        {
            // 没有 session.json（老版本升上来）时退回两个 txt 列表
            restore.AddRange(TryReadOpenProjects()
                .Where(File.Exists)
                .Select(p => new SessionProjectState { Path = p }));
            activePath = TryReadLastProject();
        }

        foreach (var item in restore) OpenProject(item.Path, activate: false, viewport: item);

        if (activePath != null && _sessions.TryGetValue(activePath, out var session))
        {
            SwitchTo(session);
            _autosaveTimer?.Start();
            PersistSession(cleanExit: false);
            return;
        }

        if (_sessions.Count > 0)
        {
            SwitchTo(_sessions.Values.First());
            _autosaveTimer?.Start();
            PersistSession(cleanExit: false);
            return;
        }

        var defaultPath = IOPath.Combine(EnsureProjectsDirectory(), "未命名工程.db");
        try
        {
            var db = Database.Create(defaultPath);
            db.Dispose();
            OpenProject(defaultPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show("创建默认工程失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        _autosaveTimer?.Start();
        PersistSession(cleanExit: false);

        // TEMP-VERIFY-SEARCH
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchPanel.Visibility = Visibility.Visible;
            SearchInput.Text = "svg";
            RunSearch();
        }), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// 上次是崩掉 / 被强杀（session.json 里 cleanExit=false）时问一句要不要恢复；
    /// 正常退出则静默恢复上次开着的工程和视口。
    /// </summary>
    private bool ConfirmRestore(SessionState state, List<SessionProjectState> alive)
    {
        if (!state.WasUncleanExit) return true;

        var lastName = IOPath.GetFileName(state.Active ?? alive[^1].Path);
        var message = "上次 MultiCards 没有正常关闭（可能是崩溃，或者进程被强制结束）。\n\n" +
                      $"上次打开着 {alive.Count} 个工程，最后停在「{lastName}」。\n" +
                      $"记录的会话时间：{state.SavedAt}\n\n" +
                      "要恢复这些工程和各自的视口吗？\n（选「否」则从空白/默认工程开始，工程文件本身没有被改动）";

        var answer = MessageBox.Show(this, message, "崩溃恢复",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        return answer == MessageBoxResult.Yes;
    }

    private static string? TryReadLastProject()
    {
        try
        {
            if (!File.Exists(LastProjectFile)) return null;
            var path = ToAbsolutePath(File.ReadAllText(LastProjectFile));
            return !string.IsNullOrEmpty(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> TryReadOpenProjects()
    {
        try
        {
            if (!File.Exists(OpenProjectsFile)) return Array.Empty<string>();
            return File.ReadAllLines(OpenProjectsFile)
                .Select(ToAbsolutePath)
                .Where(l => l.Length > 0)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// 写进列表文件的路径：工程在 data 目录内就存相对路径，这样整个程序目录拷到别处也能直接用；
    /// data 之外的工程存绝对路径。
    /// </summary>
    private static string ToStoredPath(string path)
    {
        try
        {
            var root = IOPath.GetFullPath(DataRoot).TrimEnd(IOPath.DirectorySeparatorChar) + IOPath.DirectorySeparatorChar;
            var full = IOPath.GetFullPath(path);
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return full.Substring(root.Length);
        }
        catch
        {
            // 出问题就按绝对路径存
        }
        return path;
    }

    /// <summary>读列表文件里的路径：相对路径按 data 目录还原，绝对路径原样返回。</summary>
    private static string ToAbsolutePath(string stored)
    {
        var text = (stored ?? string.Empty).Trim();
        if (text.Length == 0) return text;
        try
        {
            return IOPath.IsPathRooted(text) ? text : IOPath.GetFullPath(IOPath.Combine(DataRoot, text));
        }
        catch
        {
            return text;
        }
    }

    private static void WriteLastProject(string path)
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(LastProjectFile, ToStoredPath(path));
        }
        catch
        {
            // 忽略
        }
    }

    private void WriteOpenProjects()
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllLines(OpenProjectsFile, _sessions.Keys.Select(ToStoredPath));
        }
        catch
        {
            // 忽略
        }

        // txt 只是给老版本和手工排查看的，真正的会话状态在 session.json
        PersistSession(cleanExit: false);
    }

    /// <summary>
    /// 把「打开了哪些工程、各自停在哪、谁在前台、是否正常退出」写进 session.json。
    /// 前台的视口取内存里的实时值，后台工程取切换时暂存的值。
    /// </summary>
    private void PersistSession(bool cleanExit)
    {
        var state = new SessionState { CleanExit = cleanExit, Active = _activeSession?.Path };

        foreach (var session in _sessions.Values)
        {
            var isActive = ReferenceEquals(session, _activeSession);
            state.Projects.Add(new SessionProjectState
            {
                Path = session.Path,
                Zoom = isActive ? _zoom : session.Zoom,
                OffsetX = isActive ? WorldTranslate.X : session.OffsetX,
                OffsetY = isActive ? WorldTranslate.Y : session.OffsetY
            });
        }

        SessionState.Save(state);
    }

    /// <summary>自动保存节拍：落库 + 记录视口，全程静默，失败只写日志。</summary>
    private void Autosave_Tick(object? sender, EventArgs e)
    {
        if (!HasProject) return;

        try
        {
            SaveActiveProject();
            PersistSession(cleanExit: false);
        }
        catch (Exception ex)
        {
            Log.Warn("自动保存失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 崩溃前的应急保存：能救多少救多少。写完 session.json 时 cleanExit 仍是 false，
    /// 所以下次启动会给出「恢复上次会话」的提示。
    /// </summary>
    public void EmergencySave()
    {
        try
        {
            if (_activeSession != null)
            {
                try { SaveActiveProject(); } catch { /* 应急路径忽略单个工程失败 */ }
            }

            foreach (var session in _sessions.Values)
            {
                if (ReferenceEquals(session, _activeSession) || !session.Loaded) continue;
                try { session.Db.SaveGraph(session.Views.Values.Select(v => v.Node).ToList(), session.Links); }
                catch { /* 同上 */ }
            }

            PersistSession(cleanExit: false);
            Log.Write("崩溃前应急保存完成");
        }
        catch (Exception ex)
        {
            Log.Error("崩溃前应急保存失败", ex);
        }
    }

    /// <summary>打开工程：已经在列表里就直接切过去，否则新建一个会话。</summary>
    private void OpenProject(string path, bool activate = true, SessionProjectState? viewport = null)
    {
        path = IOPath.GetFullPath(path);
        if (_sessions.TryGetValue(path, out var existing))
        {
            if (activate) SwitchTo(existing);
            return;
        }

        Database db;
        try
        {
            db = Database.Open(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开工程失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var session = new ProjectSession { Path = path, Db = db };

        // 恢复上次看到的位置（缩放下拉框允许到 250%，这里同样放宽到 2.5）
        if (viewport != null)
        {
            session.Zoom = Math.Clamp(viewport.Zoom, 0.2, 2.5);
            session.OffsetX = viewport.OffsetX;
            session.OffsetY = viewport.OffsetY;
        }

        _sessions[path] = session;
        RefreshProjectList();

        // 每天第一份库快照：真被写坏了还有前几天的版本可退
        ProjectBackup.TryDailySnapshot(db);

        if (activate) SwitchTo(session, force: true);
        WriteOpenProjects();
    }

    /// <summary>把当前工程的编辑结果落库，并把 NodeView 从可视树摘下来暂存。</summary>
    private void StashActiveSession()
    {
        var session = _activeSession;
        if (session == null) return;

        SaveActiveProject();

        foreach (var view in _nodeViews.Values) view.Deactivate();
        foreach (var view in _nodeViews.Values) NodeLayer.Children.Remove(view);

        session.Views.Clear();
        foreach (var kv in _nodeViews) session.Views[kv.Key] = kv.Value;
        session.Links.Clear();
        session.Links.AddRange(_links);
        session.Zoom = _zoom;
        session.OffsetX = WorldTranslate.X;
        session.OffsetY = WorldTranslate.Y;
        session.Loaded = true;

        _nodeViews.Clear();
        _links.Clear();
        _linkVisuals.Clear();
        LinkCanvas.Children.Clear();
        GhostCanvas.Children.Clear();
        _pendingGeometry.Clear();
        _selectedNode = null;
        _selectedLinkId = null;
        _isLinkDrag = false;
        _dragNode = null;
        _isPanning = false;

        WebViews.ReleaseAll();
        _db = null;
        _activeSession = null;
    }

    private void ActivateSession(ProjectSession session)
    {
        _activeSession = session;
        _db = session.Db;
        Title = $"MultiCards — {IOPath.GetFileName(session.Path)}  ({session.Path})";

        ApplySkin(ThemeManager.Find(_db.LoadSkin()) ?? ThemeManager.Default, persist: false);
        ApplyProjectBackground();

        if (!session.Loaded)
        {
            foreach (var node in _db.LoadNodes())
            {
                node.ProjectId = _db.ProjectId;
                AttachNode(node);
            }
            _links.AddRange(_db.LoadLinks());
            session.Loaded = true;
        }
        else
        {
            foreach (var kv in session.Views)
            {
                _nodeViews[kv.Key] = kv.Value;
                NodeLayer.Children.Add(kv.Value);
            }
            _links.AddRange(session.Links);
        }

        _zoom = session.Zoom;
        WorldTranslate.X = session.OffsetX;
        WorldTranslate.Y = session.OffsetY;

        RebuildLinks();
        RefreshChildVisibility();
        ApplyTransform();
        WriteLastProject(session.Path);
        SetStatus($"已打开：{IOPath.GetFileName(session.Path)}  节点 {_nodeViews.Count}  连线 {_links.Count}");

        Dispatcher.BeginInvoke(new Action(UpdateViewportStates), DispatcherPriority.Loaded);
    }

    private void SwitchTo(ProjectSession session, bool force = false)
    {
        if (_activeSession == session && !force) return;

        StashActiveSession();
        ActivateSession(session);
        RefreshProjectList();
        WriteOpenProjects();
    }

    /// <summary>关闭一个工程（含当前正在显示的那个）。</summary>
    private void CloseSession(ProjectSession session)
    {
        if (ReferenceEquals(session, _activeSession)) StashActiveSession();

        _sessions.Remove(session.Path);
        try { session.Db.Dispose(); } catch (Exception ex) { Log.Error("[close] Dispose 失败", ex); }
        session.Views.Clear();

        RefreshProjectList();
        WriteOpenProjects();

        if (_activeSession == null && _sessions.Count > 0)
        {
            SwitchTo(_sessions.Values.First(), force: true);
        }
        else if (_sessions.Count == 0)
        {
            // 最后一个工程也允许关：回到空工作区，而不是弹个"不许关"让人摸不着头脑
            ResetEmptyWorkspace();
        }
        else
        {
            SetStatus($"已关闭：{IOPath.GetFileName(session.Path)}");
        }
    }

    /// <summary>一个工程都不剩时的空状态：清掉标题和视口，只留一句提示。</summary>
    private void ResetEmptyWorkspace()
    {
        Title = "MultiCards";
        _zoom = 1;
        WorldTranslate.X = 60;
        WorldTranslate.Y = 60;
        ApplyTransform();
        SetStatus("已关闭最后一个工程：点「新建」或「打开」继续");
    }

    private void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switchingProject) return;
        if (ProjectList.SelectedItem is not ProjectListItem item) return;
        if (_sessions.TryGetValue(item.FullPath, out var session)) SwitchTo(session);
    }

    private void ProjectItemClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProjectListItem item }) return;
        if (_sessions.TryGetValue(item.FullPath, out var session)) CloseSession(session);
        e.Handled = true;
    }

    /// <summary>
    /// 关闭按钮必须在这一步就办完：如果等 Click（鼠标抬起）才处理，
    /// 按下时 ListBoxItem 会先把这一下当成"选中"→ SwitchTo → RefreshProjectList 重建 ItemsSource，
    /// 按钮在抬起前就被从可视树上摘掉，Click 永远不会来，表现就是"这个工程关不掉"。
    /// </summary>
    private void ProjectItemClose_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is not FrameworkElement { Tag: ProjectListItem item }) return;
        e.Handled = true;
        if (_sessions.TryGetValue(item.FullPath, out var session)) CloseSession(session);
    }

    private void RefreshProjectList()
    {
        _switchingProject = true;
        try
        {
            var items = _sessions.Values
                .Select(s => new ProjectListItem
                {
                    Name = IOPath.GetFileNameWithoutExtension(s.Path),
                    Folder = IOPath.GetDirectoryName(s.Path) ?? "",
                    FullPath = s.Path
                })
                .ToList();

            ProjectList.ItemsSource = items;
            ProjectList.SelectedItem = items.FirstOrDefault(i =>
                _activeSession != null && string.Equals(i.FullPath, _activeSession.Path, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _switchingProject = false;
        }
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "新建工程",
            Filter = "MultiCards 工程 (*.db)|*.db|所有文件 (*.*)|*.*",
            FileName = "新建工程.db",
            InitialDirectory = EnsureProjectsDirectory()
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var db = Database.Create(dialog.FileName);
            db.Dispose();
            OpenProject(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show("新建工程失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开工程",
            Filter = "MultiCards 工程 (*.db;*.mcards)|*.db;*.mcards|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;

        foreach (var path in dialog.FileNames) OpenProject(path, activate: false);
        if (_sessions.TryGetValue(IOPath.GetFullPath(dialog.FileNames[0]), out var session)) SwitchTo(session);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveAll();

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (!HasProject) return;

        var dialog = new SaveFileDialog
        {
            Title = "工程另存为",
            Filter = "MultiCards 工程 (*.db)|*.db|所有文件 (*.*)|*.*",
            FileName = IOPath.GetFileName(_db!.FilePath)
        };
        if (dialog.ShowDialog(this) != true) return;

        var target = IOPath.GetFullPath(dialog.FileName);
        if (string.Equals(target, IOPath.GetFullPath(_db.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            SaveAll();
            return;
        }

        try
        {
            SaveActiveProject();
            _db.BackupTo(target);
        }
        catch (Exception ex)
        {
            MessageBox.Show("另存失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // 另存出来的是一份新工程：关掉旧会话，把新文件作为独立会话打开
        var old = _activeSession;
        if (old != null) CloseSession(old);
        OpenProject(target);
    }

    /// <summary>把当前画布导出成 PNG 或 PDF：只导出可见节点，以及两端都可见的连线。</summary>
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!HasProject) return;

        var visible = _nodeViews.Values
            .Where(v => v.Visibility == Visibility.Visible)
            .Select(v => v.Node)
            .ToList();

        if (visible.Count == 0)
        {
            SetStatus("画布上没有可见节点（卡片都被收起了），展开后再导出");
            return;
        }

        var options = new ExportWindow { Owner = this };
        if (options.ShowDialog() != true) return;

        var ids = new HashSet<string>(visible.Select(n => n.Id), StringComparer.Ordinal);
        var links = _links
            .Where(l => ids.Contains(l.SourceNodeId) && ids.Contains(l.TargetNodeId))
            .ToList();

        var baseName = IOPath.GetFileNameWithoutExtension(_db!.FilePath);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "画布";

        var dialog = new SaveFileDialog
        {
            Title = "导出画布",
            FileName = baseName + (options.AsPdf ? ".pdf" : ".png"),
            DefaultExt = options.AsPdf ? ".pdf" : ".png",
            Filter = options.AsPdf
                ? "PDF 文档 (*.pdf)|*.pdf|所有文件 (*.*)|*.*"
                : "PNG 图片 (*.png)|*.png|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var canvasBackground = _db.LoadProjectAsset(CanvasBgKind) is { } asset ? asset.Data : null;

            var scene = new ExportScene
            {
                Nodes = visible,
                Links = links,
                Skin = ThemeManager.Current,
                CanvasBackground = canvasBackground,
                LoadAttachment = (nodeId, attachmentId) => _db?.LoadAttachmentData(attachmentId, nodeId)?.Data,
                IncludeGrid = options.IncludeGrid
            };

            if (options.AsPdf) CanvasExporter.ExportPdf(dialog.FileName, scene);
            else CanvasExporter.ExportPng(dialog.FileName, scene);

            SetStatus($"已导出：{IOPath.GetFileName(dialog.FileName)}");
            Log.Write($"画布已导出：{dialog.FileName}（节点 {visible.Count}，连线 {links.Count}）");
        }
        catch (Exception ex)
        {
            Log.Error("导出画布失败", ex);
            MessageBox.Show(this, "导出失败：" + ex.Message, "导出", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>把当前工程写库（节点 + 连线），不动其它会话。</summary>
    private void SaveActiveProject()
    {
        if (_db == null) return;

        foreach (var view in _nodeViews.Values) view.FlushPending();
        _geometryDebouncer.Cancel();
        _pendingGeometry.Clear();

        _db.SaveGraph(_nodeViews.Values.Select(v => v.Node).ToList(), _links);
    }

    private void SaveAll()
    {
        if (!HasProject) return;

        try
        {
            SaveActiveProject();
            SetStatus("已保存：" + IOPath.GetFileName(_db!.FilePath));
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _autosaveTimer?.Stop();

        // 每个打开的工程都要落库，不只当前这个
        foreach (var session in _sessions.Values.ToList())
        {
            if (ReferenceEquals(session, _activeSession))
            {
                try { SaveActiveProject(); } catch { /* 关闭时忽略 */ }
                continue;
            }

            // 只写真正加载过（在画布上出现过）的工程；没加载过的 Views 是空的，写下去会把库清空
            if (!session.Loaded) continue;

            try { session.Db.SaveGraph(session.Views.Values.Select(v => v.Node).ToList(), session.Links); }
            catch { /* 关闭时忽略 */ }
        }

        try { PersistSession(cleanExit: true); } catch { /* 关闭时忽略 */ }

        WebViews.Dispose();
        foreach (var session in _sessions.Values)
        {
            try { session.Db.Dispose(); } catch { /* 忽略 */ }
        }
        _sessions.Clear();
        _db = null;
        _activeSession = null;
    }

    #endregion

    #region 节点创建与持久化回调

    private void AddWebNode_Click(object sender, RoutedEventArgs e) => CreateNode(NodeKind.Web);
    private void AddTextNode_Click(object sender, RoutedEventArgs e) => CreateNode(NodeKind.Text);
    private void AddMarkdownNode_Click(object sender, RoutedEventArgs e) => CreateNode(NodeKind.Markdown);

    private void CreateNode(NodeKind kind, Point? position = null)
    {
        if (!HasProject) return;

        var width = kind == NodeKind.Web ? 440 : 360;
        var height = kind == NodeKind.Web ? 330 : 300;

        var pos = position ?? NextNodePosition(width, height);
        var index = _nodeViews.Count + 1;

        var node = new GraphNode
        {
            Id = Guid.NewGuid().ToString("N"),
            ProjectId = _db!.ProjectId,
            X = pos.X,
            Y = pos.Y,
            Width = width,
            Height = height,
            Title = kind switch
            {
                NodeKind.Web => $"Web 节点 {index}",
                NodeKind.Markdown => $"Markdown 节点 {index}",
                _ => $"文本节点 {index}"
            },
            NodeKind = kind,
            Url = kind == NodeKind.Web ? "https://example.com" : null,
            Content = kind switch
            {
                NodeKind.Markdown => "# 新节点\n\n在这里写 **Markdown**，右侧实时预览。\n\n- 支持表格、代码块\n- 内容修改后 500ms 防抖写入数据库\n",
                NodeKind.Text => "",
                _ => null
            },
            IsCollapsed = false
        };

        _db.UpsertNode(node);
        var view = AttachNode(node);
        SelectNode(view);
        RefreshChildVisibility();
        SetStatus($"新建 {node.Title}");
    }

    private Point NextNodePosition(double width, double height)
    {
        var center = new Point(
            (Viewport.ActualWidth / 2 - WorldTranslate.X) / _zoom,
            (Viewport.ActualHeight / 2 - WorldTranslate.Y) / _zoom);
        var offset = (_nodeViews.Count % 8) * 32;
        return new Point(center.X - width / 2 + offset, center.Y - height / 2 + offset);
    }

    private NodeView AttachNode(GraphNode node)
    {
        var runtime = new GraphNodeRuntime
        {
            Node = node,
            CurrentWebAddress = node.Url ?? ""
        };
        runtime.Attachments = _db!.LoadAttachmentMeta(node.Id);

        var view = new NodeView(runtime, this);
        runtime.View = view;

        Canvas.SetLeft(view, node.X);
        Canvas.SetTop(view, node.Y);
        view.ApplyLayoutFromNode();
        NodeLayer.Children.Add(view);

        _nodeViews[node.Id] = view;
        return view;
    }

    public void SaveNodeContent(NodeView view)
    {
        if (!HasProject) return;
        _db!.UpdateNodeContent(view.Node.Id, view.Node.Content);
    }

    public void SaveNodeTitle(NodeView view)
    {
        if (!HasProject) return;
        _db!.UpdateNodeTitle(view.Node.Id, view.Node.Title);
    }

    public void SaveNodeUrl(NodeView view)
    {
        if (!HasProject) return;
        _db!.UpdateNodeUrl(view.Node.Id, view.Node.Url);
    }

    public void SaveNodeCollapsed(NodeView view)
    {
        if (!HasProject) return;
        _db!.UpdateNodeCollapsed(view.Node.Id, view.Node.IsCollapsed);
        SaveNodeGeometryNow(view);
    }

    /// <summary>节点字体 / 字色 / 背景图变化时写库。</summary>
    public void SaveNodeStyle(NodeView view)
    {
        if (!HasProject) return;
        try
        {
            _db!.UpdateNodeStyle(view.Node);
        }
        catch (Exception ex)
        {
            Log.Error("保存节点样式失败", ex);
        }
    }

    #region 子卡片收起 / 展开

    /// <summary>该节点直接下游（连线箭头发出去的方向）的节点数量。</summary>
    public int ChildCount(string nodeId)
        => _links.Count(l => string.Equals(l.SourceNodeId, nodeId, StringComparison.Ordinal));

    public void ToggleChildren(NodeView view)
    {
        view.Node.IsChildrenCollapsed = !view.Node.IsChildrenCollapsed;
        if (HasProject)
        {
            try
            {
                _db!.UpdateNodeChildrenCollapsed(view.Node.Id, view.Node.IsChildrenCollapsed);
            }
            catch (Exception ex)
            {
                Log.Error("保存子卡片收起状态失败", ex);
            }
        }

        RefreshChildVisibility();
        SetStatus(view.Node.IsChildrenCollapsed
            ? $"已收起「{view.Node.Title}」的 {ChildCount(view.Node.Id)} 个子卡片"
            : $"已展开「{view.Node.Title}」的子卡片");
    }

    /// <summary>
    /// 重新计算每个节点该不该显示：被任一收起节点的下游链路覆盖就隐藏，
    /// 连线两端有一端隐藏也一起隐藏。删除节点/连线、新建节点后都要重新算。
    /// </summary>
    public void RefreshChildVisibility()
    {
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in _nodeViews.Values)
            if (view.Node.IsChildrenCollapsed) owners.Add(view.Node.Id);

        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        foreach (var owner in owners)
        {
            var queue = new Queue<string>();
            queue.Enqueue(owner);
            visited.Add(owner);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var link in _links)
                {
                    if (!string.Equals(link.SourceNodeId, current, StringComparison.Ordinal)) continue;

                    var target = link.TargetNodeId;
                    if (!visited.Add(target)) continue;

                    hidden.Add(target);
                    queue.Enqueue(target);
                }
            }
        }

        // 环状连线里自己也可能被算作下游，收起按钮的主人本身始终显示
        foreach (var owner in owners) hidden.Remove(owner);

        foreach (var view in _nodeViews.Values)
            view.SetHidden(hidden.Contains(view.Node.Id));

        foreach (var link in _links)
        {
            if (!_linkVisuals.TryGetValue(link.Id, out var visual)) continue;
            var visible = !hidden.Contains(link.SourceNodeId) && !hidden.Contains(link.TargetNodeId);
            var v = visible ? Visibility.Visible : Visibility.Collapsed;
            visual.Hit.Visibility = v;
            visual.Line.Visibility = v;
            visual.Arrow.Visibility = v;
        }

        foreach (var view in _nodeViews.Values)
            if (!hidden.Contains(view.Node.Id)) view.RefreshChildToggle();

        if (_selectedNode != null && hidden.Contains(_selectedNode.Node.Id)) SelectNode(null);
        if (_selectedLinkId != null && _linkVisuals.TryGetValue(_selectedLinkId, out var sel) &&
            sel.Hit.Visibility != Visibility.Visible)
            SelectLink(null);

        UpdateViewportStates();
    }

    #endregion

    public void SetStatusFor(string message) => SetStatus(message);

    public void SaveNodeGeometry(NodeView view)
    {
        if (!HasProject) return;
        _pendingGeometry.Add(view.Node);
        _geometryDebouncer.Trigger();
    }

    public void SaveNodeGeometryNow(NodeView view)
    {
        if (!HasProject) return;
        _pendingGeometry.Remove(view.Node);
        try
        {
            _db!.UpdateNodeGeometry(view.Node);
        }
        catch
        {
            // 忽略单次写入异常
        }
    }

    private void FlushGeometry()
    {
        if (!HasProject) return;
        foreach (var node in _pendingGeometry)
        {
            try { _db!.UpdateNodeGeometry(node); } catch { /* 忽略 */ }
        }
        _pendingGeometry.Clear();
    }

    #endregion

    #region 皮肤

    /// <summary>按 ThemeManager 当前列表重建下拉框（重载配置文件后也要走一遍）。</summary>
    private void ReloadSkinCombo()
    {
        _suppressSkinEvent = true;
        try
        {
            var current = ThemeManager.Current;
            SkinCombo.Items.Clear();
            foreach (var skin in ThemeManager.All) SkinCombo.Items.Add(skin);
            SkinCombo.SelectedItem = current;
        }
        finally
        {
            _suppressSkinEvent = false;
        }
    }

    private void SkinXml_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(SkinConfig.FilePath)) SkinConfig.Save(ThemeManager.All);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SkinConfig.FilePath)
            {
                UseShellExecute = true
            });
            SetStatus("已打开 skin.xml，改完点「重载」");
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开皮肤配置失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        new AboutWindow { Owner = this }.ShowDialog();
    }

    private void ReloadSkins_Click(object sender, RoutedEventArgs e)
    {
        var activeId = _activeSession?.Db.LoadSkin();
        ThemeManager.Reload();
        ReloadSkinCombo();

        var skin = ThemeManager.Find(activeId) ?? ThemeManager.Default;
        ApplySkin(skin, persist: false);
        SetStatus($"已重新加载皮肤配置：{skin.Name}（共 {ThemeManager.All.Count} 套）");
    }

    private void SkinCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSkinEvent) return;
        if (SkinCombo.SelectedItem is not Skin skin) return;

        ApplySkin(skin, persist: true);
        SetStatus($"皮肤：{skin.Name} — {skin.Description}");
    }

    private void ApplySkin(Skin skin, bool persist)
    {
        _suppressSkinEvent = true;
        try
        {
            ThemeManager.Apply(skin);
            SkinCombo.SelectedItem = skin;
        }
        finally
        {
            _suppressSkinEvent = false;
        }

        foreach (var view in _nodeViews.Values) view.RefreshSkin();
        UpdateLinkStyles();

        if (persist && HasProject)
        {
            try { _db!.SaveSkin(skin.Id); }
            catch (Exception ex) { Log.Error("保存皮肤失败", ex); }
        }
    }

    #endregion

    #region 工程画布背景

    private const string CanvasBgKind = "canvas-bg";

    private void CanvasBackground_Click(object sender, RoutedEventArgs e) => ChooseCanvasBackground();

    /// <summary>选图 → 存进 db 的 project_asset → 立刻套到视口。</summary>
    private void ChooseCanvasBackground()
    {
        if (_db == null)
        {
            SetStatus("先打开一个工程再设置画布背景");
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "选择画布背景图",
            Filter = "图片（PNG / JPG / GIF / WebP / BMP / SVG）|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.svg|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var info = new FileInfo(dlg.FileName);
            if (info.Length > 20L * 1024 * 1024)
            {
                MessageBox.Show("背景图不要超过 20MB。", "MultiCards", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var bytes = File.ReadAllBytes(dlg.FileName);
            var bitmap = NodeImages.Load(bytes, info.Name);
            if (bitmap == null)
            {
                MessageBox.Show("这张图读不出来，换一张试试。", "MultiCards", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _db.SaveProjectAsset(CanvasBgKind, info.Name, MimeTypes.FromFileName(info.Name), bytes);
            ApplyProjectBackground();
            SetStatus("画布背景：" + info.Name + "（已存进工程库）");
        }
        catch (Exception ex)
        {
            MessageBox.Show("设置画布背景失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ClearCanvasBackground()
    {
        if (_db == null) return;
        try
        {
            _db.DeleteProjectAsset(CanvasBgKind);
            ApplyProjectBackground();
            SetStatus("已清除画布背景");
        }
        catch (Exception ex)
        {
            MessageBox.Show("清除画布背景失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>按当前工程的 db 状态决定视口里那层背景图显不显示。</summary>
    private void ApplyProjectBackground()
    {
        if (_db == null)
        {
            CanvasBgImage.Source = null;
            CanvasBgImage.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            var asset = _db.LoadProjectAsset(CanvasBgKind);
            if (asset == null || asset.Value.Data.Length == 0)
            {
                CanvasBgImage.Source = null;
                CanvasBgImage.Visibility = Visibility.Collapsed;
                return;
            }

            var bitmap = NodeImages.Load(asset.Value.Data, asset.Value.Mime ?? asset.Value.Name);
            CanvasBgImage.Source = bitmap;
            CanvasBgImage.Visibility = bitmap == null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Error("加载画布背景失败", ex);
            CanvasBgImage.Visibility = Visibility.Collapsed;
        }
    }

    #endregion

    #region 节点交互（拖动 / 连线 / 选中 / 删除）

    public void SelectNode(NodeView? view)
    {
        _selectedNode = view;
        if (view != null) _selectedLinkId = null;

        foreach (var nodeView in _nodeViews.Values) nodeView.SetSelected(ReferenceEquals(nodeView, view));
        UpdateLinkStyles();

        if (view != null)
        {
            Panel.SetZIndex(view, NodeLayer.Children.Count + 1);
            view.Focus();
        }
    }

    public void BeginNodeDrag(NodeView view, MouseButtonEventArgs e)
    {
        SelectNode(view);
        _dragNode = view;
        _dragStartWorld = e.GetPosition(WorldCanvas);
        _dragStartNodePos = new Point(view.Node.X, view.Node.Y);
        view.SetWebContentVisible(false);
        WorldCanvas.CaptureMouse();
    }

    public void BeginLinkDrag(NodeView view, string side, MouseButtonEventArgs e)
    {
        _isLinkDrag = true;
        _linkSourceNode = view;
        _linkSourceAnchor = side;

        _ghostPath = new Path
        {
            Stroke = ThemeManager.Current.Accent,
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            IsHitTestVisible = false
        };
        GhostCanvas.Children.Add(_ghostPath);
        UpdateGhostPath(e.GetPosition(WorldCanvas));

        WorldCanvas.CaptureMouse();
    }

    private void UpdateGhostPath(Point current)
    {
        if (_ghostPath == null || _linkSourceNode == null) return;

        var start = AnchorPoint(_linkSourceNode.Node, _linkSourceAnchor);
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new LineSegment(current, true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        _ghostPath.Data = geometry;
    }

    private void CancelLinkDrag()
    {
        if (!_isLinkDrag) return;
        _isLinkDrag = false;
        _linkSourceNode = null;
        if (_ghostPath != null)
        {
            GhostCanvas.Children.Remove(_ghostPath);
            _ghostPath = null;
        }
        if (Mouse.Captured == WorldCanvas) WorldCanvas.ReleaseMouseCapture();
    }

    private (NodeView Node, string Side)? FindAnchorAt(Point world, double tolerance)
    {
        (NodeView, string)? best = null;
        var bestDistance = tolerance;

        foreach (var view in _nodeViews.Values)
        {
            if (view.Node.IsCollapsed) continue;
            foreach (var side in AnchorSides)
            {
                var point = AnchorPoint(view.Node, side);
                var distance = (point - world).Length;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = (view, side);
                }
            }
        }
        return best;
    }

    private void CompleteLinkDrag(MouseButtonEventArgs e)
    {
        var world = e.GetPosition(WorldCanvas);
        var target = FindAnchorAt(world, 26);
        var source = _linkSourceNode;
        var sourceAnchor = _linkSourceAnchor;

        CancelLinkDrag();
        if (source == null || target == null) return;
        if (ReferenceEquals(target.Value.Node, source)) return;

        CreateLink(source, sourceAnchor, target.Value.Node, target.Value.Side);
    }

    private void CreateLink(NodeView source, string sourceAnchor, NodeView target, string targetAnchor)
    {
        if (!HasProject) return;

        var link = new GraphLink
        {
            Id = Guid.NewGuid().ToString("N"),
            ProjectId = _db!.ProjectId,
            SourceNodeId = source.Node.Id,
            SourceAnchor = sourceAnchor,
            TargetNodeId = target.Node.Id,
            TargetAnchor = targetAnchor
        };

        _links.Add(link);
        try
        {
            _db.UpsertLink(link);
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存连线失败：" + ex.Message, "MultiCards", MessageBoxButton.OK, MessageBoxImage.Warning);
            _links.Remove(link);
            return;
        }

        AddLinkVisual(link);
        UpdateLinkGeometry(link);
        RefreshChildVisibility();
        SetStatus($"已创建连线：{source.Node.Title} → {target.Node.Title}");
    }

    public void DeleteNodeRequest(NodeView view)
    {
        if (!HasProject) return;

        var name = string.IsNullOrWhiteSpace(view.Node.Title) ? "该节点" : $"节点“{view.Node.Title}”";
        if (MessageBox.Show($"确定删除{name}？节点上的附件会一并删除。", "删除节点",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        view.Deactivate();
        _db!.DeleteNode(view.Node.Id);

        _nodeViews.Remove(view.Node.Id);
        NodeLayer.Children.Remove(view);
        _links.RemoveAll(l =>
            string.Equals(l.SourceNodeId, view.Node.Id, StringComparison.Ordinal) ||
            string.Equals(l.TargetNodeId, view.Node.Id, StringComparison.Ordinal));

        if (ReferenceEquals(_selectedNode, view)) _selectedNode = null;
        RebuildLinks();
        RefreshChildVisibility();
        SetStatus("已删除节点");
    }

    public void ResizeNode(NodeView view, double width, double height)
    {
        view.Node.Width = width;
        view.Node.Height = height;
        view.Width = width;
        view.Height = height;
        UpdateLinkGeometry();
        SaveNodeGeometry(view);
    }

    /// <summary>带位移的缩放：拖左边/上边时，位置也要跟着动，否则看起来像在"推"卡片。</summary>
    public void ResizeNode(NodeView view, double x, double y, double width, double height)
    {
        view.Node.X = x;
        view.Node.Y = y;
        Canvas.SetLeft(view, x);
        Canvas.SetTop(view, y);
        ResizeNode(view, width, height);
    }

    public void OnNodeLayoutChanged(NodeView view)
    {
        if (!view.Node.IsCollapsed) view.Width = Math.Max(200, view.Node.Width);
        UpdateLinkGeometry();
        _viewportDebouncer.Trigger();
    }

    #endregion

    #region 附件

    public void AddAttachments(NodeView view)
    {
        if (!HasProject) return;

        var dialog = new OpenFileDialog
        {
            Title = "选择要挂到节点上的附件",
            Multiselect = true,
            Filter = "所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        var added = 0;
        foreach (var path in dialog.FileNames)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 50L * 1024 * 1024)
                {
                    MessageBox.Show($"“{info.Name}”超过 50MB 上限，已跳过。", "附件", MessageBoxButton.OK, MessageBoxImage.Warning);
                    continue;
                }

                var data = File.ReadAllBytes(path);
                var attachment = new NodeAttachment
                {
                    Id = Guid.NewGuid().ToString("N"),
                    NodeId = view.Node.Id,
                    Name = info.Name,
                    MimeType = MimeTypes.FromFileName(info.Name),
                    Size = data.Length,
                    Data = data
                };

                _db!.InsertAttachment(attachment);
                view.Runtime.Attachments.Add(new NodeAttachment
                {
                    Id = attachment.Id,
                    NodeId = attachment.NodeId,
                    Name = attachment.Name,
                    MimeType = attachment.MimeType,
                    Size = attachment.Size,
                    Data = null
                });
                added++;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"添加附件“{IOPath.GetFileName(path)}”失败：{ex.Message}", "附件",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        if (added > 0)
        {
            view.NotifyAttachmentsChanged();
            SetStatus($"已添加 {added} 个附件");
        }
    }

    #endregion

    #region WebView 回调

    private void OnWebAddressChanged(string key, string url)
    {
        var view = _nodeViews.Values.FirstOrDefault(v =>
            string.Equals(v.WebKey, key, StringComparison.Ordinal) ||
            string.Equals(v.MarkdownKey, key, StringComparison.Ordinal));
        if (view == null) return;
        if (!string.Equals(view.WebKey, key, StringComparison.Ordinal)) return; // markdown 预览的地址变化忽略
        view.ApplyWebAddress(url);
    }

    private void OnWebViewFailed(string key, string message)
    {
        Log.Error($"WebView 失败 [{key}]：{message}");
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnWebViewFailed(key, message)));
            return;
        }
        SetStatus("WebView2 失败：" + message);
    }

    private void OnWebViewEvicted(string key)
    {
        foreach (var view in _nodeViews.Values) view.OnWebViewEvicted(key);
    }

    #endregion

    #region 画布：平移 / 缩放 / 命中

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点搜索浮层（含结果列表）时不要顺手开始平移、也不该取消选中
        if (IsInside(e.OriginalSource as DependencyObject, SearchPanel)) return;

        Viewport.Focus();

        if (e.OriginalSource is DependencyObject source && FindAncestor<NodeView>(source) != null) return;

        SelectNode(null);
        _selectedLinkId = null;
        UpdateLinkStyles();

        _isPanning = true;
        _panStartScreen = e.GetPosition(Viewport);
        _panStartOffset = new Point(WorldTranslate.X, WorldTranslate.Y);
        SetWebContentVisible(false);
        Viewport.CaptureMouse();
        Viewport.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewportDebouncer.Trigger();
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragNode != null)
        {
            var world = e.GetPosition(WorldCanvas);
            // 不夹在 0 以上：点过「适应视图」后可视区左上角对应世界坐标可能是负数，
            // 夹住会让卡片卡在世界原点那条线上，拖不到屏幕左上角。
            var x = _dragStartNodePos.X + (world.X - _dragStartWorld.X);
            var y = _dragStartNodePos.Y + (world.Y - _dragStartWorld.Y);
            _dragNode.Node.X = x;
            _dragNode.Node.Y = y;
            Canvas.SetLeft(_dragNode, x);
            Canvas.SetTop(_dragNode, y);
            UpdateLinkGeometry();
            return;
        }

        if (_isLinkDrag)
        {
            UpdateGhostPath(e.GetPosition(WorldCanvas));
            return;
        }

        if (_isPanning)
        {
            var current = e.GetPosition(Viewport);
            WorldTranslate.X = _panStartOffset.X + (current.X - _panStartScreen.X);
            WorldTranslate.Y = _panStartOffset.Y + (current.Y - _panStartScreen.Y);
            ApplyTransform();
        }
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragNode != null)
        {
            var view = _dragNode;
            _dragNode = null;
            if (Mouse.Captured == WorldCanvas) WorldCanvas.ReleaseMouseCapture();
            view.SetWebContentVisible(true);
            SaveNodeGeometry(view);
            _viewportDebouncer.Trigger();
            return;
        }

        if (_isLinkDrag)
        {
            CompleteLinkDrag(e);
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            if (Mouse.Captured == Viewport) Viewport.ReleaseMouseCapture();
            Viewport.Cursor = Cursors.Arrow;
            _viewportDebouncer.Trigger();
        }
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // 在搜索结果列表里滚轮只滚列表，不要顺手把画布缩放掉
        if (IsInside(e.OriginalSource as DependencyObject, SearchPanel)) return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            var factor = e.Delta > 0 ? 1.12 : 1 / 1.12;
            ZoomAt(e.GetPosition(Viewport), factor);
        }
        else
        {
            WorldTranslate.Y += e.Delta * 0.6;
            ApplyTransform();
        }
        e.Handled = true;
    }

    /// <summary>
    /// 横向平移画布：正数让内容向右走（往左看），负数是反方向。
    /// 和鼠标拖动画布走同一条路径（改 WorldTranslate + ApplyTransform），
    /// 所以 WebView2 的收起/回挂逻辑、视口持久化都照旧生效。
    /// </summary>
    private void PanByHorizontally(double deltaX)
    {
        if (Math.Abs(deltaX) < 0.01) return;
        WorldTranslate.X += deltaX;
        ApplyTransform();
    }

    private void ZoomAt(Point viewportPoint, double factor)
    {
        var oldZoom = _zoom;
        var newZoom = Math.Clamp(oldZoom * factor, MinZoomPercent / 100.0, MaxZoomPercent / 100.0);
        if (Math.Abs(newZoom - oldZoom) < 0.0001) return;

        _zoom = newZoom;
        WorldTranslate.X = viewportPoint.X - (viewportPoint.X - WorldTranslate.X) * (newZoom / oldZoom);
        WorldTranslate.Y = viewportPoint.Y - (viewportPoint.Y - WorldTranslate.Y) * (newZoom / oldZoom);
        ApplyTransform();
    }

    private void ApplyTransform()
    {
        // 平移/缩放走的是 RenderTransform，WebView2 的 HWND 不吃这一套，
        // 不先收起来的话预览会留在旧位置；等视口稳定（_viewportDebouncer）再挂回去。
        SetWebContentVisible(false);

        WorldScale.ScaleX = _zoom;
        WorldScale.ScaleY = _zoom;
        ZoomText.Text = $"缩放 {_zoom * 100:0.#}%";
        SyncZoomCombo();
        _viewportDebouncer.Trigger();
    }

    private void SetWebContentVisible(bool visible)
    {
        foreach (var view in _nodeViews.Values) view.SetWebContentVisible(visible);
    }

    private void FitView_Click(object sender, RoutedEventArgs e)
    {
        if (_nodeViews.Count == 0)
        {
            _zoom = 1;
            WorldTranslate.X = 60;
            WorldTranslate.Y = 60;
            ApplyTransform();
            return;
        }

        // 被祖先收起的卡片不参与取景，否则一按适应视图就缩成一团
        var visible = _nodeViews.Values.Where(v => v.Visibility == Visibility.Visible).ToList();
        if (visible.Count == 0) visible = _nodeViews.Values.ToList();

        var minX = visible.Min(v => v.Node.X);
        var minY = visible.Min(v => v.Node.Y);
        var maxX = visible.Max(v => v.Node.X + v.Node.Width);
        var maxY = visible.Max(v => v.Node.Y + EffectiveHeight(v.Node));
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);

        var zoom = Math.Min((Viewport.ActualWidth - 100) / width, (Viewport.ActualHeight - 100) / height);
        _zoom = Math.Clamp(zoom, 0.2, 1.6);
        WorldTranslate.X = (Viewport.ActualWidth - width * _zoom) / 2 - minX * _zoom;
        WorldTranslate.Y = (Viewport.ActualHeight - height * _zoom) / 2 - minY * _zoom;
        ApplyTransform();
    }

    /// <summary>以视口中心为锚点设置缩放，并同步下拉框显示。</summary>
    private void SetZoomAtCenter(double zoom)
    {
        zoom = Math.Clamp(zoom, MinZoomPercent / 100.0, MaxZoomPercent / 100.0);
        if (Math.Abs(zoom - _zoom) < 0.0001)
        {
            SyncZoomCombo();
            return;
        }

        var center = new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);
        var world = new Point((center.X - WorldTranslate.X) / _zoom, (center.Y - WorldTranslate.Y) / _zoom);
        _zoom = zoom;
        WorldTranslate.X = center.X - world.X * _zoom;
        WorldTranslate.Y = center.Y - world.Y * _zoom;
        ApplyTransform();
    }

    /// <summary>缩放入口：文本框回车生效，Esc 放弃输入，右侧 ▾ 弹常用档位。</summary>
    private void ZoomInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyZoomInputText();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            WriteZoomText(_zoom);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void ZoomInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyZoomInputText();

    private void ZoomPresetButton_Click(object sender, RoutedEventArgs e)
    {
        BuildZoomPresetList();
        ZoomPresetPopup.IsOpen = !ZoomPresetPopup.IsOpen;
    }

    /// <summary>常用档位按钮，每次打开时按当前值高亮。</summary>
    private void BuildZoomPresetList()
    {
        ZoomPresetList.Children.Clear();
        var current = Math.Round(_zoom * 100, 1);

        foreach (var preset in ZoomPresets)
        {
            var active = Math.Abs(preset - current) < 0.05;
            var button = new Button
            {
                Content = $"{preset}%",
                Width = 92,
                Height = 22,
                Margin = new Thickness(0, 1, 0, 1),
                Padding = new Thickness(6, 0, 0, 0),
                FontSize = 12,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = active ? (Brush)FindResource("Theme.Accent") : (Brush)FindResource("Theme.EditorFg"),
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
            };
            button.Click += (_, _) =>
            {
                ZoomPresetPopup.IsOpen = false;
                SetZoomAtCenter(preset / 100.0);
            };
            ZoomPresetList.Children.Add(button);
        }
    }

    /// <summary>把输入框里的文字转成缩放比例；认不出就回填当前实际值。</summary>
    private void ApplyZoomInputText()
    {
        var raw = (ZoomInput.Text ?? "").Trim();
        if (raw.Length == 0) { WriteZoomText(_zoom); return; }

        if (!TryParsePercent(raw, out var percent))
        {
            WriteZoomText(_zoom);
            SetStatus("缩放比例要填数字，例如 135 或 135%");
            return;
        }

        // 与滚轮/方向键同一套上下限（20%–250%），超出就夹到边界
        var clamped = Math.Clamp(percent, MinZoomPercent, MaxZoomPercent);
        if (Math.Abs(clamped - percent) > 0.001)
            SetStatus($"缩放范围 {MinZoomPercent}%–{MaxZoomPercent}%，已按 {clamped:0.#}% 处理");

        SetZoomAtCenter(clamped / 100.0);
        WriteZoomText(_zoom);
    }

    private static bool TryParsePercent(string? text, out double percent)
    {
        percent = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var raw = text.Trim().TrimEnd('%').Trim();
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out percent) &&
            !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out percent))
            return false;
        return percent > 0 && !double.IsNaN(percent) && !double.IsInfinity(percent);
    }

    /// <summary>把当前缩放比例写进输入框（保留一位小数，133.5% 不会显示成 134%）。</summary>
    private void WriteZoomText(double zoom)
    {
        var percent = Math.Round(zoom * 100, 1);
        ZoomInput.Text = $"{percent:0.#}%";
    }

    /// <summary>缩放变化后同步输入框显示。</summary>
    private void SyncZoomCombo()
    {
        if (ZoomInput.IsKeyboardFocusWithin) return;   // 正在输入时别抢字
        WriteZoomText(_zoom);
    }
    private void Viewport_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<NodeView>(source) != null) return;
        e.Handled = true;

        var world = e.GetPosition(WorldCanvas);
        var menu = new ContextMenu();

        var web = new MenuItem { Header = "新建 Web 节点" };
        web.Click += (_, _) => CreateNode(NodeKind.Web, world);
        var text = new MenuItem { Header = "新建 文本 节点" };
        text.Click += (_, _) => CreateNode(NodeKind.Text, world);
        var markdown = new MenuItem { Header = "新建 Markdown 节点" };
        markdown.Click += (_, _) => CreateNode(NodeKind.Markdown, world);

        menu.Items.Add(web);
        menu.Items.Add(text);
        menu.Items.Add(markdown);
        menu.Items.Add(new Separator());
        var setBg = new MenuItem { Header = "设置画布背景…" };
        setBg.Click += (_, _) => ChooseCanvasBackground();
        var clearBg = new MenuItem { Header = "清除画布背景" };
        clearBg.Click += (_, _) => ClearCanvasBackground();
        menu.Items.Add(setBg);
        menu.Items.Add(clearBg);
        if (_selectedNode != null)
        {
            menu.Items.Add(new Separator());
            var addAttachment = new MenuItem { Header = "为选中节点添加附件…" };
            addAttachment.Click += (_, _) => AddAttachments(_selectedNode);
            var delete = new MenuItem { Header = "删除选中节点" };
            delete.Click += (_, _) => DeleteNodeRequest(_selectedNode);
            menu.Items.Add(addAttachment);
            menu.Items.Add(delete);
        }

        menu.PlacementTarget = Viewport;
        menu.IsOpen = true;
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        var current = source;
        while (current != null)
        {
            if (current is T match) return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    #endregion

    #region 连线绘制

    private void RebuildLinks()
    {
        LinkCanvas.Children.Clear();
        _linkVisuals.Clear();
        foreach (var link in _links) AddLinkVisual(link);
        UpdateLinkGeometry();
    }

    private void AddLinkVisual(GraphLink link)
    {
        var hit = new Path
        {
            Stroke = Brushes.Transparent,
            StrokeThickness = 14,
            Tag = link.Id,
            Cursor = Cursors.Hand,
            Fill = null
        };
        hit.MouseLeftButtonDown += LinkHit_MouseLeftButtonDown;

        var line = new Path { Stroke = LinkBrush, StrokeThickness = 2, IsHitTestVisible = false };
        var arrow = new Polygon { Fill = LinkBrush, IsHitTestVisible = false };

        LinkCanvas.Children.Add(hit);
        LinkCanvas.Children.Add(line);
        LinkCanvas.Children.Add(arrow);

        _linkVisuals[link.Id] = new LinkVisual { Hit = hit, Line = line, Arrow = arrow };
        UpdateLinkGeometry(link);
    }

    private void RemoveLinkVisual(string linkId)
    {
        if (!_linkVisuals.Remove(linkId, out var visual)) return;
        LinkCanvas.Children.Remove(visual.Hit);
        LinkCanvas.Children.Remove(visual.Line);
        LinkCanvas.Children.Remove(visual.Arrow);
    }

    private void LinkHit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Path path && path.Tag is string id)
        {
            SelectLink(id);
            e.Handled = true;
        }
    }

    private void SelectLink(string? linkId)
    {
        _selectedLinkId = linkId;
        if (linkId != null) SelectNode(null);
        UpdateLinkStyles();
    }

    private void UpdateLinkStyles()
    {
        foreach (var (id, visual) in _linkVisuals)
        {
            var selected = string.Equals(id, _selectedLinkId, StringComparison.Ordinal);
            var brush = selected ? LinkSelectedBrush : LinkBrush;
            visual.Line.Stroke = brush;
            visual.Line.StrokeThickness = selected ? 3 : 2;
            visual.Arrow.Fill = brush;
        }
    }

    private void UpdateLinkGeometry()
    {
        foreach (var link in _links)
        {
            if (!_linkVisuals.ContainsKey(link.Id)) continue;
            UpdateLinkGeometry(link);
        }
    }

    private void UpdateLinkGeometry(GraphLink link)
    {
        if (!_linkVisuals.TryGetValue(link.Id, out var visual)) return;
        if (!_nodeViews.TryGetValue(link.SourceNodeId, out var source) ||
            !_nodeViews.TryGetValue(link.TargetNodeId, out var target))
            return;

        var start = AnchorPoint(source.Node, link.SourceAnchor);
        var end = AnchorPoint(target.Node, link.TargetAnchor);

        var startNormal = AnchorNormal(link.SourceAnchor);
        var endNormal = AnchorNormal(link.TargetAnchor);

        var distance = (end - start).Length;
        var strength = Math.Max(45, Math.Min(distance * 0.5, 240));
        var control1 = start + startNormal * strength;
        var control2 = end + endNormal * strength;

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new BezierSegment(control1, control2, end, true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        visual.Line.Data = geometry;
        visual.Hit.Data = geometry;

        // 箭头：方向取控制点 2 到终点的方向
        var direction = end - control2;
        if (direction.Length < 0.1) direction = endNormal;
        direction.Normalize();
        var perpendicular = new Vector(-direction.Y, direction.X);
        var tip = end;
        var baseCenter = end - direction * 10;

        visual.Arrow.Points = new PointCollection
        {
            tip,
            baseCenter + perpendicular * 4.5,
            baseCenter - perpendicular * 4.5
        };
        visual.Arrow.Visibility = Visibility.Visible;
    }

    private static double EffectiveHeight(GraphNode node) => node.IsCollapsed ? 30 : node.Height;

    private static Point AnchorPoint(GraphNode node, string side)
    {
        var h = EffectiveHeight(node);
        return side switch
        {
            "Left" => new Point(node.X, node.Y + h / 2),
            "Right" => new Point(node.X + node.Width, node.Y + h / 2),
            "Top" => new Point(node.X + node.Width / 2, node.Y),
            "Bottom" => new Point(node.X + node.Width / 2, node.Y + h),
            _ => new Point(node.X, node.Y + h / 2)
        };
    }

    private static Vector AnchorNormal(string side) => side switch
    {
        "Left" => new Vector(-1, 0),
        "Right" => new Vector(1, 0),
        "Top" => new Vector(0, -1),
        "Bottom" => new Vector(0, 1),
        _ => new Vector(1, 0)
    };

    #endregion

    #region 视口可见性 / 键盘

    private void UpdateViewportStates()
    {
        if (!HasProject) return;

        foreach (var view in _nodeViews.Values)
        {
            if (view.Node.NodeKind == NodeKind.Text) continue;

            var visible = IsNodeInViewport(view);
            view.Runtime.IsInViewport = visible;

            if (visible && !view.Node.IsCollapsed)
                view.Activate();
            else
                view.Deactivate();
        }

        // 视口稳定后把 WebView 挂回原位——但只有整张卡片都落在视口里才挂。
        // WebView2 是独立的子 HWND，只受主窗口裁剪，不吃 WPF 的 Viewport/Clip；
        // 卡片被视口左边缘切掉一角时，这个 HWND 会直接画到功能区左侧和工程列表上，
        // 看上去就像"左上角被什么控件盖住了"。所以越界的卡片宁可暂时显示占位文字。
        foreach (var view in _nodeViews.Values)
        {
            if (view.Node.NodeKind == NodeKind.Text) continue;

            var fullyInside = !view.Node.IsCollapsed && IsNodeFullyInViewport(view);
            view.SetWebContentVisible(fullyInside,
                fullyInside ? null : "卡片超出视口，预览已暂停");
        }
    }

    /// <summary>整张卡片是否完整落在视口内（用于决定能不能挂 HWND 版的 WebView2）。</summary>
    private bool IsNodeFullyInViewport(NodeView view)
    {
        const double tolerance = 1;   // 吸收缩放带来的浮点误差
        var x = view.Node.X * _zoom + WorldTranslate.X;
        var y = view.Node.Y * _zoom + WorldTranslate.Y;
        var w = view.Node.Width * _zoom;
        var h = EffectiveHeight(view.Node) * _zoom;

        return x >= -tolerance
               && y >= -tolerance
               && x + w <= Viewport.ActualWidth + tolerance
               && y + h <= Viewport.ActualHeight + tolerance;
    }

    private bool IsNodeInViewport(NodeView view)
    {
        const double margin = 80;
        var x = view.Node.X * _zoom + WorldTranslate.X;
        var y = view.Node.Y * _zoom + WorldTranslate.Y;
        var w = view.Node.Width * _zoom;
        var h = EffectiveHeight(view.Node) * _zoom;

        return x < Viewport.ActualWidth + margin
               && x + w > -margin
               && y < Viewport.ActualHeight + margin
               && y + h > -margin;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            OpenSearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.N && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            OpenNewNodeChooser();
            e.Handled = true;
            return;
        }

        var focused = Keyboard.FocusedElement as DependencyObject;
        var editingText = focused is TextBox or RichTextBox
                          || FindAncestor<TextBox>(focused) != null
                          || FindAncestor<RichTextBox>(focused) != null;

        if (e.Key == Key.Delete && !editingText)
        {
            if (_selectedLinkId != null)
            {
                var id = _selectedLinkId;
                _db?.DeleteLink(id);
                _links.RemoveAll(l => string.Equals(l.Id, id, StringComparison.Ordinal));
                RemoveLinkVisual(id);
                _selectedLinkId = null;
                RefreshChildVisibility();
                SetStatus("已删除连线");
                e.Handled = true;
            }
            else if (_selectedNode != null)
            {
                DeleteNodeRequest(_selectedNode);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (SearchPanel.Visibility == Visibility.Visible)
            {
                CloseSearch();
                e.Handled = true;
                return;
            }
            CancelLinkDrag();
            return;
        }

        // 方向键上下 = 缩放：上放大、下缩小，以视口中心为基准；按住 Ctrl 步进更大
        if (!editingText && (e.Key == Key.Up || e.Key == Key.Down))
        {
            var step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 1.25 : 1.1;
            SetZoomAtCenter(e.Key == Key.Up ? _zoom * step : _zoom / step);
            SetStatus(e.Key == Key.Up ? $"放大到 {_zoom * 100:0}%" : $"缩小到 {_zoom * 100:0}%");
            e.Handled = true;
            return;
        }

        // 方向键左右 = 画布横向平移；按住 Ctrl 走得远一些
        if (!editingText && (e.Key == Key.Left || e.Key == Key.Right))
        {
            var step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 240 : 80;
            PanByHorizontally(e.Key == Key.Right ? step : -step);
            SetStatus(e.Key == Key.Right ? "画布右移" : "画布左移");
            e.Handled = true;
            return;
        }

        if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SaveAll();
            e.Handled = true;
        }
    }

    private void SetStatus(string message) => StatusText.Text = message;

    #endregion

    #region 全局搜索

    /// <summary>一条搜索命中。属性名直接给 XAML 绑定用。</summary>
    public sealed class SearchHit
    {
        public required string NodeId { get; init; }
        public required string Title { get; init; }
        public required string Kind { get; init; }
        public required string Snippet { get; init; }
        public bool TitleHit { get; init; }
    }

    private bool _suppressSearchJump;

    private void Search_Click(object sender, RoutedEventArgs e) => OpenSearch();

    #region 新建卡片选择器（Ctrl+N）

    /// <summary>Ctrl+N：先问一句"要哪种"，回车就是文本，不用记三个快捷键。</summary>
    private void OpenNewNodeChooser()
    {
        if (!HasProject)
        {
            SetStatus("先打开或新建一个工程");
            return;
        }

        NewNodePopup.HorizontalOffset = Math.Max(12, (Viewport.ActualWidth - 432) / 2);
        NewNodePopup.VerticalOffset = Math.Max(12, (Viewport.ActualHeight - 210) / 2);
        NewNodePopup.IsOpen = true;
        NewTextTile.Focus();
    }

    private void NewNodePopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.D1:
            case Key.NumPad1:
                CreateNodeFromChooser(NodeKind.Text);
                e.Handled = true;
                break;
            case Key.D2:
            case Key.NumPad2:
                CreateNodeFromChooser(NodeKind.Markdown);
                e.Handled = true;
                break;
            case Key.D3:
            case Key.NumPad3:
                CreateNodeFromChooser(NodeKind.Web);
                e.Handled = true;
                break;
            case Key.Escape:
                NewNodePopup.IsOpen = false;
                Viewport.Focus();
                e.Handled = true;
                break;
            case Key.Left:
                MoveChooserFocus(-1);
                e.Handled = true;
                break;
            case Key.Right:
                MoveChooserFocus(1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>←→ 在三块之间轮转，焦点边框本身就是"当前选中"的提示。</summary>
    private void MoveChooserFocus(int delta)
    {
        var tiles = new[] { NewTextTile, NewMarkdownTile, NewWebTile };
        var current = Array.FindIndex(tiles, t => t.IsKeyboardFocused);
        if (current < 0) current = 0;
        var next = (current + delta + tiles.Length) % tiles.Length;
        tiles[next].Focus();
    }

    private void NewTextNode_Click(object sender, RoutedEventArgs e) => CreateNodeFromChooser(NodeKind.Text);
    private void NewMarkdownNode_Click(object sender, RoutedEventArgs e) => CreateNodeFromChooser(NodeKind.Markdown);
    private void NewWebNode_Click(object sender, RoutedEventArgs e) => CreateNodeFromChooser(NodeKind.Web);

    /// <summary>建完直接进正文编辑态，别让用户再点一下才想起能打字。</summary>
    private void CreateNodeFromChooser(NodeKind kind)
    {
        NewNodePopup.IsOpen = false;
        CreateNode(kind);
        _selectedNode?.FocusContent();
    }

    #endregion

    private void OpenSearch()
    {
        if (!HasProject)
        {
            SetStatus("先打开或新建一个工程再搜索");
            return;
        }

        SearchPopup.HorizontalOffset = Math.Max(12, (Viewport.ActualWidth - 462) / 2);
        SearchPopup.VerticalOffset = 18;
        SearchPopup.IsOpen = true;
        RunSearch();
        SearchInput.SelectAll();
        SearchInput.Focus();
    }

    private void CloseSearch()
    {
        SearchPopup.IsOpen = false;
        SearchList.Items.Clear();
        Viewport.Focus();
    }

    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void SearchInput_TextChanged(object sender, TextChangedEventArgs e) => RunSearch();

    /// <summary>把当前工程所有卡片的标题 / 正文 / 地址过一遍，标题命中排前面。</summary>
    private void RunSearch()
    {
        var query = SearchInput.Text.Trim();

        _suppressSearchJump = true;
        try
        {
            SearchList.Items.Clear();

            if (query.Length == 0)
            {
                SearchSummary.Text = "输入关键词，搜索当前工程所有卡片的标题与正文";
                return;
            }

            var hits = new List<SearchHit>();
            foreach (var view in _nodeViews.Values)
            {
                var node = view.Node;
                var title = node.Title ?? "";
                var body = node.Content ?? "";
                var url = node.Url ?? "";

                var inTitle = title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                var inBody = body.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                var inUrl = url.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!inTitle && !inBody && !inUrl) continue;

                hits.Add(new SearchHit
                {
                    NodeId = node.Id,
                    Title = string.IsNullOrWhiteSpace(title) ? "（无标题）" : title,
                    Kind = node.NodeKind switch
                    {
                        NodeKind.Markdown => "Markdown",
                        NodeKind.Web => "Web",
                        _ => "文本"
                    },
                    Snippet = inBody ? BuildSnippet(body, query)
                            : inUrl ? url
                            : "标题命中",
                    TitleHit = inTitle
                });
            }

            var ordered = hits.OrderByDescending(h => h.TitleHit)
                              .ThenBy(h => h.Title, StringComparer.CurrentCulture)
                              .ToList();

            foreach (var hit in ordered) SearchList.Items.Add(hit);

            SearchSummary.Text = ordered.Count == 0
                ? $"没有卡片包含「{query}」"
                : $"共 {ordered.Count} 张命中 · ↑↓ 预览，Enter 定位，Esc 关闭";

            if (SearchList.Items.Count > 0) SearchList.SelectedIndex = 0;
        }
        finally
        {
            _suppressSearchJump = false;
        }
    }

    /// <summary>命中片段：去掉 markdown 里的 html 标签、压平空白，截取关键词前后一小段。</summary>
    private static string BuildSnippet(string text, string query, int radius = 22)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var flat = Regex.Replace(text, "<[^>]{0,400}>", " ");
        flat = Regex.Replace(flat, @"\s+", " ").Trim();
        if (flat.Length == 0) return "";

        var at = flat.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return flat.Length <= radius * 2 ? flat : flat[..(radius * 2)] + "…";

        var start = Math.Max(0, at - radius);
        var length = Math.Min(flat.Length - start, query.Length + radius * 2);
        var snippet = flat.Substring(start, length);
        if (start > 0) snippet = "…" + snippet;
        if (start + length < flat.Length) snippet += "…";
        return snippet;
    }

    private void MoveSearchSelection(int delta)
    {
        if (SearchList.Items.Count == 0) return;
        var index = Math.Clamp(SearchList.SelectedIndex + delta, 0, SearchList.Items.Count - 1);
        SearchList.SelectedIndex = index;
        SearchList.ScrollIntoView(SearchList.SelectedItem);
    }

    private void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSearchJump) return;
        if (SearchList.SelectedItem is SearchHit hit && _nodeViews.TryGetValue(hit.NodeId, out var view))
            JumpToNode(view);
    }

    /// <summary>
    /// 必须用 PreviewKeyDown：TextBox 自己的 OnKeyDown 会先把上下键当成光标移动吃掉并标记 Handled，
    /// 挂在 KeyDown 上的处理器根本轮不到，表现就是"上下键不管用"。
    /// </summary>
    private void SearchInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                if (SearchList.SelectedItem is SearchHit hit && _nodeViews.TryGetValue(hit.NodeId, out var view))
                    JumpToNode(view);
                e.Handled = true;
                break;
            case Key.Down:
                MoveSearchSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSearchSelection(-1);
                e.Handled = true;
                break;
            case Key.Escape:
                CloseSearch();
                e.Handled = true;
                break;
        }
    }

    private void SearchList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            CloseSearch();
            e.Handled = true;
        }
    }

    /// <summary>定位：必要时先展开压在它上面的分组，再把卡片摆到视口正中并闪一下。</summary>
    private void JumpToNode(NodeView view)
    {
        var expanded = RevealAncestors(view.Node.Id);
        CenterOnNode(view);
        SetStatus(expanded
            ? $"定位到「{view.Node.Title}」（已展开上级分组）"
            : $"定位到「{view.Node.Title}」");

        // SelectNode 会把焦点给节点，这里再抢回来，否则 ↑↓ 就用不了了；
        // 但如果用户是用鼠标点进结果列表的，就别把焦点偷回输入框，不然列表里连按上下键会断。
        if (SearchPopup.IsOpen && !SearchList.IsKeyboardFocusWithin)
            SearchInput.Focus();
    }

    /// <summary>把被祖先收起的卡片重新露出来：沿连线往上找，遇到收起状态的父卡片就展开。</summary>
    private bool RevealAncestors(string nodeId)
    {
        var changed = false;
        var seen = new HashSet<string>(StringComparer.Ordinal) { nodeId };
        var queue = new Queue<string>();
        queue.Enqueue(nodeId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var link in _links)
            {
                if (!string.Equals(link.TargetNodeId, current, StringComparison.Ordinal)) continue;

                var parentId = link.SourceNodeId;
                if (!seen.Add(parentId)) continue;

                if (_nodeViews.TryGetValue(parentId, out var parentView) && parentView.Node.IsChildrenCollapsed)
                {
                    parentView.Node.IsChildrenCollapsed = false;
                    try { _db?.UpdateNodeChildrenCollapsed(parentId, false); } catch { /* 忽略 */ }
                    parentView.RefreshChildToggle();
                    changed = true;
                }

                queue.Enqueue(parentId);
            }
        }

        if (changed) RefreshChildVisibility();

        return changed;
    }

    /// <summary>让卡片居中：装得下就按 100%，装不下就缩到刚好放进去。</summary>
    private void CenterOnNode(NodeView view)
    {
        var width = Math.Max(1, view.Node.Width);
        var height = Math.Max(1, EffectiveHeight(view.Node));

        var fit = Math.Min((Viewport.ActualWidth - 140) / width, (Viewport.ActualHeight - 140) / height);
        _zoom = Math.Clamp(fit, MinZoomPercent / 100.0, 1.0);

        WorldTranslate.X = Viewport.ActualWidth / 2 - (view.Node.X + width / 2) * _zoom;
        WorldTranslate.Y = Viewport.ActualHeight / 2 - (view.Node.Y + height / 2) * _zoom;
        ApplyTransform();

        SelectNode(view);
        FlashNode(view.Node);
    }

    /// <summary>定位后在画布上方画一圈会淡开的高亮框，告诉眼睛"是这张"。</summary>
    private void FlashNode(GraphNode node)
    {
        var ring = new Rectangle
        {
            Width = Math.Max(1, node.Width) + 8,
            Height = Math.Max(1, EffectiveHeight(node)) + 8,
            RadiusX = 10,
            RadiusY = 10,
            Stroke = ThemeManager.Current.Accent,
            StrokeThickness = 3,
            IsHitTestVisible = false,
            Opacity = 1
        };
        Canvas.SetLeft(ring, node.X - 4);
        Canvas.SetTop(ring, node.Y - 4);
        GhostCanvas.Children.Add(ring);

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(1500))
        {
            BeginTime = TimeSpan.FromMilliseconds(200)
        };
        fade.Completed += (_, _) => GhostCanvas.Children.Remove(ring);
        ring.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>
    /// source 是否落在 root 这棵可视树里（用于让搜索浮层吃掉自己的点击）。
    /// 注意：OriginalSource 不一定是 Visual —— 鼠标滚轮扫过 RichTextBox 时，
    /// 事件源可能是 Run / Paragraph / FlowDocument 这类 ContentElement，
    /// 直接 VisualTreeHelper.GetParent 会抛"不是 Visual 或 Visual3D"，所以两条树都走一遍。
    /// </summary>
    private static bool IsInside(DependencyObject? source, DependencyObject root)
    {
        var current = source;
        for (var guard = 0; current != null && guard < 512; guard++)
        {
            if (ReferenceEquals(current, root)) return true;

            try
            {
                current = current switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current),
                    ContentElement content => ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent,
                    _ => LogicalTreeHelper.GetParent(current)
                };
            }
            catch
            {
                // 混在两种树里的对象（例如 FlowDocument 没有父级）走到头就停
                return false;
            }
        }

        return false;
    }

    #endregion
}

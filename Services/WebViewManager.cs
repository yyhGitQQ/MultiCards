using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MultiCards.Services;

/// <summary>
/// 管理 WebView2 实例的懒加载 / LRU 回收 / attachment:// 协议拦截。
/// 同时存活的实例不超过 MaxLiveViews（默认 20），超出时按最后使用时间回收。
/// </summary>
public sealed class WebViewManager : IDisposable
{
    private sealed class Entry
    {
        public required string Key;
        public required string NodeId;
        public required WebView2 View;
        public DateTime LastUsed;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly string _userDataFolder;
    private readonly SemaphoreSlim _envLock = new(1, 1);
    private CoreWebView2Environment? _environment;

    public int MaxLiveViews { get; set; } = 20;

    /// <summary>attachment:// 顶层导航时使用的等价虚拟主机。</summary>
    private const string VirtualAttachmentHost = "attachment.multicards.internal";

    /// <summary>(ownerNodeId, attachmentId) => (data, mime)；找不到或越权时返回 null。</summary>
    public Func<string, string, (byte[] Data, string? Mime)?>? AttachmentLoader { get; set; }

    /// <summary>WebView 内地址变化（key, url）。key 形如 "web:{nodeId}" / "md:{nodeId}"。</summary>
    public event Action<string, string>? AddressChanged;

    /// <summary>被 LRU 回收（key）。</summary>
    public event Action<string>? Evicted;

    public event Action<string, string>? ViewFailed;

    public WebViewManager(string userDataFolder)
    {
        _userDataFolder = userDataFolder;
    }

    public int LiveCount => _entries.Count;

    public async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_environment != null) return _environment;

        await _envLock.WaitAsync();
        try
        {
            if (_environment != null) return _environment;

            Exception? firstError = null;

            // 数据目录也做降级：默认目录可能被别的实例/残留进程占用
            var folders = new[]
            {
                _userDataFolder,
                Path.Combine(Path.GetTempPath(), "MultiCards.WebView2", Environment.ProcessId.ToString())
            };

            foreach (var folder in folders)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch (Exception ex)
                {
                    firstError ??= ex;
                    Log.Error($"创建 WebView2 数据目录失败：{folder}", ex);
                    continue;
                }

                // 依次降级：带自定义协议 -> 不带自定义协议
                foreach (var withCustomScheme in new[] { true, false })
                {
                    try
                    {
                        var options = BuildEnvironmentOptions(withCustomScheme);
                        _environment = await CoreWebView2Environment.CreateAsync(null, folder, options);
                        Log.Write($"WebView2 环境已创建（{folder}，自定义协议={withCustomScheme}，版本 {_environment.BrowserVersionString}）");
                        return _environment;
                    }
                    catch (Exception ex)
                    {
                        firstError ??= ex;
                        Log.Error($"CreateAsync 失败（{folder}，自定义协议={withCustomScheme}）", ex);
                    }
                }
            }

            try
            {
                _environment = await CoreWebView2Environment.CreateAsync();
                Log.Write("WebView2 使用默认环境创建成功（未指定用户数据目录）");
                return _environment;
            }
            catch (Exception ex)
            {
                Log.Error("WebView2 默认环境创建失败", ex);
                throw new InvalidOperationException(
                    "无法创建 WebView2 环境：" + (firstError?.Message ?? ex.Message), firstError ?? ex);
            }
        }
        finally
        {
            _envLock.Release();
        }
    }

    private static CoreWebView2EnvironmentOptions BuildEnvironmentOptions(bool withCustomScheme)
    {
        var options = new CoreWebView2EnvironmentOptions("--allow-file-access-from-files --disable-features=msWebOOUI,msPdfOOUI");
        if (!withCustomScheme) return options;

        try
        {
            // 注册 attachment:// 自定义协议，WebResourceRequested 才能真正拦到它。
            // 注意：某些 WebView2 版本上 CustomSchemeRegistrations 可能为 null。
            var registrations = options.CustomSchemeRegistrations;
            if (registrations == null)
            {
                Log.Write("当前 WebView2 运行时未暴露 CustomSchemeRegistrations，改用 WebResourceRequested 过滤");
                return options;
            }

            var registration = new CoreWebView2CustomSchemeRegistration("attachment")
            {
                TreatAsSecure = true,
                HasAuthorityComponent = true
            };
            registrations.Add(registration);
        }
        catch (Exception ex)
        {
            Log.Error("自定义协议注册失败，改用普通拦截", ex);
        }
        return options;
    }

    /// <summary>
    /// 取得（必要时创建）指定 key 的 WebView2，并挂到 host 容器里。
    /// 每个节点使用独立的浏览器 Profile，互相隔离 Cookie / 缓存。
    /// </summary>
    public async Task<WebView2?> AcquireAsync(string key, string nodeId, Grid host)
    {
        try
        {
            LastError = null;
            return await AcquireCoreAsync(key, nodeId, host);
        }
        catch (Exception ex)
        {
            // 任何初始化异常都不能冒泡成未处理异常（async void 调用方会直接崩掉进程）
            LastError = ex.Message;
            Log.Error($"AcquireAsync 失败 key={key}", ex);
            ViewFailed?.Invoke(key, ex.Message);
            return null;
        }
    }

    /// <summary>最近一次 WebView2 初始化失败的原因，供 UI 提示用。</summary>
    public static string? LastError { get; private set; }

    private async Task<WebView2?> AcquireCoreAsync(string key, string nodeId, Grid host)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            existing.LastUsed = DateTime.UtcNow;
            if (!ReferenceEquals(existing.View.Parent, host))
            {
                if (existing.View.Parent is Panel oldParent) oldParent.Children.Remove(existing.View);
                host.Children.Add(existing.View);
            }
            existing.View.Visibility = Visibility.Visible;
            return existing.View;
        }

        var env = await GetEnvironmentAsync();

        var view = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            DefaultBackgroundColor = System.Drawing.Color.White
        };
        host.Children.Add(view);

        try
        {
            try
            {
                var controllerOptions = env.CreateCoreWebView2ControllerOptions();
                controllerOptions.ProfileName = BuildProfileName(nodeId);
                controllerOptions.IsInPrivateModeEnabled = false;
                await view.EnsureCoreWebView2Async(env, controllerOptions);
            }
            catch
            {
                // Profile 创建失败时退回默认共享 Profile
                await view.EnsureCoreWebView2Async(env);
            }
        }
        catch (Exception ex)
        {
            host.Children.Remove(view);
            ViewFailed?.Invoke(key, ex.Message);
            return null;
        }

        var core = view.CoreWebView2;
        if (core == null)
        {
            host.Children.Remove(view);
            ViewFailed?.Invoke(key, "WebView2 初始化失败。");
            return null;
        }

        try
        {
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;

            core.AddWebResourceRequestedFilter("attachment://*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://" + VirtualAttachmentHost + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) => HandleAttachmentRequest(nodeId, args);
            core.NavigationStarting += (_, args) =>
            {
                // Chromium 不允许把 attachment:// 当作顶层导航目标，
                // 这里透明地换成等价的虚拟 https 地址，页面里的链接依然可用。
                if (args.Uri.StartsWith("attachment://", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                    var rest = args.Uri.Substring("attachment://".Length);
                    core.Navigate("https://" + VirtualAttachmentHost + "/" + rest);
                }
            };
            core.SourceChanged += (_, _) =>
            {
                var source = core.Source ?? "";
                var virtualPrefix = "https://" + VirtualAttachmentHost + "/";
                if (source.StartsWith(virtualPrefix, StringComparison.OrdinalIgnoreCase))
                    source = "attachment://" + source.Substring(virtualPrefix.Length);
                AddressChanged?.Invoke(key, source);
            };
            core.ProcessFailed += (_, args) =>
            {
                // 该事件可能在非 UI 线程触发，回收动作必须回到 Dispatcher
                var failedKey = key;
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher == null) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    Log.Write($"浏览器进程异常 key={failedKey} kind={args.ProcessFailedKind}");
                    ViewFailed?.Invoke(failedKey, "浏览器进程异常：" + args.ProcessFailedKind);
                    Release(failedKey);
                }));
            };
            core.NewWindowRequested += (_, args) =>
            {
                // 新窗口请求就地跳转，且只影响运行时地址，不写库
                args.Handled = true;
                try { core.Navigate(args.Uri); } catch { /* 忽略非法地址 */ }
            };
        }
        catch
        {
            // 设置失败不致命
        }

        _entries[key] = new Entry { Key = key, NodeId = nodeId, View = view, LastUsed = DateTime.UtcNow };
        TrimToLimit(protectedKey: key);
        return view;
    }

    private static string BuildProfileName(string nodeId)
    {
        var chars = nodeId.Where(char.IsLetterOrDigit).Take(20).ToArray();
        var name = new string(chars);
        return string.IsNullOrEmpty(name) ? "node_default" : "node_" + name;
    }

    /// <summary>释放单个 key 的 WebView2（节点折叠、移出视口时调用）。</summary>
    public void Release(string key)
    {
        if (!_entries.TryGetValue(key, out var entry)) return;
        _entries.Remove(key);
        DisposeEntry(entry);
    }

    public void ReleaseAll()
    {
        foreach (var entry in _entries.Values.ToList()) DisposeEntry(entry);
        _entries.Clear();
    }

    private static void DisposeEntry(Entry entry)
    {
        try
        {
            if (entry.View.Parent is Panel parent) parent.Children.Remove(entry.View);
        }
        catch
        {
            // 忽略
        }
        try
        {
            entry.View.Dispose();
        }
        catch
        {
            // 忽略
        }
    }

    private void TrimToLimit(string protectedKey)
    {
        while (_entries.Count > MaxLiveViews)
        {
            var victim = _entries.Values
                .Where(e => !string.Equals(e.Key, protectedKey, StringComparison.Ordinal))
                .OrderBy(e => e.LastUsed)
                .FirstOrDefault();
            if (victim == null) break;

            Release(victim.Key);
            Evicted?.Invoke(victim.Key);
        }
    }

    #region attachment:// 拦截

    private void HandleAttachmentRequest(string owningNodeId, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var uri = args.Request.Uri;
        if (string.IsNullOrEmpty(uri)) return;

        string rest;
        const string scheme = "attachment://";
        const string virtualPrefix = "https://" + VirtualAttachmentHost + "/";

        if (uri.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            rest = uri.Substring(scheme.Length);
        else if (uri.StartsWith(virtualPrefix, StringComparison.OrdinalIgnoreCase))
            rest = uri.Substring(virtualPrefix.Length);
        else
            return;

        var cut = rest.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) rest = rest.Substring(0, cut);

        string owner;
        string attachmentId;

        var slash = rest.IndexOf('/');
        if (slash >= 0)
        {
            owner = Uri.UnescapeDataString(rest.Substring(0, slash));
            attachmentId = Uri.UnescapeDataString(rest.Substring(slash + 1));
        }
        else
        {
            // 也支持 attachment://{attachId} 的简写，归属当前节点
            owner = owningNodeId;
            attachmentId = Uri.UnescapeDataString(rest);
        }

        var env = _environment;
        if (env == null) return;

        string headerBase = "Access-Control-Allow-Origin: *\r\nCache-Control: no-store\r\n";

        if (!string.Equals(owner, owningNodeId, StringComparison.OrdinalIgnoreCase))
        {
            // 越权：只允许访问本节点自己的附件
            args.Response = env.CreateWebResourceResponse(
                new MemoryStream(Array.Empty<byte>()), 403, "Forbidden",
                "Content-Type: text/plain; charset=utf-8\r\n" + headerBase);
            return;
        }

        var found = AttachmentLoader?.Invoke(owner, attachmentId);
        if (found == null)
        {
            args.Response = env.CreateWebResourceResponse(
                new MemoryStream(Array.Empty<byte>()), 404, "Not Found",
                "Content-Type: text/plain; charset=utf-8\r\n" + headerBase);
            return;
        }

        var mime = string.IsNullOrWhiteSpace(found.Value.Mime) ? "application/octet-stream" : found.Value.Mime;
        var stream = new MemoryStream(found.Value.Data, writable: false);
        args.Response = env.CreateWebResourceResponse(
            stream, 200, "OK",
            "Content-Type: " + mime + "\r\n" + headerBase);
    }

    #endregion

    public void Dispose()
    {
        ReleaseAll();
        _environment = null;
    }
}
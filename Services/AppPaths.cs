using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiCards.Services;

/// <summary>
/// 程序数据目录。按运行形态决定放哪，顺序如下：
/// <list type="number">
///   <item>环境变量 <c>MULTICARDS_DATA</c>：强制指定，调试或想把数据放别的盘时用。</item>
///   <item>商店版（MSIX 打包运行）：<c>%LOCALAPPDATA%\MultiCards</c>。安装目录 WindowsApps 是只读的，
///         写进去会被 MSIX 虚拟化到用户容器里，用户根本找不到自己的工程文件，所以必须显式换目录。</item>
///   <item>便携版：exe 旁边的 <c>data</c> 目录（拷走整个文件夹就能带走全部数据）。</item>
///   <item>上面三种都不行（装进 Program Files 等只读位置）：退回 <c>%LOCALAPPDATA%\MultiCards</c>。</item>
/// </list>
/// </summary>
public static class AppPaths
{
    // 注意顺序：静态初始化按声明先后执行，IsPackaged 必须在 Data 之前算出来，
    // 否则 Resolve() 读到的还是默认值 false（明明在商店版里却当成便携版）。
    /// <summary>当前是否运行在 MSIX 包标识下（微软商店版）。</summary>
    public static bool IsPackaged { get; } = DetectPackaged();

    /// <summary>数据根目录。</summary>
    public static string Data { get; } = Resolve();

    /// <summary>皮肤配色文件。</summary>
    public static string SkinsFile => Path.Combine(Data, "skins.xml");

    /// <summary>日志目录。</summary>
    public static string Logs => Path.Combine(Data, "logs");

    /// <summary>WebView2 的缓存/用户数据目录（占空间最多的一项）。</summary>
    public static string WebViewCache => Path.Combine(Data, "WebView2");

    /// <summary>新建工程的默认目录。</summary>
    public static string Projects => Path.Combine(Data, "Projects");

    /// <summary>老版本的固定数据目录，仅用于一次性搬运旧文件。</summary>
    public static string Legacy =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiCards");

    /// <summary>数据目录形态，界面上给用户看的一句话。</summary>
    public static string Mode { get; } =
        Environment.GetEnvironmentVariable("MULTICARDS_DATA") is { Length: > 0 }
            ? "便携版 · 自定义目录"
            : IsPackaged
                ? "商店版 MSIX"
                : string.Equals(Data, Legacy, StringComparison.OrdinalIgnoreCase)
                    ? "安装版 · 用户目录"
                    : @"便携版 · exe\data";

    private static string Resolve()
    {
        var forced = Environment.GetEnvironmentVariable("MULTICARDS_DATA");
        if (!string.IsNullOrWhiteSpace(forced))
        {
            try
            {
                Directory.CreateDirectory(forced);
                return forced;
            }
            catch
            {
                // 自定义目录不可用就按后面的规则继续找（这里不能写日志：Log 依赖 Data，会自引用）
            }
        }

        // 商店版：安装目录只读，且写入会被虚拟化，必须走用户目录
        if (IsPackaged) return Legacy;

        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return dir;
        }
        catch
        {
            // 只读安装目录（Program Files 等）或无权限时退回用户目录
            return Legacy;
        }
    }

    /// <summary>
    /// 用 <c>GetCurrentPackageFullName</c> 判断有没有包标识。
    /// 未打包时返回 APPMODEL_ERROR_NO_PACKAGE(15700)，比引用 WinRT 的 Package.Current 轻便。
    /// </summary>
    private static bool DetectPackaged()
    {
        try
        {
            uint length = 0;
            var rc = GetCurrentPackageFullName(ref length, null);
            return rc != 15700; // 15700 = APPMODEL_ERROR_NO_PACKAGE
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, StringBuilder? packageFullName);

    /// <summary>
    /// 第一次运行时把老版本放在 %LOCALAPPDATA%\MultiCards 的配置搬过来。
    /// 只搬小文件，WebView2 缓存不搬（重新生成就行，老目录可以手动删掉腾空间）。
    /// </summary>
    public static void MigrateLegacy()
    {
        if (string.Equals(Data, Legacy, StringComparison.OrdinalIgnoreCase)) return;

        foreach (var name in new[] { "skins.xml", "last-project.txt", "open-projects.txt" })
        {
            try
            {
                var from = Path.Combine(Legacy, name);
                var to = Path.Combine(Data, name);
                if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
            }
            catch (Exception ex)
            {
                Log.Warn($"搬运旧文件 {name} 失败：{ex.Message}");
            }
        }
    }
}
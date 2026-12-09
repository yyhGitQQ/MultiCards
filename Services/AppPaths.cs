using System;
using System.IO;

namespace MultiCards.Services;

/// <summary>
/// 程序数据目录：默认放在 exe 旁边的 <c>data</c> 目录（便携式，别把 C 盘塞满）；
/// 如果 exe 所在位置不可写（比如装进 Program Files），退回 %LOCALAPPDATA%\MultiCards。
/// 配色、日志、WebView2 缓存、新建工程都往这里丢，整个程序只占 exe 所在目录这一处。
/// </summary>
public static class AppPaths
{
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

    private static string Resolve()
    {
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
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using MultiCards.Services;

namespace MultiCards;

/// <summary>
/// 关于窗口：版本号、版权、运行时信息。版本号取自 csproj 的 &lt;Version&gt;，
/// 版权取自 &lt;Copyright&gt;，都是编译时写进程序集的特性，改文案只要改 csproj 再编译。
/// </summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        var asm = typeof(AboutWindow).Assembly;

        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? asm.GetName().Version?.ToString(3)
                      ?? "1.0.0";
        // 有些 SDK 会在 InformationalVersion 后面拼 +commit，这里只留版本号部分
        var plus = version.IndexOf('+');
        if (plus > 0) version = version[..plus];
        VersionText.Text = $"版本 {version}";

        var copyright = asm.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright;
        CopyrightText.Text = string.IsNullOrWhiteSpace(copyright)
            ? "© 2026 MultiCards"
            : copyright;

        var product = asm.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "MultiCards";
        RuntimeText.Text = $"{product} 运行于 .NET {Environment.Version} / WPF，" +
                           $"{(Environment.Is64BitProcess ? "64" : "32")} 位进程";

        // 数据目录形态：便携版在 exe\data，商店版（MSIX）必须放用户目录（安装目录只读）
        DataText.Text = $"数据目录（{AppPaths.Mode}）：{AppPaths.Data}";
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.Data);
            Process.Start(new ProcessStartInfo(AppPaths.Data) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("打开数据目录失败", ex);
            MessageBox.Show(this, $"打不开目录：{AppPaths.Data}\n{ex.Message}", "关于", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
using System.Windows;
using System.Windows.Threading;

namespace MultiCards;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 先把老版本放在 %LOCALAPPDATA%\MultiCards 的配置搬到 exe 旁边的 data 目录
        Services.AppPaths.MigrateLegacy();

        Services.Log.Write("=== 应用启动 ===");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Services.Log.Error("AppDomain 未处理异常", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Services.Log.Error("未观察的任务异常", args.Exception);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Services.Log.Error("Dispatcher 未处理异常", e.Exception);

        // 崩之前先把画布和会话抢救一下，下次启动就能提示恢复
        try { (Current.MainWindow as MainWindow)?.EmergencySave(); }
        catch (Exception saveError) { Services.Log.Error("应急保存异常", saveError); }

        MessageBox.Show(
            "程序遇到一个未处理的异常，已尽力保存当前内容。\n\n" +
            "详细堆栈写在 data\\logs\\app.log，重启后可以恢复上次打开的工程。\n\n" +
            e.Exception.Message,
            "MultiCards 出错", MessageBoxButton.OK, MessageBoxImage.Error);

        e.Handled = true;
    }
}
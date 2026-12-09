using System.Windows;
using System.Windows.Threading;

namespace MultiCards;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
        MessageBox.Show(e.Exception.ToString(), "未处理的异常（详情已写入 %LOCALAPPDATA%\\MultiCards\\logs\\app.log）",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
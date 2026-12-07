using System.Windows;
using System.Windows.Threading;

namespace PCL2DownloadPatcher.Gui;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);

        string? initialPath = e.Args.FirstOrDefault();
        var mainWindow = new MainWindow(initialPath);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"程序遇到未预期的错误：\n{e.Exception.Message}",
            "PCL2 游戏下载功能恢复补丁",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}

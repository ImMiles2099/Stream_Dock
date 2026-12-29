using System.IO;

namespace StreamDock;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        var tools=Path.Combine(AppContext.BaseDirectory,"tools");
        if (Portable && MediaTools.Missing(tools).Length!=0) {
            ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown;
            if (new SetupWindow(tools).ShowDialog()!=true) {
                Shutdown();
                return;
            }
        }
        MainWindow=new MainWindow();
        ShutdownMode=System.Windows.ShutdownMode.OnMainWindowClose;
        MainWindow.Show();
    }

#if STREAMDOCK_PORTABLE
    internal static bool Portable => true;
#else
    internal static bool Portable => false;
#endif
    internal static string DataDirectory => Portable
        ? Path.Combine(AppContext.BaseDirectory,"Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StreamDock");

    // Keep browser cache out of the settings that travel with the application.
    internal static string WebViewDirectory => Portable
        ? Path.Combine(Path.GetTempPath(),"StreamDock-Portable","WebView")
        : Path.Combine(DataDirectory,"WebView");
}

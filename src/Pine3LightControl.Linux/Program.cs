using Avalonia;
using Avalonia.Controls;

namespace Pine3LightControl;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
            // Assim o Avalonia responde sempre "pode encerrar" ao gestor de sessão (KDE). Senão, o
            // ShutdownRequested da App cancelava o reinício do PC. A app sai e grava com o SIGTERM.
            .With(new X11PlatformOptions { WmClass = "pine3-lightcontrol", EnableSessionManagement = false });
}

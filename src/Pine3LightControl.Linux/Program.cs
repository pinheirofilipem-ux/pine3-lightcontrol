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
            .With(new X11PlatformOptions { WmClass = "pine3-lightcontrol" });
}

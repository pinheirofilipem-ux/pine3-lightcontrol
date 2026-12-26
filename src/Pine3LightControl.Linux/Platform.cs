using System.Diagnostics;
using System.Net.Sockets;
using Pine3LightControl.Core;

namespace Pine3LightControl;

/// <summary>Arranque com a sessão: ~/.config/autostart (qualquer ambiente gráfico freedesktop).</summary>
internal static class StartupManager
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "autostart", "pine3-lightcontrol.desktop");

    public static bool IsEnabled() => File.Exists(FilePath);

    public static (bool Ok, string Message) Set(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, DesktopEntry.Autostart(Environment.ProcessPath ?? "pine3-lightcontrol"));
            }
            else File.Delete(FilePath);
            return (true, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (false, e.Message); }
    }
}

internal static class Shell
{
    public static void Open(string target) => Start("xdg-open", target);

    /// <summary>Notificação do sistema (se houver notify-send).</summary>
    public static void Notify(string title, string text) =>
        Start("notify-send", "--app-name=Pine3 Light Control", "--icon=pine3-lightcontrol", title, text);

    private static void Start(string file, params string[] args)
    {
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false })?.Dispose(); }
        catch (Exception e) { Log.Write($"[Shell] {file}: {e.Message}"); }
    }
}

/// <summary>
/// Instância única por utilizador: um ficheiro trancado, e um socket Unix por onde a
/// segunda instância pede à primeira para mostrar a janela.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private static string BaseDir =>
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } d && Directory.Exists(d) ? d : AppPaths.DataDir;
    private static string SocketPath => Path.Combine(BaseDir, "pine3-lightcontrol.sock");

    private readonly FileStream _lock;
    private readonly Socket _socket;

    private SingleInstance(FileStream l, Socket s)
    {
        _lock = l;
        _socket = s;
    }

    /// <summary>Null se já houver outra a correr (e pede-lhe para se mostrar).</summary>
    public static SingleInstance? Acquire(Action show)
    {
        Directory.CreateDirectory(BaseDir);
        FileStream l;
        try { l = new FileStream(Path.Combine(BaseDir, "pine3-lightcontrol.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        {
            try
            {
                using var c = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                c.Connect(new UnixDomainSocketEndPoint(SocketPath));
            }
            catch (SocketException) { }
            return null;
        }
        File.Delete(SocketPath);   // sobra de uma saída forçada: o lock é nosso
        var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        s.Bind(new UnixDomainSocketEndPoint(SocketPath));
        s.Listen(4);
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    (await s.AcceptAsync()).Dispose();
                    show();
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        });
        return new SingleInstance(l, s);
    }

    public void Dispose()
    {
        _socket.Dispose();
        try { File.Delete(SocketPath); } catch { }
        _lock.Dispose();
    }
}

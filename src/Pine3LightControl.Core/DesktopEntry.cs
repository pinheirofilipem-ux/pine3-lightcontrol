namespace Pine3LightControl.Core;

/// <summary>Ficheiro .desktop de arranque com a sessão (freedesktop Autostart / Desktop Entry).</summary>
public static class DesktopEntry
{
    /// <summary>
    /// Argumento da chave Exec entre aspas: escapa ", `, $ e \ (regra do Exec), depois as
    /// barras outra vez (regra das strings do ficheiro), e % passa a %%.
    /// </summary>
    public static string QuoteExec(string arg)
    {
        var sb = new System.Text.StringBuilder("\"");
        foreach (var c in arg)
        {
            if (c is '"' or '`' or '$') sb.Append(@"\\").Append(c);
            else if (c == '\\') sb.Append(@"\\\\");
            else if (c == '%') sb.Append("%%");
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    public static string Autostart(string exePath) => $"""
        [Desktop Entry]
        Type=Application
        Name=Pine3 Light Control
        Exec={QuoteExec(exePath)} --minimized
        Icon=pine3-lightcontrol
        Terminal=false
        X-GNOME-Autostart-Delay=5

        """;
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Pine3LightControl.Core;
using Pine3LightControl.Core.Lights;
using Tmds.DBus.Protocol;

namespace Pine3LightControl;

/// <summary>
/// Ícone na área de notificação (StatusNotifierItem). O menu é enviado ao ambiente gráfico
/// por D-Bus, por isso é refeito quando as luzes mudam e não quando se abre.
/// </summary>
internal sealed class LightsTray : IDisposable
{
    private readonly LightHub _hub;
    private readonly Action _showMain, _quit;
    private readonly TrayIcon _icon;
    private string? _shown;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public LightsTray(LightHub hub, Action showMain, Action quit)
    {
        _hub = hub;
        _showMain = showMain;
        _quit = quit;
        using var png = AssetLoader.Open(new Uri("avares://pine3-lightcontrol/Assets/icon64.png"));
        _icon = new TrayIcon { Icon = new WindowIcon(png), ToolTipText = "Pine3 Light Control", Menu = new NativeMenu(), IsVisible = true };
        _icon.Clicked += (_, _) => _showMain();
        _refresh.Tick += (_, _) => { _refresh.Stop(); Rebuild(); };
        _hub.ListChanged += Queue;
        _hub.ScenesChanged += Queue;
        _hub.LightChanged += OnLight;
        _hub.Ha.ConnectionChanged += Queue;
        Rebuild();
        // No Avalonia 12 o ícone só é criado quando é associado à aplicação
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _icon });
    }

    /// <summary>
    /// Há quem mostre o ícone? (O GNOME sem a extensão AppIndicator não mostra.) Sem ele,
    /// esconder a janela deixava a app sem maneira visível de voltar.
    /// </summary>
    public static async Task<bool> IsSupportedAsync()
    {
        try
        {
            if (DBusAddress.Session is not { } address) return false;
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync();
            return (await bus.ListServicesAsync()).Contains("org.kde.StatusNotifierWatcher");
        }
        catch (Exception e)
        {
            Log.Write($"[Tray] D-Bus: {e.Message}");
            return false;
        }
    }

    private void OnLight(ILight l) => Queue();
    private void Queue() => Dispatcher.UIThread.Post(() => { if (!_refresh.IsEnabled) _refresh.Start(); });

    private static NativeMenuItem Item(string text, Action run, bool enabled = true)
    {
        // '_' é o atalho de teclado no protocolo dbusmenu; duplicar para aparecer literal
        var i = new NativeMenuItem(text.Replace("_", "__")) { IsEnabled = enabled };
        i.Click += (_, _) => run();
        return i;
    }

    private void Rebuild()
    {
        var lights = _hub.SceneLights;   // rato e teclado ficam na janela (PC RGB)
        // Só refaz se mudar algo que se veja no menu (arrastar o brilho não muda nada)
        var now = string.Join('\n', _hub.Scenes.Select(s => s.Id + "|" + s.Name)
            .Concat(lights.Select(l => $"{l.Id}|{l.Name}|{l.IsOn}|{l.IsAvailable}|{l.Features}")));
        if (now == _shown) return;
        _shown = now;
        var items = _icon.Menu!.Items;
        items.Clear();
        int on = lights.Count(l => l.IsAvailable && l.IsOn && (l.Features & LightFeatures.Action) == 0);
        _icon.ToolTipText = on == 0 ? "Pine3 Light Control" : $"Pine3 Light Control — {on} on";

        items.Add(Item("Open control panel", _showMain));

        var scenes = _hub.Scenes;
        if (scenes.Count > 0) items.Add(new NativeMenuItemSeparator());
        foreach (var sc in scenes) items.Add(Item("\u2605  " + sc.Name, () => _hub.ActivateScene(sc)));

        var toggles = lights.Where(l => (l.Features & LightFeatures.OnOff) != 0).ToList();
        if (toggles.Count > 0)
        {
            items.Add(new NativeMenuItemSeparator());
            foreach (var l in toggles)
            {
                var item = Item(l.Name, () => l.SetPower(!l.IsOn), l.IsAvailable);
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = l.IsOn;
                items.Add(item);
            }
            items.Add(Item("All on", () => _hub.SetAllPower(true)));
            items.Add(Item("All off", () => _hub.SetAllPower(false)));
        }

        var actions = lights.Where(l => (l.Features & LightFeatures.Action) != 0).ToList();
        if (actions.Count > 0)
        {
            var sub = new NativeMenu();
            foreach (var a in actions) sub.Items.Add(Item(a.Name, a.Activate, a.IsAvailable));
            items.Add(new NativeMenuItemSeparator());
            items.Add(new NativeMenuItem("Home Assistant scenes & scripts") { Menu = sub });
        }

        items.Add(new NativeMenuItemSeparator());
        items.Add(Item("Quit", _quit));
    }

    public void Dispose()
    {
        _refresh.Stop();
        _hub.ListChanged -= Queue;
        _hub.ScenesChanged -= Queue;
        _hub.LightChanged -= OnLight;
        _hub.Ha.ConnectionChanged -= Queue;
        TrayIcon.SetIcons(Application.Current!, null);
        _icon.Dispose();
    }
}

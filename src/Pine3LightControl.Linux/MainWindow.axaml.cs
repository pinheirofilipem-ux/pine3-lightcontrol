using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Pine3LightControl.Core;
using Pine3LightControl.Core.HomeAssistant;
using Pine3LightControl.Core.Lights;
using Pine3LightControl.Core.Scenes;
using Pine3LightControl.ViewModels;

namespace Pine3LightControl;

public partial class MainWindow : Window
{
    private readonly LightHub _hub;
    private bool _loading = true;
    private bool _quitting;

    // Lights
    private readonly ObservableCollection<LightVm> _haCards = new();
    private readonly ObservableCollection<LightVm> _pcCards = new();
    private readonly ObservableCollection<LightVm> _periphCards = new();
    private readonly ObservableCollection<OpenRgbDeviceVm> _orgbDevices = new();
    private readonly HashSet<string> _dirty = new();
    private bool _syncQueued;

    // Scenes
    private readonly ObservableCollection<SceneVm> _scenes = new();
    private readonly ObservableCollection<SceneLightChoice> _newSceneLights = new();

    // Home Assistant
    private readonly List<EntityVm> _entities = new();
    /// <summary>As que passam no filtro, por tipo e nome.</summary>
    private readonly ObservableCollection<EntityVm> _shownEntities = new();
    private readonly DispatcherTimer _haTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public MainWindow() : this(App.Hub) { }   // exigido pelo carregador de XAML

    public MainWindow(LightHub hub)
    {
        _hub = hub;
        InitializeComponent();

        var v = typeof(App).Assembly.GetName().Version;
        var ver = v is null ? "" : $"Version {v.Major}.{v.Minor}.{v.Build}";
        AboutVersion.Text = ver;
        NavFooter.Text = ver;
        DataPath.Text = AppPaths.DataDir;

        HaLightsList.ItemsSource = _haCards;
        PcLightsList.ItemsSource = _pcCards;
        PeripheralsList.ItemsSource = _periphCards;
        OrgbDevices.ItemsSource = _orgbDevices;
        ScenesList.ItemsSource = _scenes;
        QuickScenes.ItemsSource = _scenes;
        NewSceneLights.ItemsSource = _newSceneLights;
        HaEntities.ItemsSource = _shownEntities;

        HaDomain.Items.Add("All types");
        foreach (var d in HaEntity.SupportedDomains) HaDomain.Items.Add(d);
        HaDomain.SelectedIndex = 0;

        LoadSettings();
        RebuildLights();
        RebuildEntities();
        UpdateHaStatus();

        _hub.ListChanged += () => Dispatcher.UIThread.Post(RebuildLights);
        _hub.LightChanged += OnLightChanged;
        _hub.Ha.ConnectionChanged += () => Dispatcher.UIThread.Post(UpdateHaStatus);
        _hub.PcShare.StatusChanged += () => Dispatcher.UIThread.Post(UpdatePcShareStatus);
        UpdatePcShareStatus();
        _hub.Ha.EntitiesReloaded += () => Dispatcher.UIThread.Post(RebuildEntities);

        _hub.ScenesChanged += () => Dispatcher.UIThread.Post(RebuildScenes);
        _hub.OpenRgb.ConnectionChanged += () => Dispatcher.UIThread.Post(UpdateOrgbStatus);
        _hub.OpenRgb.DevicesReloaded += () => Dispatcher.UIThread.Post(RebuildOrgbDevices);
        UpdateOrgbStatus();
        RebuildOrgbDevices();
        RebuildScenes();
        PcRgb.PcRgbService.StatusChanged += () => Dispatcher.UIThread.Post(UpdatePcStatus);
        _haTimer.Tick += (_, _) => RefreshEntityStates();

        // Só agora: selecionar no XAML dispara o evento durante o InitializeComponent,
        // antes de as páginas existirem.
        Nav.SelectedIndex = 0;
        _loading = false;
    }

    // ══ Janela / tray ═══════════════════════════════════════════════════════

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
        {
            // Fechar só esconde: as luzes continuam controláveis pela tray.
            e.Cancel = true;
            HideToTray();
        }
        base.OnClosing(e);
    }

    private async void HideToTray()
    {
        // Sem área de notificação não haveria ícone para voltar: minimiza em vez de esconder
        if (!await LightsTray.IsSupportedAsync())
        {
            WindowState = WindowState.Minimized;
            return;
        }
        if (_quitting) return;
        Hide();
        if (_hub.Config.TrayHintShown) return;
        Shell.Notify("Pine3 Light Control is still running",
            "It's in the tray. Use the icon's menu for quick controls, or choose Quit to exit.");
        _hub.Config.TrayHintShown = true;
        _hub.Config.Save();
    }

    /// <summary>Imagem da janela (auto-teste).</summary>
    internal void SaveImage(string path)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
        bmp.Render(this);
        bmp.Save(path, new PngBitmapEncoderOptions());
    }

    public void CloseForQuit()
    {
        _quitting = true;
        Close();
    }

    private void Nav_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PageAbout is null) return;   // ainda a construir a janela
        if (Nav.SelectedItem is not ListBoxItem item) return;
        var tag = (string)item.Tag!;
        PageLights.IsVisible = tag == "Lights";
        PageScenes.IsVisible = tag == "Scenes";
        PagePc.IsVisible = tag == "Pc";
        PageHomeAssistant.IsVisible = tag == "HomeAssistant";
        PageSettings.IsVisible = tag == "Settings";
        PageAbout.IsVisible = tag == "About";

        if (tag == "HomeAssistant") { RefreshEntityStates(); _haTimer.Start(); }
        else _haTimer.Stop();
        if (tag == "Scenes") RebuildNewSceneLights();
        if (tag == "Pc") UpdatePcStatus();
    }

    /// <summary>Tags das páginas, pela ordem do menu (usado pelo auto-teste).</summary>
    internal IEnumerable<string> PageTags => Nav.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!);

    internal void Go(string tag) =>
        Nav.SelectedItem = Nav.Items.OfType<ListBoxItem>().First(i => (string?)i.Tag == tag);

    private void GoScenes_Click(object? sender, RoutedEventArgs e) => Go("Scenes");
    private void GoPc_Click(object? sender, RoutedEventArgs e) => Go("Pc");
    private void GoHa_Click(object? sender, RoutedEventArgs e) => Go("HomeAssistant");

    // ══ Lights ══════════════════════════════════════════════════════════════

    private void RebuildLights()
    {
        Sync(_haCards, _hub.HaLights.Cast<ILight>().ToList());
        Sync(_pcCards, _hub.PcLights.Where(l => !LightHub.IsPeripheral(l)).Concat(_hub.OpenRgbLights).ToList());
        Sync(_periphCards, _hub.Peripherals.ToList());
        PeripheralsEmpty.IsVisible = _periphCards.Count == 0;
        RamSaveButton.IsEnabled = _hub.PcLights.OfType<Core.PcRgb.CorsairRamLight>().Any();
        UpdatePcStatus();
        PcHeader.IsVisible = _pcCards.Count > 0;
        HaHeader.IsVisible = _haCards.Count > 0;
        LightsEmpty.IsVisible = _haCards.Count + _pcCards.Count == 0;
        RebuildNewSceneLights();
        foreach (var e in _entities) e.SetSelectedSilently(_hub.IsHaEntitySelected(e.EntityId));
    }

    /// <summary>Mantém os cartões existentes (não perde o foco/arrasto) e acerta a ordem.</summary>
    private static void Sync(ObservableCollection<LightVm> cards, IList<ILight> lights)
    {
        var byLight = cards.ToDictionary(c => c.Light);
        cards.Clear();
        foreach (var l in lights)
        {
            if (!byLight.TryGetValue(l, out var vm)) vm = new LightVm(l);
            vm.Sync();
            cards.Add(vm);
        }
    }

    /// <summary>As luzes avisam de qualquer thread e muitas vezes: agrega num só refresh.</summary>
    private void OnLightChanged(ILight light)
    {
        lock (_dirty)
        {
            _dirty.Add(light.Id);
            if (_syncQueued) return;
            _syncQueued = true;
        }
        Dispatcher.UIThread.Post(() =>
        {
            string[] ids;
            lock (_dirty)
            {
                ids = _dirty.ToArray();
                _dirty.Clear();
                _syncQueued = false;
            }
            foreach (var c in _haCards.Concat(_pcCards).Concat(_periphCards))
                if (ids.Contains(c.Light.Id)) c.Sync();
        }, DispatcherPriority.Background);
    }

    private static T? Vm<T>(object? sender) where T : class => (sender as Control)?.DataContext as T;

    private void Swatch_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<LightVm>(sender) is not { } vm || sender is not Button { Background: ISolidColorBrush b }) return;
        vm.SetColor(new RgbColor(b.Color.R, b.Color.G, b.Color.B));
    }

    private async void CustomColor_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<LightVm>(sender) is not { } vm) return;
        if (await Dialogs.PickColorAsync(this, vm.Light.Color) is { } c) vm.SetColor(c);
    }

    private void Activate_Click(object? sender, RoutedEventArgs e) => Vm<LightVm>(sender)?.Activate();
    private void AllOn_Click(object? sender, RoutedEventArgs e) => _hub.SetAllPower(true);
    private void AllOff_Click(object? sender, RoutedEventArgs e) => _hub.SetAllPower(false);

    // ══ PC RGB (OpenRGB) ══════════════════════════════════════════════════

    private void UpdateOrgbStatus()
    {
        OrgbStatus.Text = _hub.OpenRgb.StateText;
    }

    private void RebuildOrgbDevices()
    {
        _orgbDevices.Clear();
        foreach (var (name, type, count) in _hub.OpenRgbGroups)
            _orgbDevices.Add(new OpenRgbDeviceVm(name, type, count, _hub.IsOpenRgbSelected(name),
                (n, on) => _hub.SetOpenRgbSelected(n, on)));
        // Escolhidos que o OpenRGB não está a mostrar continuam na lista para se poderem desmarcar
        foreach (var name in _hub.Config.OpenRgb.Devices.Where(n => _orgbDevices.All(d => d.Name != n)).ToList())
            _orgbDevices.Add(new OpenRgbDeviceVm(name, "not found", 0, true, (n, on) => _hub.SetOpenRgbSelected(n, on)));
        OrgbEmpty.IsVisible = _orgbDevices.Count == 0;
        UpdateOrgbStatus();
    }

    private async void OrgbConnect_Click(object? sender, RoutedEventArgs e)
    {
        var o = _hub.Config.OpenRgb;
        if (!int.TryParse(OrgbPort.Text?.Trim(), out var port) || port is < 1 or > 65535)
        {
            OrgbStatus.Text = "Invalid port.";
            return;
        }
        o.Host = string.IsNullOrWhiteSpace(OrgbHost.Text) ? "127.0.0.1" : OrgbHost.Text.Trim();
        o.Port = port;
        o.Enabled = OrgbEnabled.IsChecked == true;
        _hub.Config.Save();
        await _hub.ReconnectOpenRgbAsync();
        UpdateOrgbStatus();
    }

    private void OrgbDownload_Click(object? sender, RoutedEventArgs e) => Shell.Open("https://openrgb.org");

    private void UpdatePcStatus()
    {
        PcGpuStatus.Text = PcRgb.PcRgbService.GpuStatus;
        PcMemoryStatus.Text = PcRgb.PcRgbService.MemoryStatus;
        PcMouseStatus.Text = PcRgb.PcRgbService.MouseStatus;
        PcKeyboardStatus.Text = PcRgb.PcRgbService.KeyboardStatus;
    }

    private async void PcDetect_Click(object? sender, RoutedEventArgs e)
    {
        var c = _hub.Config.PcRgb;
        if (PcMemory.IsChecked == true && !c.Memory &&
            !await Dialogs.AskAsync(this, "Memory RGB is controlled over the SMBus, the same low-level bus the memory and other motherboard chips use. " +
                "Pine3 Light Control uses OpenRGB's protocol and checks, but this is still direct hardware access.\n\nEnable it?"))
        {
            PcMemory.IsChecked = false;
            return;
        }
        c.Gpu = PcGpu.IsChecked == true;
        c.Memory = PcMemory.IsChecked == true;
        c.Mouse = PcMouse.IsChecked == true;
        c.Keyboard = PcKeyboard.IsChecked == true;
        c.KeepConnected = PcKeepConnected.IsChecked == true;
        _hub.Config.Save();
        PcGpuStatus.Text = PcMemoryStatus.Text = PcMouseStatus.Text = PcKeyboardStatus.Text = "Detecting…";
        await PcRgb.PcRgbService.DetectAsync(_hub, fullScan: true);
        UpdatePcStatus();
    }

    private async void RamSave_Click(object? sender, RoutedEventArgs e)
    {
        if (_hub.PcLights.OfType<Core.PcRgb.CorsairRamLight>().FirstOrDefault() is not { } ram)
        {
            RamSaveStatus.Text = "Memory not detected.";
            return;
        }
        if (!await Dialogs.AskAsync(this, $"Save the current memory color ({(ram.IsOn ? ram.Color.Hex : "off")}) into the {ram.Modules.Count} module(s)?\n\n" +
                "This writes the lighting stored in the modules, the same way iCUE's hardware lighting does. " +
                "It's what they show from power-on until Pine3 Light Control starts.")) return;
        RamSaveButton.IsEnabled = false;
        RamSaveStatus.Text = "Saving…";
        try
        {
            int ok = await ram.SaveToDeviceAsync();
            RamSaveStatus.Text = ok == ram.Modules.Count
                ? $"Saved in {ok} module(s)."
                : $"Saved in {ok} of {ram.Modules.Count} module(s) — try again.";
        }
        catch (Exception ex)
        {
            RamSaveStatus.Text = "Error: " + ex.Message;
        }
        finally { RamSaveButton.IsEnabled = true; }
    }

    // ══ Scenes ════════════════════════════════════════════════════════════

    private void RebuildScenes()
    {
        var byId = _scenes.ToDictionary(v => v.Scene.Id);
        _scenes.Clear();
        foreach (var sc in _hub.Scenes)
        {
            if (!byId.TryGetValue(sc.Id, out var vm)) vm = new SceneVm(sc);
            vm.Refresh();
            _scenes.Add(vm);
        }
        ScenesEmpty.IsVisible = _scenes.Count == 0;
        QuickScenesBar.IsVisible = _scenes.Count > 0;
    }

    /// <summary>Lista de luzes para a nova cena (mantém o que estava marcado).</summary>
    private void RebuildNewSceneLights()
    {
        var was = _newSceneLights.ToDictionary(c => c.Id, c => c.Include);
        _newSceneLights.Clear();
        foreach (var l in _hub.SceneLights)
        {
            bool isAction = (l.Features & LightFeatures.Action) != 0;
            _newSceneLights.Add(new SceneLightChoice(l.Id, l.Name, isAction ? "Activate" : DescribeNow(l))
            {
                // Por omissão: todas as luzes; cenas/scripts do HA só se marcados
                Include = was.TryGetValue(l.Id, out var inc) ? inc : !isAction,
            });
        }
        NewSceneEmpty.IsVisible = _newSceneLights.Count == 0;
    }

    private static string DescribeNow(ILight l)
    {
        if (!l.IsAvailable) return "unavailable";
        var st = SceneEngine.CaptureLight(l);
        if (!st.On) return "off";
        var parts = new List<string> { "on" };
        if (st.Brightness is { } b) parts.Add($"{Math.Round(b * 100.0 / 255)}%");
        if (st.ColorTempKelvin is { } k) parts.Add($"{k} K");
        if (st.Color is { } c) parts.Add(c);
        if (st.Effect is { } e) parts.Add(e);
        return string.Join(" · ", parts);
    }

    private void CreateScene_Click(object? sender, RoutedEventArgs e)
    {
        var name = (NewSceneName.Text ?? "").Trim();
        if (name.Length == 0) { Info("Give the scene a name."); return; }
        var ids = _newSceneLights.Where(c => c.Include).Select(c => c.Id).ToList();
        if (ids.Count == 0) { Info("Choose at least one light."); return; }
        _hub.CreateScene(name, ids);
        NewSceneName.Text = "";
    }

    private void ActivateScene_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<SceneVm>(sender) is not { } vm) return;
        var missing = _hub.ActivateScene(vm.Scene);
        if (missing > 0 && PageScenes.IsVisible)
            Info($"{missing} light(s) in this scene are unavailable right now.");
    }

    private async void UpdateScene_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<SceneVm>(sender) is not { } vm) return;
        if (!await Dialogs.AskAsync(this, $"Save the current state of the lights into \"{vm.Name}\"?")) return;
        _hub.UpdateScene(vm.Scene);
    }

    private async void DeleteScene_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<SceneVm>(sender) is not { } vm) return;
        if (!await Dialogs.AskAsync(this, $"Delete the scene \"{vm.Name}\"?")) return;
        _hub.DeleteScene(vm.Scene);
    }

    private void SceneUp_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<SceneVm>(sender) is { } vm) _hub.MoveScene(vm.Scene, -1);
    }

    private void SceneDown_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<SceneVm>(sender) is { } vm) _hub.MoveScene(vm.Scene, +1);
    }

    private void SceneName_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SceneVm vm } tb) _hub.RenameScene(vm.Scene, tb.Text ?? "");
    }

    private void Info(string text) =>
        _ = Dialogs.InfoAsync(this, text);

    // ══ Home Assistant ══════════════════════════════════════════════════════

    private void UpdateHaStatus()
    {
        HaStatus.Text = _hub.Ha.StateText;
        HaListEmpty.IsVisible = _hub.Ha.State != HaConnectionState.Connected || _entities.Count == 0;
        if (_hub.Ha.State == HaConnectionState.Connected) RebuildEntities();
    }

    private void RebuildEntities()
    {
        var snapshot = _hub.Ha.Entities.Values.Where(e => e.IsSupported).ToList();
        var byId = _entities.ToDictionary(e => e.EntityId);
        var seen = new HashSet<string>();
        foreach (var ent in snapshot)
        {
            seen.Add(ent.EntityId);
            if (!byId.TryGetValue(ent.EntityId, out var vm))
            {
                vm = new EntityVm(ent.EntityId, (id, on) => _hub.SetHaEntitySelected(id, on));
                _entities.Add(vm);
            }
            vm.Name = ent.FriendlyName;
            vm.State = ent.State;
            vm.SetSelectedSilently(_hub.IsHaEntitySelected(ent.EntityId));
        }
        // Entidades escolhidas que o HA (ainda) não reporta continuam visíveis para se poderem desmarcar
        foreach (var id in _hub.Config.HomeAssistant.Entities.Where(id => !seen.Contains(id)))
        {
            seen.Add(id);
            if (!byId.TryGetValue(id, out var vm))
            {
                vm = new EntityVm(id, (i, on) => _hub.SetHaEntitySelected(i, on)) { Name = id };
                _entities.Add(vm);
            }
            vm.State = "not found";
            vm.SetSelectedSilently(true);
        }
        foreach (var gone in _entities.Where(e => !seen.Contains(e.EntityId)).ToList()) _entities.Remove(gone);
        ShowEntities();
        HaListEmpty.IsVisible = _entities.Count == 0;
    }

    private void RefreshEntityStates()
    {
        foreach (var vm in _entities)
            if (_hub.Ha.Entities.TryGetValue(vm.EntityId, out var ent))
            {
                vm.State = ent.State;
                vm.Name = ent.FriendlyName;
            }
    }

    private void ShowEntities()
    {
        var want = _entities.Where(EntityFilter).OrderBy(e => e.Domain, StringComparer.Ordinal)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (want.SequenceEqual(_shownEntities)) return;   // não perde a posição da lista
        _shownEntities.Clear();
        foreach (var e in want) _shownEntities.Add(e);
    }

    private bool EntityFilter(EntityVm e)
    {
        if (HaOnlySelected.IsChecked == true && !e.Selected) return false;
        if (HaDomain.SelectedIndex > 0 && e.Domain != (string?)HaDomain.SelectedItem) return false;
        var q = (HaSearch.Text ?? "").Trim();
        return q.Length == 0 ||
               e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               e.EntityId.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void HaFilter_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_loading) ShowEntities();
    }

    private void HaMoveUp_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<EntityVm>(sender) is { } vm) _hub.MoveHaEntity(vm.EntityId, -1);
    }

    private void HaMoveDown_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm<EntityVm>(sender) is { } vm) _hub.MoveHaEntity(vm.EntityId, +1);
    }

    /// <summary>Token novo se escrito; senão mantém o guardado.</summary>
    private string CurrentToken() =>
        !string.IsNullOrWhiteSpace(HaToken.Text) ? HaToken.Text.Trim() : _hub.Config.HomeAssistant.Token;

    private async void HaConnect_Click(object? sender, RoutedEventArgs e)
    {
        var h = _hub.Config.HomeAssistant;
        if (HaUrl.ToWebSocket(HaUrlBox.Text ?? "") is null) { HaStatus.Text = "Invalid address."; return; }
        h.Url = (HaUrlBox.Text ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(HaToken.Text)) h.Token = HaToken.Text.Trim();
        h.AllowInvalidCertificate = HaInsecure.IsChecked == true;
        _hub.Config.Save();
        HaToken.Text = "";
        SetTokenHint();
        await _hub.ReconnectHaAsync();
    }

    private async void HaTest_Click(object? sender, RoutedEventArgs e)
    {
        HaStatus.Text = "Testing…";
        var (_, msg) = await HomeAssistantTest();
        HaStatus.Text = msg;
    }

    private Task<(bool, string)> HomeAssistantTest() =>
        HaClient.TestAsync(HaUrlBox.Text ?? "", CurrentToken(), HaInsecure.IsChecked == true);

    private async void HaDisconnect_Click(object? sender, RoutedEventArgs e) => await _hub.Ha.StopAsync();

    private void HaTokenHelp_Click(object? sender, RoutedEventArgs e)
    {
        var url = HaUrl.ToWebSocket(HaUrlBox.Text ?? "") is { } ws
            ? $"{(ws.Scheme == "wss" ? "https" : "http")}://{ws.Authority}/profile/security"
            : "https://www.home-assistant.io/docs/authentication/#your-account-profile";
        Shell.Open(url);
    }

    private void HaSharePc_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _hub.SetPcShare(HaSharePc.IsChecked == true, HaPcName.Text ?? "");
        HaPcName.Text = _hub.Config.HomeAssistant.PcName;
    }

    private void UpdatePcShareStatus() => HaPcStatus.Text = _hub.PcShare.Status;

    private void SetTokenHint()
    {
        ToolTip.SetTip(HaToken, _hub.Config.HomeAssistant.IsConfigured
            ? "A token is saved (in a file only your user can read). Type a new one to replace it."
            : "Home Assistant → your profile → Security → Long-lived access tokens → Create token");
    }

    // ══ Settings ════════════════════════════════════════════════════════════

    private void LoadSettings()
    {
        var c = _hub.Config;
        HaUrlBox.Text = c.HomeAssistant.Url;
        OrgbHost.Text = c.OpenRgb.Host;
        OrgbPort.Text = c.OpenRgb.Port.ToString();
        OrgbEnabled.IsChecked = c.OpenRgb.Enabled;
        PcGpu.IsChecked = c.PcRgb.Gpu;
        PcMemory.IsChecked = c.PcRgb.Memory;
        PcMouse.IsChecked = c.PcRgb.Mouse;
        PcKeyboard.IsChecked = c.PcRgb.Keyboard;
        PcKeepConnected.IsChecked = c.PcRgb.KeepConnected;
        HaInsecure.IsChecked = c.HomeAssistant.AllowInvalidCertificate;
        HaSharePc.IsChecked = c.HomeAssistant.SharePcLights;
        HaPcName.Text = c.HomeAssistant.PcName;
        SetTokenHint();
        AppearanceCombo.SelectedItem = AppearanceCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => (string?)i.Tag == c.Appearance.ToString());
        StartupCheck.IsChecked = c.StartWithWindows;
        MinimizedCheck.IsChecked = c.StartMinimized;
    }

    private void Appearance_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || AppearanceCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var mode = Enum.Parse<AppearanceMode>(tag);
        _hub.Config.Appearance = mode;
        _hub.Config.Save();
        App.ApplyAppearance(mode);
    }

    private void Startup_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = StartupCheck.IsChecked == true;
        var (ok, msg) = StartupManager.Set(on);
        if (!ok)
        {
            Info($"Couldn't change the startup setting: {msg}");
            _loading = true;
            StartupCheck.IsChecked = !on;
            _loading = false;
            return;
        }
        _hub.Config.StartWithWindows = on;
        _hub.Config.Save();
    }

    private void Minimized_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _hub.Config.StartMinimized = MinimizedCheck.IsChecked == true;
        _hub.Config.Save();
    }

    private void OpenData_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        Shell.Open(AppPaths.DataDir);
    }

    private void OpenLog_Click(object? sender, RoutedEventArgs e)
    {
        if (File.Exists(AppPaths.LogFile)) Shell.Open(AppPaths.LogFile);
    }
}

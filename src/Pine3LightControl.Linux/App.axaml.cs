using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Pine3LightControl.Core;
using Pine3LightControl.Core.Lights;
using Pine3LightControl.PcRgb;

namespace Pine3LightControl;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime _life = null!;
    private SingleInstance? _instance;
    private LightsTray? _tray;
    private MainWindow? _main;
    private LightHub _hub = null!;
    internal static LightHub Hub => ((App)Current!)._hub;
    private PosixSignalRegistration? _term, _int;
    private bool _quitting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime life) return;
        _life = life;
        var args = life.Args ?? [];
        // Só depois de o ciclo principal arrancar: antes disso o Shutdown não tem efeito
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (args.Contains("--self-test")) life.Shutdown(await SelfTestAsync());
                else await StartAsync(args.Contains("--minimized"));
            }
            catch (Exception e)
            {
                Log.Write($"[App] não arrancou: {e}");
                Console.Error.WriteLine(e);
                life.Shutdown(1);
            }
        });
    }

    private async Task StartAsync(bool minimized)
    {
        _instance = SingleInstance.Acquire(() => Dispatcher.UIThread.Post(ShowMain));
        if (_instance is null) { _life.Shutdown(); return; }

        Dispatcher.UIThread.UnhandledException += (_, ex) =>
        {
            Log.Write($"[UI] exceção: {ex.Exception}");
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Write($"[Task] {ex.Exception.GetBaseException().Message}"); ex.SetObserved(); };
        // Fim de sessão / kill: sai a gravar o que estiver pendente
        void OnSignal(PosixSignalContext c) { c.Cancel = true; Dispatcher.UIThread.Post(Quit); }
        _term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
        _int = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
        _life.ShutdownRequested += (_, e) => { if (!_quitting) { e.Cancel = true; Quit(); } };

        Log.Write($"[App] Pine3 Light Control {typeof(App).Assembly.GetName().Version} (Linux) a arrancar");
        var config = AppConfig.Load();
        config.StartWithWindows = StartupManager.IsEnabled();
        ApplyAppearance(config.Appearance);

        _hub = new LightHub(config);
        _tray = new LightsTray(_hub, ShowMain, Quit);
        // Arranque manual abre sempre a janela; com a sessão (--minimized) fica na tray
        if (!minimized || !config.StartMinimized) ShowMain();
        await _hub.StartAsync();
        _ = PcRgbService.DetectAsync(_hub);
        PcRgbService.WatchKeyboard(_hub);
    }

    internal static void ApplyAppearance(AppearanceMode mode) => Current!.RequestedThemeVariant = mode switch
    {
        AppearanceMode.Light => ThemeVariant.Light,
        AppearanceMode.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    public void ShowMain()
    {
        if (_quitting || _hub is null) return;
        _main ??= new MainWindow(_hub);
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Log.Write("[App] a sair");
        _main?.CloseForQuit();
        _tray?.Dispose();
        try { await _hub.DisposeAsync(); } catch (Exception e) { Log.Write($"[App] {e.Message}"); }
        _instance?.Dispose();
        _life.Shutdown();
    }

    /// <summary>
    /// Auto-teste (CI, com Xvfb): janela, tray, todas as páginas, uma cena; sai com 0 ou 1.
    /// Usa uma pasta de dados temporária e não procura hardware. PINE3_TEST_HA_URL e
    /// PINE3_TEST_HA_TOKEN ligam-no a um HA de teste; PINE3_TEST_SHOTS grava imagens das páginas.
    /// </summary>
    private async Task<int> SelfTestAsync()
    {
        AppPaths.DataDir = Path.Combine(Path.GetTempPath(), "Pine3LightControl-selftest");
        try { File.Delete(AppPaths.LogFile); } catch (IOException) { }
        Exception? uiError = null;
        Dispatcher.UIThread.UnhandledException += (_, ex) => { uiError ??= ex.Exception; ex.Handled = true; };
        try
        {
            var config = new AppConfig { TrayHintShown = true };
            var haUrl = Environment.GetEnvironmentVariable("PINE3_TEST_HA_URL");
            config.HomeAssistant.Entities.Add("light.desk");
            config.HomeAssistant.Entities.Add("switch.plug");
            config.HomeAssistant.Entities.Add("scene.movie");
            if (haUrl is not null)
            {
                config.HomeAssistant.Url = haUrl;
                config.HomeAssistant.Token = Environment.GetEnvironmentVariable("PINE3_TEST_HA_TOKEN") ?? "";
            }
            config.OpenRgb.Enabled = true;            // sem servidor: aparece "offline"
            config.OpenRgb.Devices.Add("Test GPU");
            config.Scenes.Add(new Core.Scenes.Scene
            {
                Name = "Test scene",
                Lights = { new Core.Scenes.SceneLightState { LightId = "ha:light.desk", Name = "Desk", On = true, Brightness = 128 } },
            });
            _hub = new LightHub(config);
            await _hub.StartAsync();
            // Luzes do PC com dispositivos falsos, para passar pelos cartões completos
            _hub.SetPcLights(new ILight[]
            {
                new Core.PcRgb.RadeonLedLight(new NullHid(), Core.PcRgb.Cmr6000.Pid6000),
            });
            Log.Write($"[SelfTest] tray visível: {await LightsTray.IsSupportedAsync()}");
            _tray = new LightsTray(_hub, ShowMain, () => { });
            ShowMain();
            if (haUrl is not null)
                for (int i = 0; i < 50 && _hub.Ha.Entities.Count == 0; i++) await Task.Delay(100);
            var shots = Environment.GetEnvironmentVariable("PINE3_TEST_SHOTS");
            foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark })
            {
                ApplyAppearance(mode);
                foreach (var tag in _main!.PageTags.ToList())
                {
                    _main.Go(tag);
                    await Task.Delay(300);
                    if (shots is not null) _main.SaveImage(Path.Combine(shots, $"{mode}-{tag}.png"));
                    Log.Write($"[SelfTest] página {tag} ({mode}) ok");
                }
            }
            foreach (var l in _hub.Lights) { l.SetPower(true); l.SetBrightness(100); }
            foreach (var sc in _hub.Scenes) _hub.ActivateScene(sc);
            await Task.Delay(500);
            _main!.CloseForQuit();
            _tray.Dispose();
            await _hub.DisposeAsync();
            if (uiError is not null) throw uiError;
            Log.Write("[SelfTest] OK");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write($"[SelfTest] FALHOU: {ex}");
            return 1;
        }
    }

    private sealed class NullHid : Core.PcRgb.IHidLink
    {
        public void Write(byte[] report) { }
        public byte[]? Read(int timeoutMs) => null;
        public void Dispose() { }
    }
}

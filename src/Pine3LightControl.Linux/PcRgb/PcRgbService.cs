using Pine3LightControl.Core;
using Pine3LightControl.Core.Lights;
using Pine3LightControl.Core.PcRgb;
using Pine3LightControl.Core.PcRgb.Linux;

namespace Pine3LightControl.PcRgb;

/// <summary>
/// Deteta o RGB do PC em Linux e entrega as luzes ao hub. Mesmas regras que no Windows:
/// gráfica e memórias só se abrem para enviar, e ao arrancar não se lhes envia nada.
/// </summary>
internal static class PcRgbService
{
    public static string GpuStatus { get; private set; } = "Not checked";
    public static string MemoryStatus { get; private set; } = "Off";
    public static string MouseStatus { get; private set; } = "Off";
    public static string KeyboardStatus { get; private set; } = "Off";

    /// <summary>Os textos de estado mudaram (qualquer thread).</summary>
    public static event Action? StatusChanged;

    private static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(5);
    private static readonly object DetectGate = new();
    private static FileSystemWatcher? _watcher;
    private static Timer? _plugTimer;

    public static Task DetectAsync(LightHub hub, bool fullScan = false) => Task.Run(() =>
    {
        lock (DetectGate)
        {
            var cfg = hub.Config.PcRgb;
            var lights = new List<ILight>();
            var hid = SysfsDevices.HidRaw();
            if (cfg.Gpu) DetectGpu(hid, cfg.KeepConnected, lights); else GpuStatus = "Off";
            if (cfg.Memory) DetectMemory(hub, fullScan, lights); else MemoryStatus = "Off";
            if (cfg.Mouse) DetectMouse(hid, lights); else MouseStatus = "Off";
            if (cfg.Keyboard) DetectKeyboard(hid, lights); else KeyboardStatus = "Off";
            Log.Write($"[PC RGB] gráfica: {GpuStatus}; memória: {MemoryStatus}; rato: {MouseStatus}; teclado: {KeyboardStatus}");
            hub.SetPcLights(lights);
        }
        StatusChanged?.Invoke();
    });

    private static HidRawLink? OpenRadeon(out string problem)
    {
        // Volta a procurar: o número do hidraw pode mudar (suspensão, nova enumeração)
        var d = SysfsDevices.HidRaw().FirstOrDefault(x => x.IsRadeonLed);
        problem = "no Radeon RX 6000 reference LED controller found";
        return d is null ? null : HidRawLink.Open(d, out problem);
    }

    private static void DetectGpu(List<HidRawDevice> hid, bool keep, List<ILight> lights)
    {
        if (hid.FirstOrDefault(d => d.IsRadeonLed) is not { } dev)
        {
            GpuStatus = "Not found — no Radeon RX 6000 reference LED controller found";
            return;
        }
        if (keep)
        {
            var link = OpenRadeon(out var problem);
            if (link is null) { GpuStatus = $"Not available — {problem}"; return; }
            lights.Add(new RadeonLedLight(link, dev.Pid));
            GpuStatus = $"Radeon LED controller found (2516:{dev.Pid:X4}), kept connected";
            return;
        }
        lights.Add(new RadeonLedLight(new OnDemandHid(() => OpenRadeon(out _), IdleClose, "GPU"), dev.Pid));
        GpuStatus = $"Radeon LED controller found (2516:{dev.Pid:X4}), connected only while changing it";
    }

    private static void DetectMemory(LightHub hub, bool fullScan, List<ILight> lights)
    {
        var cfg = hub.Config.PcRgb;
        bool keep = cfg.KeepConnected;
        var modules = cfg.MemoryModules;
        if (keep || fullScan || modules.Count == 0)
        {
            var bus = I2cDevSmbus.Open(out var problem);
            if (bus is null)
            {
                MemoryStatus = $"Not available — {problem}";
                return;
            }
            modules = CorsairDram.Detect(bus, m => Log.Write($"[RAM] {m}"));
            cfg.MemoryModules = modules;
            hub.Config.Save();
            if (modules.Count > 0 && keep) lights.Add(new CorsairRamLight(bus, modules));   // fica com o bus
            else bus.Dispose();
        }
        if (modules.Count == 0)
        {
            MemoryStatus = "No Corsair Vengeance RGB Pro DDR4 modules found";
            return;
        }
        if (!keep)
            lights.Add(new CorsairRamLight(new OnDemandSmbus(() => I2cDevSmbus.Open(out _), IdleClose, "RAM"), modules));
        MemoryStatus = $"{modules.Count} module(s) at " + string.Join(", ", modules.ConvertAll(m => $"0x{m.Address:X2}")) +
                       (keep ? ", kept connected" : ", connected only while changing them");
    }

    private static void DetectMouse(List<HidRawDevice> hid, List<ILight> lights)
    {
        if (hid.FirstOrDefault(d => d.IsLogitechReceiver) is not { } dev)
        {
            MouseStatus = "Not found — no Logitech LIGHTSPEED receiver found";
            return;
        }
        Log.Write($"[Mouse] recetor: {dev}");
        // Em Linux os relatórios curtos (erros) e longos chegam pelo mesmo hidraw
        var link = HidRawLink.Open(dev, out var problem);
        if (link is null) { MouseStatus = $"Not available — {problem}"; return; }
        try
        {
            var found = LogitechHidpp.Detect(new LoggingHid(link, "Mouse"), out var note);
            if (found is not { } f)
            {
                link.Dispose();
                if (note is not null) Log.Write($"[Mouse] {note}");
                MouseStatus = note is not null
                    ? $"Mouse answered, but without a known RGB feature ({note})"
                    : "Receiver found, but the mouse didn't answer — move it (to wake it up) and press Save and detect again.";
                return;
            }
            Log.Write($"[Mouse] RGB {f.Page:X4} no índice {f.Feature}, {f.Zones.Count} zona(s)");
            lights.Add(new LogitechMouseLight(new LoggingHid(link, "Mouse") { Limit = 40 }, f.Device, f.Feature, f.Zones, page: f.Page));
            MouseStatus = $"Logitech mouse found ({f.Zones.Count} zone(s), receiver slot {f.Device}, {f.Page:X4})";
        }
        catch (IOException e)
        {
            link.Dispose();
            MouseStatus = $"Not available — {e.Message}";
        }
    }

    private static void DetectKeyboard(List<HidRawDevice> hid, List<ILight> lights)
    {
        var candidates = hid.Where(d => d.IsDuckyCandidate).OrderByDescending(d => d.IsVia).ToList();
        if (candidates.Count == 0)
        {
            KeyboardStatus = hid.Any(d => d.IsDuckyDongle)
                ? "Keyboard is on the wireless receiver — lighting only works with the USB cable"
                : "Not found — connect the keyboard with the USB cable";
            return;
        }
        KeyboardStatus = "Found, but no interface answered the VIA protocol (close the VIA app)";
        foreach (var d in candidates)
        {
            Log.Write($"[Keyboard] a experimentar {d}");
            var link = HidRawLink.Open(d, out var problem);
            if (link is null) { KeyboardStatus = $"Not available — {problem}"; continue; }
            try
            {
                var zones = DuckyOkM.Create(new LoggingHid(link, "Keyboard") { Limit = 20 }, out var note);
                if (zones is not null)
                {
                    lights.AddRange(zones);
                    KeyboardStatus = "Ducky OK-M 75 found (keys + side light)";
                    return;
                }
                Log.Write($"[Keyboard] {note}");
            }
            catch (IOException e) { Log.Write($"[Keyboard] {e.Message}"); }
            link.Dispose();
        }
    }

    /// <summary>
    /// Quando se liga ou desliga o cabo do teclado, deteta só o teclado (o udev cria e
    /// apaga os /dev/hidrawN) e o hub repõe-lhe o último estado.
    /// </summary>
    public static void WatchKeyboard(LightHub hub)
    {
        var timer = _plugTimer = new Timer(_ => CheckKeyboard(hub));
        void Later(object? s, FileSystemEventArgs e) => timer.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
        try
        {
            _watcher = new FileSystemWatcher("/dev", "hidraw*") { NotifyFilter = NotifyFilters.FileName };
            _watcher.Created += Later;
            _watcher.Deleted += Later;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Write($"[Keyboard] sem deteção automática: {e.Message}"); }
    }

    private static void CheckKeyboard(LightHub hub)
    {
        try
        {
            if (!hub.Config.PcRgb.Keyboard) return;
            lock (DetectGate)
            {
                var hid = SysfsDevices.HidRaw();
                bool present = hid.Any(d => d.IsDuckyCandidate);
                var current = hub.PcLights.Where(l => l.Id.StartsWith("pc:keyboard", StringComparison.Ordinal)).ToList();
                if (present == current.Count > 0) return;
                Log.Write($"[Keyboard] {(present ? "ligado" : "desligado")} (cabo)");
                var lights = hub.PcLights.Except(current).ToList();
                DetectKeyboard(hid, lights);
                hub.SetPcLights(lights);
            }
            StatusChanged?.Invoke();
        }
        catch (Exception e) { Log.Write($"[Keyboard] deteção automática: {e.Message}"); }
    }
}

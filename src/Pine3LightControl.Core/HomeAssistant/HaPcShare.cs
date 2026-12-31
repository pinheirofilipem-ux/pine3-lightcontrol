using System.Text.Json;
using System.Text.Json.Nodes;
using Pine3LightControl.Core.Lights;
using Pine3LightControl.Core.Scenes;

namespace Pine3LightControl.Core.HomeAssistant;

/// <summary>
/// Mostra a gráfica e as memórias deste PC no Home Assistant, pela integração do
/// repositório (sp110e ≥ 0.3.0) e pela ligação WebSocket que a app já tem. Ligar-se só
/// comunica o último estado conhecido: nada é enviado ao hardware sem um comando do HA.
/// </summary>
public sealed class HaPcShare : IDisposable
{
    private readonly LightHub _hub;
    private readonly SemaphoreSlim _work = new(1, 1);
    private readonly object _gate = new();
    private readonly HashSet<ILight> _dirty = new();
    private readonly Timer _flush;
    private readonly Timer _retry;
    private ILight[] _shared = Array.Empty<ILight>();
    private string _sharedName = "";
    private int _subscription;
    private volatile bool _disposed;

    /// <summary>Agrupa as alterações (sliders) antes de as comunicar ao HA.</summary>
    internal TimeSpan StateDelay { get; set; } = TimeSpan.FromMilliseconds(150);
    /// <summary>O HA pode aceitar ligações antes de carregar a integração.</summary>
    internal TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    public string Status { get; private set; } = "Off";
    public event Action? StatusChanged;

    internal HaPcShare(LightHub hub)
    {
        _hub = hub;
        _flush = new Timer(_ => _ = Run(FlushAsync));
        _retry = new Timer(_ => Refresh());
        hub.Ha.ConnectionChanged += () =>
        {
            if (hub.Ha.State is HaConnectionState.Connected or HaConnectionState.Disconnected
                or HaConnectionState.AuthFailed or HaConnectionState.NotConfigured) Refresh();
        };
        hub.ListChanged += Refresh;
        hub.LightChanged += l =>
        {
            if (!hub.Config.HomeAssistant.SharePcLights || !IsShareable(l)) return;
            lock (_gate) _dirty.Add(l);
            if (!_disposed) try { _flush.Change(StateDelay, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
        };
    }

    /// <summary>Gráfica e memórias; o rato e o teclado ficam só na app.</summary>
    private static bool IsShareable(ILight l) => l.Source == LightSource.Pc && !LightHub.IsPeripheral(l);

    /// <summary>Acerta a ligação com a configuração e as luzes detetadas.</summary>
    public void Refresh() => _ = Run(SyncAsync);

    private async Task Run(Func<Task> action)
    {
        if (_disposed) return;
        await _work.WaitAsync().ConfigureAwait(false);
        try { if (!_disposed) await action().ConfigureAwait(false); }
        catch (Exception e) { Log.Write($"[HA PC] {e.Message}"); }
        finally { _work.Release(); }
    }

    private void SetStatus(string s)
    {
        if (Status == s) return;
        Status = s;
        try { StatusChanged?.Invoke(); } catch (Exception e) { Log.Write($"[HA PC] {e.Message}"); }
    }

    private async Task SyncAsync()
    {
        _retry.Change(Timeout.Infinite, Timeout.Infinite);
        var cfg = _hub.Config.HomeAssistant;
        bool connected = _hub.Ha.State == HaConnectionState.Connected;
        if (!connected) _subscription = 0;   // acabou com a ligação
        var lights = _hub.PcLights.Where(IsShareable).ToArray();

        if (!cfg.SharePcLights || lights.Length == 0)
        {
            if (_subscription != 0) await UnsubscribeAsync().ConfigureAwait(false);
            _shared = Array.Empty<ILight>();
            SetStatus(cfg.SharePcLights ? "No graphics card or memory lights detected (see PC RGB)" : "Off");
            return;
        }
        if (!connected)
        {
            SetStatus("Waiting for Home Assistant");
            return;
        }
        if (_subscription != 0 && _sharedName == cfg.PcName && _shared.SequenceEqual(lights)) return;
        if (_subscription != 0) await UnsubscribeAsync().ConfigureAwait(false);

        _shared = lights;
        _sharedName = cfg.PcName;
        var list = new JsonArray();
        foreach (var l in lights)
            list.Add(new JsonObject
            {
                ["id"] = l.Id,
                ["name"] = l.Id == "pc:ram" ? "Memory" : l.Name,   // sem o número de módulos
                ["effects"] = new JsonArray(l.Effects.Select(e => (JsonNode)e).ToArray()),
                ["state"] = StateOf(l),
            });
        try
        {
            var (id, result) = await _hub.Ha.SubscribeAsync(
                new JsonObject { ["type"] = "sp110e/pc/connect", ["name"] = cfg.PcName, ["lights"] = list },
                OnEvent).ConfigureAwait(false);
            _subscription = id;
            bool added = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("added", out var a) &&
                         a.ValueKind == JsonValueKind.True;
            Log.Write($"[HA PC] \"{cfg.PcName}\" ligado ({lights.Length} luzes, {(added ? "adicionado" : "por adicionar")})");
            SetAdded(added);
        }
        catch (Exception e)
        {
            SetStatus(e is HaException { Code: "unknown_command" }
                ? "Install or update the Pine3 integration in Home Assistant (0.3.0 or later), then restart it"
                : $"Home Assistant refused it: {e.Message}");
            Log.Write($"[HA PC] {e.Message}");
            _retry.Change(RetryDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void SetAdded(bool added) => SetStatus(added
        ? "Available in Home Assistant"
        : "Almost there: in Home Assistant, open Settings → Devices & services and add the discovered PC");

    private async Task UnsubscribeAsync()
    {
        var id = _subscription;
        _subscription = 0;
        try { await _hub.Ha.UnsubscribeAsync(id).ConfigureAwait(false); }
        catch (Exception e) { Log.Write($"[HA PC] {e.Message}"); }
    }

    internal static JsonObject StateOf(ILight l) => new()
    {
        ["on"] = l.IsOn,
        ["brightness"] = Math.Clamp(l.Brightness, 0, 255),
        ["color"] = new JsonArray((int)l.Color.R, (int)l.Color.G, (int)l.Color.B),
        ["effect"] = l.Effect >= 0 && l.Effect < l.Effects.Count ? l.Effects[l.Effect] : null,
        ["available"] = l.IsAvailable,
    };

    private async Task FlushAsync()
    {
        ILight[] dirty;
        lock (_gate)
        {
            dirty = _dirty.ToArray();
            _dirty.Clear();
        }
        if (_subscription == 0 || _hub.Ha.State != HaConnectionState.Connected) return;   // ao ligar vai tudo
        foreach (var l in dirty.Where(_shared.Contains))
            await _hub.Ha.SendCommandAsync(new JsonObject
            {
                ["type"] = "sp110e/pc/state", ["light"] = l.Id, ["state"] = StateOf(l),
            }).ConfigureAwait(false);
    }

    private void OnEvent(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("event", out var kind)) return;
        switch (kind.GetString())
        {
            case "added": SetAdded(true); break;
            case "removed":
                SetStatus("Removed in Home Assistant. Untick and tick this option to add it again");
                break;
            case "replaced":
                SetStatus("Another PC with the same name is connected to Home Assistant");
                break;
            case "command": Apply(e); break;
        }
    }

    private void Apply(JsonElement e)
    {
        if (!e.TryGetProperty("light", out var id) || _shared.FirstOrDefault(l => l.Id == id.GetString()) is not { } light) return;
        if (!e.TryGetProperty("on", out var on)) return;
        var s = new SceneLightState { LightId = light.Id, On = on.ValueKind == JsonValueKind.True };
        if (e.TryGetProperty("brightness", out var b) && b.TryGetInt32(out var bri)) s.Brightness = Math.Clamp(bri, 1, 255);
        if (e.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() == 3)
        {
            var v = c.EnumerateArray().Select(x => (byte)Math.Clamp(x.GetInt32(), 0, 255)).ToArray();
            s.Color = new RgbColor(v[0], v[1], v[2]).Hex;
        }
        if (e.TryGetProperty("effect", out var fx) && fx.ValueKind == JsonValueKind.String) s.Effect = fx.GetString();
        Log.Write($"[HA PC] {light.Id}: {(s.On ? $"on {s.Color} {s.Brightness} {s.Effect}" : "off")}");
        SceneEngine.Apply(new Scene { Lights = { s } }, _ => light);
    }

    public void Dispose()
    {
        _disposed = true;
        _flush.Dispose();
        _retry.Dispose();
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pine3LightControl.Core;

public enum AppearanceMode { System, Light, Dark }

public sealed class HomeAssistantConfig
{
    /// <summary>Ex.: http://homeassistant.local:8123</summary>
    public string Url { get; set; } = "";
    /// <summary>Long-lived access token, cifrado com DPAPI no Windows (ver <see cref="Secret"/>).</summary>
    public string TokenProtected { get; set; } = "";
    /// <summary>Aceitar certificados autoassinados (HA local em https).</summary>
    public bool AllowInvalidCertificate { get; set; }
    /// <summary>Entidades escolhidas para aparecer no painel, pela ordem.</summary>
    public List<string> Entities { get; set; } = new();
    /// <summary>Mostrar as luzes do PC (gráfica e memórias) no Home Assistant.</summary>
    public bool SharePcLights { get; set; }
    /// <summary>Nome deste PC no HA. Com o mesmo nome no Windows e no Linux, as entidades são as mesmas.</summary>
    public string PcName { get; set; } = "PC";

    [JsonIgnore]
    public string Token
    {
        get => Secret.Unprotect(TokenProtected);
        set => TokenProtected = Secret.Protect(value);
    }

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrEmpty(TokenProtected);
}

/// <summary>RGB do PC controlado diretamente pela app (sem OpenRGB).</summary>
public sealed class PcRgbConfig
{
    /// <summary>Logótipo Radeon (USB, não precisa de administrador).</summary>
    public bool Gpu { get; set; } = true;
    /// <summary>Memórias Corsair por SMBus (PawnIO + administrador). Desligado por omissão.</summary>
    public bool Memory { get; set; }
    /// <summary>Rato Logitech (HID++ pelo recetor LIGHTSPEED).</summary>
    public bool Mouse { get; set; } = true;
    /// <summary>Teclado Ducky OK-M 75 (VIA).</summary>
    public bool Keyboard { get; set; } = true;
    /// <summary>
    /// Último estado de cada luz do PC (id → estado), reposto quando a luz é detetada
    /// (arranque da app, teclado ligado ao cabo...). O rato e o teclado não entram nas
    /// cenas: configuram-se só aqui.
    /// </summary>
    public Dictionary<string, Scenes.SceneLightState> LastState { get; set; } = new();
    /// <summary>
    /// Manter a gráfica (canal USB do LED) e as memórias (SMBus pelo PawnIO) sempre
    /// ligadas. Desligado (por omissão desde a 0.7.0): só se ligam para enviar uma cor e
    /// fecham ao fim de uns segundos; ao arrancar a app não lhes envia nada.
    /// </summary>
    public bool KeepConnected { get; set; }
    /// <summary>Módulos de memória da última procura no SMBus (o arranque não volta a procurar).</summary>
    public List<PcRgb.CorsairDramModule> MemoryModules { get; set; } = new();
}

/// <summary>Ligação ao servidor SDK do OpenRGB (gráfica, memórias, periféricos...).</summary>
public sealed class OpenRgbConfig
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = OpenRgb.OpenRgbProtocol.DefaultPort;
    /// <summary>Grupos (nome do dispositivo) a mostrar no painel, pela ordem.</summary>
    public List<string> Devices { get; set; } = new();
}

/// <summary>Definições persistidas em %APPDATA%\Pine3LightControl\config.json.</summary>
public sealed class AppConfig
{
    public AppearanceMode Appearance { get; set; } = AppearanceMode.System;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public HomeAssistantConfig HomeAssistant { get; set; } = new();
    public OpenRgbConfig OpenRgb { get; set; } = new();
    public PcRgbConfig PcRgb { get; set; } = new();
    /// <summary>Cenas: estado guardado de várias luzes, ativado de uma vez.</summary>
    public List<Scenes.Scene> Scenes { get; set; } = new();

    // ── Persistência ─────────────────────────────────────────────────────────
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly object Gate = new();

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile), Json) ?? new();
        }
        catch (Exception e) { Log.Write($"[Config] erro a ler: {e.Message}"); }
        return new AppConfig();
    }

    public void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var tmp = AppPaths.ConfigFile + ".tmp";
                WritePrivate(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
            }
            catch (Exception e) { Log.Write($"[Config] erro a gravar: {e.Message}"); }
        }
    }

    /// <summary>
    /// Em Linux não há DPAPI: o ficheiro (que tem o token do HA) nasce legível só pelo
    /// próprio utilizador (0600). No Windows protege-o a cifra e a pasta do perfil.
    /// </summary>
    internal static void WritePrivate(string path, string text)
    {
        var o = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(path);   // o modo só se aplica a ficheiros novos
            o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var w = new StreamWriter(path, o);
        w.Write(text);
    }
}

/// <summary>
/// Proteção de segredos. Por defeito não faz nada (testes; em Linux protege-o o modo 0600 do ficheiro); a app Windows
/// liga aqui o DPAPI (CurrentUser) no arranque.
/// </summary>
public static class Secret
{
    public static Func<string, string> Protect { get; set; } = s => s;
    public static Func<string, string> Unprotect { get; set; } = s => s;
}

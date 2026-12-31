using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pine3LightControl.Core;
using Pine3LightControl.Core.HomeAssistant;
using Pine3LightControl.Core.Lights;
using Pine3LightControl.Core.PcRgb;
using Xunit;

/// <summary>Gráfica e memórias publicadas no Home Assistant (integração sp110e 0.3.0).</summary>
public sealed class HaPcShareTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pine3-share-" + Guid.NewGuid().ToString("N"));
    public HaPcShareTests() => AppPaths.DataDir = _dir;
    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private sealed class CountingHid : IHidLink
    {
        public readonly ConcurrentQueue<byte[]> Writes = new();
        public void Write(byte[] report) => Writes.Enqueue(report);
        public byte[]? Read(int timeoutMs) => null;
        public void Dispose() { }
    }

    private static async Task Until(Func<bool> cond)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!cond())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    private static LightHub Hub(FakeHomeAssistant ha, bool share = true)
    {
        var c = new AppConfig();
        c.HomeAssistant.Url = ha.Url;
        c.HomeAssistant.Token = FakeHomeAssistant.Token;
        c.HomeAssistant.SharePcLights = share;
        var hub = new LightHub(c);
        hub.PcShare.StateDelay = TimeSpan.FromMilliseconds(20);
        hub.PcShare.RetryDelay = TimeSpan.FromMilliseconds(50);
        hub.Ha.Backoff = new[] { TimeSpan.FromMilliseconds(20) };
        return hub;
    }

    private static string Type(JsonObject m) => m["type"]!.GetValue<string>();

    [Fact]
    public async Task Publishes_the_card_and_obeys_commands()
    {
        await using var ha = new FakeHomeAssistant();
        await using var hub = Hub(ha);
        var hid = new CountingHid();
        var gpu = new RadeonLedLight(hid, Cmr6000.Pid6000);
        hub.SetPcLights(new ILight[] { gpu });
        await hub.StartAsync();
        await Until(() => hub.PcShare.Status.StartsWith("Almost there"));

        Assert.True(ha.PcMessages.TryDequeue(out var hello));
        Assert.Equal("PC", hello["name"]!.GetValue<string>());
        var l = Assert.Single(hello["lights"]!.AsArray())!;
        Assert.Equal("pc:gpu", l["id"]!.GetValue<string>());
        Assert.Equal(3, l["effects"]!.AsArray().Count);
        Assert.Equal("Static", l["state"]!["effect"]!.GetValue<string>());
        Assert.Empty(hid.Writes);   // ligar ao HA não mexe no hardware

        await ha.PushPc("""{"event":"added"}""");
        await Until(() => hub.PcShare.Status == "Available in Home Assistant");
        await ha.PushPc("""{"event":"command","light":"pc:gpu","on":true,"brightness":128,"color":[0,0,255],"effect":"Breathing"}""");
        await Until(() => gpu.Effect == 1);
        Assert.Equal(new RgbColor(0, 0, 255), gpu.Color);
        Assert.Equal(128, gpu.Brightness);
        await Until(() => !hid.Writes.IsEmpty);

        // O estado volta para o HA, agrupado
        await Until(() => ha.PcMessages.Any(m => Type(m) == "sp110e/pc/state"));
        var st = ha.PcMessages.Last(m => Type(m) == "sp110e/pc/state")["state"]!;
        Assert.Equal(128, st["brightness"]!.GetValue<int>());
        Assert.Equal(255, st["color"]![2]!.GetValue<int>());

        await ha.PushPc("""{"event":"command","light":"pc:gpu","on":false}""");
        await Until(() => !gpu.IsOn);
        // Comandos para luzes desconhecidas ou incompletos: ignorados
        await ha.PushPc("""{"event":"command","light":"pc:mouse","on":true}""");
        await ha.PushPc("""{"event":"command","light":"pc:gpu"}""");
        await Task.Delay(50);
        Assert.False(gpu.IsOn);
        await gpu.WhenSent();
    }

    [Fact]
    public async Task Off_by_default_and_can_be_turned_off_again()
    {
        Assert.False(new AppConfig().HomeAssistant.SharePcLights);
        await using var ha = new FakeHomeAssistant();
        await using var hub = Hub(ha, share: false);
        hub.SetPcLights(new ILight[] { new RadeonLedLight(new CountingHid(), Cmr6000.Pid6000) });
        await hub.StartAsync();
        await Until(() => hub.Ha.State == HaConnectionState.Connected);
        await Task.Delay(100);
        Assert.Empty(ha.PcMessages);

        hub.SetPcShare(true, " Office ");
        await Until(() => ha.PcMessages.Any(m => Type(m) == "sp110e/pc/connect"));
        Assert.Equal("Office", ha.PcMessages.First()["name"]!.GetValue<string>());
        await Until(() => hub.PcShare.Status.StartsWith("Almost there"));
        hub.SetPcShare(false, "Office");
        await Until(() => ha.PcMessages.Any(m => Type(m) == "unsubscribe_events"));
        await Until(() => hub.PcShare.Status == "Off");
    }

    [Fact]
    public async Task Retries_until_the_integration_exists_and_reconnects()
    {
        await using var ha = new FakeHomeAssistant { HasPcIntegration = false };
        await using var hub = Hub(ha);
        hub.SetPcLights(new ILight[] { new RadeonLedLight(new CountingHid(), Cmr6000.Pid6000) });
        await hub.StartAsync();
        await Until(() => hub.PcShare.Status.Contains("0.3.0"));
        ha.HasPcIntegration = true;
        await Until(() => ha.PcMessages.Count(m => Type(m) == "sp110e/pc/connect") == 1);
        await Until(() => hub.PcShare.Status.StartsWith("Almost there"));

        // Voltar a detetar as mesmas luzes (ex.: ligar o teclado) não repete a ligação
        hub.SetPcLights(hub.PcLights.ToArray());
        await Task.Delay(100);
        Assert.Equal(1, ha.PcMessages.Count(m => Type(m) == "sp110e/pc/connect"));

        ha.DropClient();   // o HA reiniciou
        await Until(() => ha.PcMessages.Count(m => Type(m) == "sp110e/pc/connect") == 2);
    }

    [Fact]
    public void Own_lights_are_not_listed_as_home_assistant_entities()
    {
        HaEntity E(string attrs) => new("light.pc_radeon_logo", "on", JsonDocument.Parse(attrs).RootElement);
        Assert.False(E("""{"pine3_pc":"PC"}""").IsSupported);
        Assert.True(E("{}").IsSupported);
    }
}

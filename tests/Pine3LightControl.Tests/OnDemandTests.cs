using Pine3LightControl.Core;
using Pine3LightControl.Core.Lights;
using Pine3LightControl.Core.PcRgb;
using Pine3LightControl.Core.Scenes;
using Xunit;

public class OnDemandTests
{
    private sealed class CountingHid : IHidLink
    {
        public int Writes;
        public bool Disposed;
        public void Write(byte[] report) => Writes++;
        public byte[]? Read(int timeoutMs) => new byte[65];
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task Opens_only_to_send_and_closes_when_idle()
    {
        var opened = new List<CountingHid>();
        using var link = new OnDemandHid(() => { var h = new CountingHid(); opened.Add(h); return h; },
            TimeSpan.FromMilliseconds(100), "Test");
        Assert.False(link.IsOpen);                       // criar não abre nada
        Assert.Empty(opened);

        link.Write(new byte[65]);
        link.Write(new byte[65]);
        Assert.True(link.IsOpen);
        Assert.Single(opened);                           // os envios seguidos usam a mesma ligação

        await WaitUntil(() => !link.IsOpen);
        Assert.True(opened[0].Disposed);                 // fechou sozinho

        link.Write(new byte[65]);                        // volta a abrir quando é preciso
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public void Unavailable_device_fails_the_send_without_throwing_on_reads()
    {
        using var hid = new OnDemandHid(() => null, TimeSpan.FromSeconds(1), "Test");
        Assert.Throws<IOException>(() => hid.Write(new byte[65]));
        Assert.Null(hid.Read(10));
        using var bus = new OnDemandSmbus(() => null, TimeSpan.FromSeconds(1), "Test");
        Assert.Equal(-1, bus.ReadByteData(0x58, 0x43));
        Assert.Equal(-1, bus.WriteBlockData(0x58, 0x31, new byte[] { 1, 2 }));
    }

    [Fact]
    public async Task Ram_light_on_demand_writes_through_a_bus_that_closes_afterwards()
    {
        var fake = new FakeSmbus();
        fake.Modules[0x58] = FakeSmbus.Vengeance();
        var modules = CorsairDram.Detect(fake, null, _ => { });
        int opens = 0;
        using var bus = new OnDemandSmbus(() => { opens++; return new NonDisposing(fake); }, TimeSpan.FromMilliseconds(100), "RAM");
        using var ram = new CorsairRamLight(bus, modules);
        Assert.Equal(0, opens);
        ram.SetColor(new RgbColor(255, 0, 0));
        await ram.WhenSent();
        Assert.Equal(1, opens);
        Assert.Equal(new byte[] { 255, 0, 0 }, fake.Modules[0x58].Blocks.Last().Data[1..4]);
        await WaitUntil(() => !bus.IsOpen);
    }

    [Fact]
    public void Hub_presets_gpu_and_memory_without_sending_unless_kept_connected()
    {
        AppPaths.DataDir = Path.Combine(Path.GetTempPath(), "p3lc-test-" + Guid.NewGuid());
        var cfg = new AppConfig();
        cfg.PcRgb.LastState["pc:gpu"] = new SceneLightState { LightId = "pc:gpu", On = true, Brightness = 200, Color = "#00FF00", Effect = "Breathing" };
        var hub = new LightHub(cfg);

        var hid = new CountingHid();
        var gpu = new RadeonLedLight(hid, Cmr6000.Pid6000);
        hub.SetPcLights(new ILight[] { gpu });
        Assert.Equal(0, hid.Writes);                     // a pedido: nada enviado ao arrancar
        Assert.Equal(new RgbColor(0, 255, 0), gpu.Color);
        Assert.Equal(1, gpu.Effect);
        Assert.Equal(200, gpu.Brightness);

        cfg.PcRgb.KeepConnected = true;                  // sempre ligada: repõe enviando
        var hid2 = new CountingHid();
        var gpu2 = new RadeonLedLight(hid2, Cmr6000.Pid6000);
        hub.SetPcLights(new ILight[] { gpu2 });
        gpu2.WhenSent().Wait();
        Assert.True(hid2.Writes > 0);
    }

    private sealed class NonDisposing(ISmbus inner) : ISmbus
    {
        public int ReadByteData(byte a, byte c) => inner.ReadByteData(a, c);
        public int WriteByteData(byte a, byte c, byte v) => inner.WriteByteData(a, c, v);
        public int WriteWordData(byte a, byte c, ushort v) => inner.WriteWordData(a, c, v);
        public int WriteBlockData(byte a, byte c, ReadOnlySpan<byte> d) => inner.WriteBlockData(a, c, d);
        public void Dispose() { }
    }

    private static async Task WaitUntil(Func<bool> cond)
    {
        for (int i = 0; i < 100 && !cond(); i++) await Task.Delay(20);
        Assert.True(cond());
    }
}

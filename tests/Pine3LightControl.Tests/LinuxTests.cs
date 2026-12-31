using Pine3LightControl.Core;
using Pine3LightControl.Core.PcRgb;
using Pine3LightControl.Core.PcRgb.Linux;
using Xunit;

/// <summary>Deteção em Linux com um sysfs falso (hidraw e i2c) e ficheiros da sessão.</summary>
public sealed class LinuxTests : IDisposable
{
    private readonly string _sys = Path.Combine(Path.GetTempPath(), "pine3-sysfs-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_sys)) Directory.Delete(_sys, true); }

    // Raw HID do VIA: página 0xFF60, usage 0x61, 64 bytes para cada lado, sem report ID
    private static readonly byte[] ViaDesc = Convert.FromHexString(
        "0660FF0961A101" + "0962150026FF0095407508" + "8102" + "0963150026FF0095407508" + "9102" + "C0");
    // Teclado normal: LEDs (5 bits + 3 de enchimento) como saída
    private static readonly byte[] KeyboardDesc = Convert.FromHexString(
        "05010906A101" + "050719E029E71500250175019508" + "8102" + "0508190129059505" + "9102" + "95017503" + "9101" + "C0");
    // Recetor Logitech: HID++ curto (0x10, 6 bytes), longo (0x11, 19) e DJ (0x21, 31)
    private static readonly byte[] LogitechDesc = Convert.FromHexString(
        "0600FF0901A1018510950675081500" + "26FF000901" + "8100" + "0901" + "9100" + "C0" +
        "0600FF0902A1018511951375081500" + "26FF000902" + "8100" + "0902" + "9100" + "C0" +
        "0600FF0904A1018521951F75081500" + "26FF000904" + "8100" + "0904" + "9100" + "C0");
    private static readonly byte[] CmrDesc = Convert.FromHexString(
        "0600FF0901A101" + "0902150026FF0075089540" + "8102" + "0903150026FF0075089540" + "9102" + "C0");

    private void AddHid(int n, string id, int iface, byte[] desc)
    {
        var dir = Path.Combine(_sys, $"class/hidraw/hidraw{n}/device");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "uevent"),
            $"DRIVER=hid-generic\nHID_ID=0003:{id}\nHID_NAME=Test=1\nHID_PHYS=usb-0000:00:14.0-9.{n}/input{iface}\nHID_UNIQ=\n");
        File.WriteAllBytes(Path.Combine(dir, "report_descriptor"), desc);
    }

    private void AddI2c(int n, string name)
    {
        var dir = Path.Combine(_sys, $"bus/i2c/devices/i2c-{n}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "name"), name + "\n");
    }

    [Fact]
    public void DescriptorSizesDependOnTheReportId()
    {
        var d = HidReportDescriptor.Parse(LogitechDesc);
        Assert.True(d.UsesReportIds);
        Assert.Equal(7, d.OutputLength(0x10));
        Assert.Equal(20, d.OutputLength(0x11));
        Assert.Equal(32, d.OutputLength(0x21));
        Assert.Equal(0, d.OutputLength(0x00));
        // O relatório longo sai com 20 bytes, não com os 32 do maior
        Assert.Equal(20, d.Frame(LogitechHidpp.Request(1, 0, 1)).Length);
        Assert.Throws<IOException>(() => d.Frame(new byte[] { 0x55, 1 }));
    }

    [Fact]
    public void DescriptorWithoutReportIdsPadsTheViaReport()
    {
        var d = HidReportDescriptor.Parse(ViaDesc);
        Assert.False(d.UsesReportIds);
        Assert.True(d.HasUsage(0xFF60, 0x61));
        Assert.Single(d.Usages);
        var f = d.Frame(Via.Report(1, 2, 3));
        Assert.Equal(65, f.Length);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 0 }, f[..5]);
        Assert.Equal(2, HidReportDescriptor.Parse(KeyboardDesc).MaxOutputLength);
    }

    [Fact]
    public void TruncatedDescriptorDoesNotThrow()
    {
        for (int n = 0; n < LogitechDesc.Length; n++) HidReportDescriptor.Parse(LogitechDesc.AsSpan(0, n));
        HidReportDescriptor.Parse(new byte[] { 0xFE });
        HidReportDescriptor.Parse(new byte[] { 0xFE, 0xFF, 0x00 });
    }

    [Fact]
    public void FindsOnlyTheKnownDevicesAndInterfaces()
    {
        AddHid(0, "00002516:0000014D", 0, CmrDesc);
        AddHid(1, "00002516:0000014D", 1, CmrDesc);
        AddHid(2, "0000046D:0000C539", 0, KeyboardDesc);
        AddHid(3, "0000046D:0000C539", 2, LogitechDesc);
        AddHid(4, "000028E9:000031C6", 0, KeyboardDesc);
        AddHid(10, "000028E9:000031C6", 1, ViaDesc);
        AddHid(11, "00001234:00005678", 1, CmrDesc);
        AddHid(12, "00002516:00000051", 1, CmrDesc);      // outro produto Cooler Master
        Directory.CreateDirectory(Path.Combine(_sys, "class/hidraw/hidraw13"));   // a desaparecer

        var all = SysfsDevices.HidRaw(_sys);
        Assert.Equal(8, all.Count);
        Assert.Equal("/dev/hidraw1", Assert.Single(all, d => d.IsRadeonLed).DevicePath);
        Assert.Equal("/dev/hidraw3", Assert.Single(all, d => d.IsLogitechReceiver).DevicePath);
        Assert.Equal("/dev/hidraw10", Assert.Single(all, d => d.IsDuckyCandidate).DevicePath);
        Assert.Empty(SysfsDevices.HidRaw(Path.Combine(_sys, "nada")));
    }

    /// <summary>O sysfs verdadeiro anuncia 4096 bytes para ficheiros mais curtos (0.8.0 não detetava nada).</summary>
    [Fact]
    public void ReadsRealSysfsFilesShorterThanTheirDeclaredSize()
    {
        const string mtu = "/sys/class/net/lo/mtu";
        if (!File.Exists(mtu)) return;   // Windows
        Assert.True(new FileInfo(mtu).Length > 10);
        Assert.Equal(File.ReadAllText(mtu), System.Text.Encoding.ASCII.GetString(SysfsDevices.ReadBytes(mtu)));
    }

    [Fact]
    public void OnlyTheIntelSmbusIsAccepted()
    {
        AddI2c(0, "AMDGPU DM i2c hw bus 0");
        AddI2c(1, "Synopsys DesignWare I2C adapter");
        Assert.Null(SysfsDevices.IntelSmbus(_sys));
        AddI2c(12, "SMBus I801 adapter at efa0");
        Assert.Equal("/dev/i2c-12", SysfsDevices.IntelSmbus(_sys));
        Assert.Null(SysfsDevices.IntelSmbus(Path.Combine(_sys, "nada")));
    }

    [Fact]
    public void AutostartQuotesThePath()
    {
        Assert.Equal("\"/opt/a b/app\"", DesktopEntry.QuoteExec("/opt/a b/app"));
        Assert.Equal(@"""/x/100%%\\$a\\\\b""", DesktopEntry.QuoteExec(@"/x/100%$a\b"));
        Assert.Contains("\nExec=\"/opt/app\" --minimized\n", DesktopEntry.Autostart("/opt/app").ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ConfigIsPrivateOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_sys, "private.json");
        Directory.CreateDirectory(_sys);
        File.WriteAllText(path, "antigo");   // 0644
        AppConfig.WritePrivate(path, "novo");
        Assert.Equal("novo", File.ReadAllText(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }
}

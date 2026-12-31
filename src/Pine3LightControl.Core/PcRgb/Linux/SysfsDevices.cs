using System.Globalization;

namespace Pine3LightControl.Core.PcRgb.Linux;

/// <summary>Um /dev/hidrawN, descrito pelo sysfs (não é preciso abri-lo para o identificar).</summary>
public sealed record HidRawDevice(string DevicePath, ushort Vid, ushort Pid, int Interface, HidReportDescriptor Descriptor)
{
    /// <summary>Descrição curta para o log.</summary>
    public override string ToString() =>
        $"{DevicePath} if={Interface} out={Descriptor.MaxOutputLength} usages={string.Join(",", Descriptor.Usages.Select(u => u.ToString("X8")))}";

    // ── Os mesmos dispositivos que a versão Windows aceita ──

    /// <summary>Controlador do LED das Radeon RX 6000 de referência (interface HID 1).</summary>
    public bool IsRadeonLed => Vid == Cmr6000.Vid && Pid is Cmr6000.Pid6000 or Cmr6000.Pid6900 && Interface == 1;

    /// <summary>Recetor LIGHTSPEED: a interface com os relatórios HID++ longos (0x11, 20 bytes).</summary>
    public bool IsLogitechReceiver => Vid == LogitechHidpp.Vid && Pid == LogitechHidpp.ReceiverPid &&
        Descriptor.OutputLength(LogitechHidpp.LongReport) == LogitechHidpp.LongLen;

    /// <summary>Interface raw HID declarada pelo VIA.</summary>
    public bool IsVia => Descriptor.HasUsage(0xFF60, 0x61);

    /// <summary>Teclado Ducky com fio, numa interface onde o VIA pode responder.</summary>
    public bool IsDuckyCandidate => Vid == DuckyOkM.Vid && Pid == DuckyOkM.Pid &&
        (IsVia || Descriptor.MaxOutputLength is 33 or 65);

    public bool IsDuckyDongle => Vid == DuckyOkM.DongleVid && Pid == DuckyOkM.DonglePid;
}

/// <summary>Procura dispositivos no sysfs. A raiz pode ser outra (testes).</summary>
public static class SysfsDevices
{
    public static List<HidRawDevice> HidRaw(string sys = "/sys")
    {
        var list = new List<HidRawDevice>();
        foreach (var dir in Dirs(Path.Combine(sys, "class/hidraw")))
        {
            try
            {
                // HID_ID=0003:00002516:0000014D   HID_PHYS=usb-0000:00:14.0-9/input1
                var ev = File.ReadAllLines(Path.Combine(dir, "device/uevent"))
                    .Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
                var id = ev["HID_ID"].Split(':');
                var phys = ev.GetValueOrDefault("HID_PHYS", "");
                int at = phys.LastIndexOf("/input", StringComparison.Ordinal);
                int iface = at >= 0 && int.TryParse(phys[(at + 6)..], out var n) ? n : -1;
                list.Add(new HidRawDevice("/dev/" + Path.GetFileName(dir),
                    (ushort)uint.Parse(id[1], NumberStyles.HexNumber), (ushort)uint.Parse(id[2], NumberStyles.HexNumber),
                    iface, HidReportDescriptor.Parse(ReadBytes(Path.Combine(dir, "device/report_descriptor")))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or KeyNotFoundException
                                          or FormatException or IndexOutOfRangeException or OverflowException or ArgumentException)
            {
                Log.Write($"[HID] {Path.GetFileName(dir)} ignorado: {e.Message}");
            }
        }
        return list.OrderBy(d => d.DevicePath.Length).ThenBy(d => d.DevicePath, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Lê um ficheiro do sysfs até ao fim. Não usar File.ReadAllBytes: o sysfs anuncia um
    /// tamanho fixo (4096) maior do que o conteúdo e o .NET lança EndOfStreamException.
    /// </summary>
    public static byte[] ReadBytes(string path)
    {
        using var f = File.OpenRead(path);
        using var m = new MemoryStream();
        f.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>
    /// O /dev/i2c-N do SMBus Intel (i801), ou null. Só este: as placas gráficas e os
    /// monitores também têm barramentos i2c, e nesses a app nunca pode mexer.
    /// </summary>
    public static string? IntelSmbus(string sys = "/sys")
    {
        foreach (var dir in Dirs(Path.Combine(sys, "bus/i2c/devices"), "i2c-*").OrderBy(d => d.Length).ThenBy(d => d, StringComparer.Ordinal))
        {
            try
            {
                if (File.ReadAllText(Path.Combine(dir, "name")).StartsWith("SMBus I801 adapter", StringComparison.Ordinal))
                    return "/dev/" + Path.GetFileName(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static string[] Dirs(string path, string pattern = "*") =>
        Directory.Exists(path) ? Directory.GetDirectories(path, pattern) : Array.Empty<string>();
}

namespace Pine3LightControl.Core.PcRgb.Linux;

/// <summary>
/// O essencial de um descritor de relatórios HID (USB HID 1.11, 6.2.2): usages das
/// coleções de aplicação e tamanho dos relatórios por report ID. Em Linux um hidraw é a
/// interface inteira (no Windows cada coleção é um dispositivo à parte), por isso o
/// tamanho a escrever depende do report ID e não do dispositivo.
/// </summary>
public sealed class HidReportDescriptor
{
    private readonly Dictionary<byte, int> _outBits = new();
    private readonly HashSet<uint> _usages = new();

    /// <summary>Os relatórios levam report ID (senão o byte 0 é sempre 0).</summary>
    public bool UsesReportIds { get; private set; }

    /// <summary>Usages (página &lt;&lt; 16 | usage) das coleções de aplicação.</summary>
    public IReadOnlyCollection<uint> Usages => _usages;

    public bool HasUsage(ushort page, ushort usage) => _usages.Contains(((uint)page << 16) | usage);

    /// <summary>Tamanho do relatório de saída, já com o byte do report ID (0 = não existe).</summary>
    public int OutputLength(byte reportId) =>
        _outBits.TryGetValue(reportId, out var bits) && bits > 0 ? (bits + 7) / 8 + 1 : 0;

    public int MaxOutputLength => _outBits.Keys.Select(OutputLength).DefaultIfEmpty(0).Max();

    /// <summary>Relatório com o tamanho exato que o dispositivo declara para esse report ID.</summary>
    public byte[] Frame(byte[] report)
    {
        int len = report.Length > 0 ? OutputLength(report[0]) : 0;
        if (len == 0) throw new IOException($"the device has no output report 0x{(report.Length > 0 ? report[0] : 0):X2}");
        if (report.Length == len) return report;
        var b = new byte[len];
        Array.Copy(report, b, Math.Min(report.Length, len));
        return b;
    }

    public static HidReportDescriptor Parse(ReadOnlySpan<byte> d)
    {
        var r = new HidReportDescriptor();
        var stack = new Stack<(uint Page, uint Size, uint Count, byte Id)>();
        (uint Page, uint Size, uint Count, byte Id) g = default;
        uint? usage = null;
        for (int i = 0; i < d.Length;)
        {
            byte prefix = d[i++];
            if (prefix == 0xFE)   // item longo: tamanho no byte seguinte
            {
                if (i >= d.Length) break;
                i += 2 + d[i];
                continue;
            }
            int n = (prefix & 3) == 3 ? 4 : prefix & 3;
            if (i + n > d.Length) break;
            uint v = 0;
            for (int k = 0; k < n; k++) v |= (uint)d[i + k] << (8 * k);
            i += n;
            switch (prefix & 0xFC)
            {
                case 0x04: g.Page = v; break;
                case 0x74: g.Size = v; break;
                case 0x94: g.Count = v; break;
                case 0x84: g.Id = (byte)v; r.UsesReportIds = true; break;
                case 0xA4: stack.Push(g); break;
                case 0xB4: if (stack.Count > 0) g = stack.Pop(); break;
                case 0x08: usage ??= n == 4 ? v : (g.Page << 16) | v; break;
                case 0xA0:
                    if (v == 0x01 && usage is { } u) r._usages.Add(u);
                    usage = null;
                    break;
                case 0x90:
                    r._outBits[g.Id] = r._outBits.GetValueOrDefault(g.Id) + (int)(g.Size * g.Count);
                    usage = null;
                    break;
                case 0x80 or 0xB0 or 0xC0: usage = null; break;
            }
        }
        return r;
    }
}

namespace Pine3LightControl.Core.PcRgb;

/// <summary>
/// Ligação a um dispositivo que só fica aberta enquanto é usada: abre no primeiro
/// envio e fecha ao fim de <c>idle</c> sem uso. Para a gráfica e as memórias não
/// ficarem com o canal USB / o SMBus (PawnIO) abertos enquanto se joga.
/// </summary>
public sealed class OnDemand<T> : IDisposable where T : class, IDisposable
{
    private readonly Func<T?> _open;
    private readonly TimeSpan _idle;
    private readonly string _tag;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private T? _device;
    private bool _disposed;

    public OnDemand(Func<T?> open, TimeSpan idle, string tag)
    {
        _open = open;
        _idle = idle;
        _tag = tag;
        _timer = new Timer(_ => Close("inativo"));
    }

    /// <summary>Está aberto agora (para testes e diagnóstico).</summary>
    public bool IsOpen
    {
        get { lock (_gate) return _device is not null; }
    }

    /// <summary>Abre se preciso, corre a ação e volta a contar o tempo até fechar.</summary>
    public TR Use<TR>(Func<T, TR> action, Func<TR> whenUnavailable)
    {
        lock (_gate)
        {
            if (_disposed) return whenUnavailable();
            if (_device is null)
            {
                _device = _open();
                if (_device is null) return whenUnavailable();
                Log.Write($"[{_tag}] ligado");
            }
            try { return action(_device); }
            finally { _timer.Change(_idle, Timeout.InfiniteTimeSpan); }
        }
    }

    private void Close(string why)
    {
        lock (_gate)
        {
            if (_device is null) return;
            try { _device.Dispose(); } catch { }
            _device = null;
            Log.Write($"[{_tag}] desligado ({why})");
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _timer.Dispose();
        Close("app a sair");
    }
}

/// <summary>HID aberto só quando há algo a enviar.</summary>
public sealed class OnDemandHid : IHidLink
{
    private readonly OnDemand<IHidLink> _link;

    public OnDemandHid(Func<IHidLink?> open, TimeSpan idle, string tag) =>
        _link = new OnDemand<IHidLink>(open, idle, tag);

    public bool IsOpen => _link.IsOpen;

    public void Write(byte[] report) =>
        _link.Use(h => { h.Write(report); return true; },
            () => throw new IOException("device not available (unplugged, or another RGB app is using it?)"));

    public byte[]? Read(int timeoutMs) => _link.Use(h => h.Read(timeoutMs), () => null);

    public void Dispose() => _link.Dispose();
}

/// <summary>SMBus aberto só quando há algo a enviar (cada transação continua a usar o mutex global).</summary>
public sealed class OnDemandSmbus : ISmbus
{
    private readonly OnDemand<ISmbus> _bus;

    public OnDemandSmbus(Func<ISmbus?> open, TimeSpan idle, string tag) =>
        _bus = new OnDemand<ISmbus>(open, idle, tag);

    public bool IsOpen => _bus.IsOpen;

    public int ReadByteData(byte addr, byte command) => _bus.Use(b => b.ReadByteData(addr, command), () => -1);
    public int WriteByteData(byte addr, byte command, byte value) => _bus.Use(b => b.WriteByteData(addr, command, value), () => -1);
    public int WriteWordData(byte addr, byte command, ushort value) => _bus.Use(b => b.WriteWordData(addr, command, value), () => -1);

    public int WriteBlockData(byte addr, byte command, ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();   // o span não pode entrar na lambda
        return _bus.Use(b => b.WriteBlockData(addr, command, copy), () => -1);
    }

    public void Dispose() => _bus.Dispose();
}

/// <summary>
/// Luz cujo estado pode ser posto na app sem enviar nada ao dispositivo (para mostrar a
/// última cor ao arrancar sem tocar no hardware).
/// </summary>
public interface IPresettable
{
    void Preset(bool on, int brightness, Lights.RgbColor color, int effect);
}

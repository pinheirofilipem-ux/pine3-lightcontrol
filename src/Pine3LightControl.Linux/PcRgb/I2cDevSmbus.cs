using System.Runtime.InteropServices;
using Pine3LightControl.Core;
using Pine3LightControl.Core.PcRgb;
using Pine3LightControl.Core.PcRgb.Linux;

namespace Pine3LightControl.PcRgb;

/// <summary>
/// SMBus Intel (i801) pelo i2c-dev do kernel (linux/i2c-dev.h, ioctl I2C_SMBUS). O próprio
/// kernel serializa as transações com os outros programas. Usa I2C_SLAVE e nunca
/// I2C_SLAVE_FORCE: um endereço que já tenha um driver é recusado.
/// </summary>
internal sealed unsafe class I2cDevSmbus : ISmbus
{
    private const uint I2cSlave = 0x0703, I2cSmbus = 0x0720;
    private const byte SmbusRead = 1, SmbusWrite = 0;
    private const int SizeByteData = 2, SizeWordData = 3, SizeBlockData = 5;
    private const int DataSize = 34;   // union i2c_smbus_data

    [StructLayout(LayoutKind.Sequential)]
    private struct IoctlData { public byte ReadWrite, Command; public uint Size; public byte* Data; }

    private readonly object _gate = new();
    private int _fd;

    private I2cDevSmbus(int fd) => _fd = fd;

    public static I2cDevSmbus? Open(out string problem)
    {
        problem = "";
        var path = SysfsDevices.IntelSmbus();
        if (path is null)
        {
            problem = "no Intel SMBus controller (i801) found";
            return null;
        }
        int fd = Native.Open(path, Native.ORdWr | Native.OCloExec);
        if (fd >= 0) return new I2cDevSmbus(fd);
        int err = Marshal.GetLastPInvokeError();
        problem = err switch
        {
            Native.ENoEnt => "the i2c-dev kernel module isn't loaded (run enable-memory.sh, see the README)",
            Native.EAcces or Native.EPerm => $"no permission to open {path} (run enable-memory.sh, see the README)",
            _ => $"could not open {path}: {Native.Error(err)}",
        };
        Log.Write($"[SMBus] {problem}");
        return null;
    }

    private int Xfer(byte addr, byte readWrite, byte command, int size, byte* data)
    {
        lock (_gate)
        {
            if (_fd < 0 || Native.Ioctl(_fd, I2cSlave, (nint)addr) < 0) return -1;
            var d = new IoctlData { ReadWrite = readWrite, Command = command, Size = (uint)size, Data = data };
            return Native.Ioctl(_fd, I2cSmbus, &d) < 0 ? -1 : 0;
        }
    }

    public int ReadByteData(byte addr, byte command)
    {
        byte* d = stackalloc byte[DataSize];
        return Xfer(addr, SmbusRead, command, SizeByteData, d) == 0 ? d[0] : -1;
    }

    public int WriteByteData(byte addr, byte command, byte value)
    {
        byte* d = stackalloc byte[DataSize];
        d[0] = value;
        return Xfer(addr, SmbusWrite, command, SizeByteData, d);
    }

    public int WriteWordData(byte addr, byte command, ushort value)
    {
        byte* d = stackalloc byte[DataSize];
        *(ushort*)d = value;   // __u16 na ordem da máquina (little-endian em x86, onde há i801)
        return Xfer(addr, SmbusWrite, command, SizeWordData, d);
    }

    public int WriteBlockData(byte addr, byte command, ReadOnlySpan<byte> data)
    {
        byte* d = stackalloc byte[DataSize];
        int n = Math.Min(data.Length, 32);
        d[0] = (byte)n;
        data[..n].CopyTo(new Span<byte>(d + 1, 32));
        return Xfer(addr, SmbusWrite, command, SizeBlockData, d);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_fd >= 0) Native.Close(_fd);
            _fd = -1;
        }
    }
}

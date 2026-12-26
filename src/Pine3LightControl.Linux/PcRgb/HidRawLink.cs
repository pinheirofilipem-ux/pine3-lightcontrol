using System.Diagnostics;
using System.Runtime.InteropServices;
using Pine3LightControl.Core;
using Pine3LightControl.Core.PcRgb;
using Pine3LightControl.Core.PcRgb.Linux;

namespace Pine3LightControl.PcRgb;

/// <summary>
/// Dispositivo HID por /dev/hidrawN. Os relatórios têm o mesmo formato que no Windows:
/// o byte 0 é sempre o report ID (0 quando o dispositivo não os usa).
/// </summary>
internal sealed unsafe class HidRawLink : IHidLink
{
    private readonly HidReportDescriptor _desc;
    private readonly object _gate = new();
    private int _fd;

    private HidRawLink(int fd, HidReportDescriptor desc)
    {
        _fd = fd;
        _desc = desc;
    }

    public static HidRawLink? Open(HidRawDevice d, out string problem)
    {
        problem = "";
        int fd = Native.Open(d.DevicePath, Native.ORdWr | Native.ONonBlock | Native.OCloExec);
        if (fd >= 0) return new HidRawLink(fd, d.Descriptor);
        int err = Marshal.GetLastPInvokeError();
        problem = err is Native.EAcces or Native.EPerm
            ? $"no permission to open {d.DevicePath} (install the udev rules, then unplug it or restart)"
            : $"could not open {d.DevicePath}: {Native.Error(err)}";
        Log.Write($"[HID] {problem}");
        return null;
    }

    public void Write(byte[] report)
    {
        var b = _desc.Frame(report);
        lock (_gate)
        {
            if (_fd < 0) throw new ObjectDisposedException(nameof(HidRawLink));
            fixed (byte* p = b)
            {
                nint n;
                int err = 0;
                do
                {
                    n = Native.Write(_fd, p, b.Length);
                    if (n < 0) err = Marshal.GetLastPInvokeError();
                } while (n < 0 && err == Native.EIntr);
                if (n < 0) throw new IOException($"HID write failed: {Native.Error(err)}");
                if (n != b.Length) throw new IOException($"HID write incomplete ({n} of {b.Length} bytes)");
            }
        }
    }

    public byte[]? Read(int timeoutMs)
    {
        var buf = new byte[4097];
        int offset = _desc.UsesReportIds ? 0 : 1;   // sem report IDs o kernel não manda o byte 0
        var clock = Stopwatch.StartNew();
        lock (_gate)
        {
            while (_fd >= 0)
            {
                int left = Math.Max(0, timeoutMs - (int)clock.ElapsedMilliseconds);
                var pfd = new Native.PollFd { Fd = _fd, Events = Native.PollIn };
                int r = Native.Poll(&pfd, 1, left);
                if (r < 0 && Marshal.GetLastPInvokeError() == Native.EIntr) continue;
                if (r <= 0 || (pfd.Revents & Native.PollIn) == 0) return null;
                fixed (byte* p = buf)
                {
                    nint n = Native.Read(_fd, p + offset, buf.Length - offset);
                    if (n > 0) return buf[..((int)n + offset)];
                    if (n < 0 && Marshal.GetLastPInvokeError() is Native.EIntr or Native.EAgain) continue;
                    return null;
                }
            }
        }
        return null;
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

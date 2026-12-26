using System.Runtime.InteropServices;

namespace Pine3LightControl.PcRgb;

/// <summary>Chamadas à libc para os dispositivos /dev/hidrawN e /dev/i2c-N.</summary>
internal static unsafe partial class Native
{
    public const int ORdWr = 2, ONonBlock = 0x800, OCloExec = 0x80000;
    public const short PollIn = 1, PollErr = 8, PollHup = 16;
    public const int EIntr = 4, EAgain = 11, EAcces = 13, EPerm = 1, EBusy = 16, ENoEnt = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events, Revents; }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "close")]
    public static partial int Close(int fd);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int fd, byte* buf, nint count);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int fd, byte* buf, nint count);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollFd* fds, nuint n, int timeoutMs);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, nint arg);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, void* arg);

    public static string Error(int errno) => Marshal.GetPInvokeErrorMessage(errno);
}

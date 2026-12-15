using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AprsStation.Core.Position;

/// <summary>Fabrica REAL de puerto GPS (Win32 directo, sin paquetes): abre el COM con acceso exclusivo (sin comparticion), 8N1 sin control de flujo, lectura con tiempo de espera de ~0,2 s y NUNCA escribe.
/// En esta etapa NADA la instancia (la aplicacion y las pruebas usan <see cref="SimulatedGpsPortFactory"/>); no se probo con hardware.</summary>
public sealed class Win32GpsPortFactory : IGpsPortFactory
{
    public bool IsSimulated => false;
    public IGpsPort OpenExclusive(string portName, int baud) => Win32GpsPort.Open(portName, baud);
}

internal sealed class Win32GpsPort : IGpsPort
{
    private const uint GENERIC_READ = 0x80000000, OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct DCB
    {
        public uint DCBlength, BaudRate, Flags; public ushort wReserved, XonLim, XoffLim;
        public byte ByteSize, Parity, StopBits, XonChar, XoffChar, ErrorChar, EofChar, EvtChar; public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COMMTIMEOUTS { public uint ReadIntervalTimeout, ReadTotalTimeoutMultiplier, ReadTotalTimeoutConstant, WriteTotalTimeoutMultiplier, WriteTotalTimeoutConstant; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetCommState(SafeFileHandle h, ref DCB dcb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetCommState(SafeFileHandle h, ref DCB dcb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetCommTimeouts(SafeFileHandle h, ref COMMTIMEOUTS t);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(SafeFileHandle h, byte[] buf, uint count, out uint read, IntPtr overlapped);

    private SafeFileHandle? _h;
    private Win32GpsPort(SafeFileHandle h) { _h = h; }

    internal static Win32GpsPort Open(string portName, int baud)
    {
        AprsStation.Core.Safety.Isolation.RequireNoDevice("puerto GPS " + portName);
        var h = CreateFileW(@"\\.\" + portName, GENERIC_READ, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);          // solo lectura, share = 0: exclusivo
        if (h.IsInvalid) { var e = Marshal.GetLastWin32Error(); h.Dispose(); throw new IOException($"CreateFile fallo (codigo {e}): {new Win32Exception(e).Message}"); }
        try
        {
            var dcb = new DCB { DCBlength = (uint)Marshal.SizeOf<DCB>() };
            if (!GetCommState(h, ref dcb)) throw new IOException("GetCommState fallo (codigo " + Marshal.GetLastWin32Error() + ")");
            dcb.BaudRate = (uint)baud; dcb.ByteSize = 8; dcb.Parity = 0; dcb.StopBits = 0;                                 // 8N1
            dcb.Flags = (dcb.Flags | 1u) & ~((1u << 2) | (1u << 3) | (1u << 8) | (1u << 9));                              // binario; sin control de flujo CTS/DSR ni XON/XOFF
            if (!SetCommState(h, ref dcb)) throw new IOException("SetCommState fallo (codigo " + Marshal.GetLastWin32Error() + ")");
            var to = new COMMTIMEOUTS { ReadIntervalTimeout = 50, ReadTotalTimeoutMultiplier = 0, ReadTotalTimeoutConstant = 200, WriteTotalTimeoutMultiplier = 0, WriteTotalTimeoutConstant = 0 };
            if (!SetCommTimeouts(h, ref to)) throw new IOException("SetCommTimeouts fallo (codigo " + Marshal.GetLastWin32Error() + ")");
        }
        catch { h.Dispose(); throw; }
        return new Win32GpsPort(h);
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var h = _h ?? throw new ObjectDisposedException(nameof(Win32GpsPort));
        var tmp = offset == 0 ? buffer : new byte[count];
        if (!ReadFile(h, tmp, (uint)count, out var n, IntPtr.Zero)) throw new IOException("ReadFile fallo (codigo " + Marshal.GetLastWin32Error() + "): el puerto se perdio");
        if (!ReferenceEquals(tmp, buffer) && n > 0) Buffer.BlockCopy(tmp, 0, buffer, offset, (int)n);
        return (int)n;
    }

    public void Dispose() { var h = _h; _h = null; h?.Dispose(); }
}

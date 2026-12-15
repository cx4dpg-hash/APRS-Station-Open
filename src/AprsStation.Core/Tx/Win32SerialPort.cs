using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AprsStation.Core.Tx;

/// <summary>Fabrica REAL de puerto de control serie (Win32 directo, sin paquetes). En esta etapa NADA la instancia: la aplicacion y las pruebas usan
/// <see cref="SimulatedSerialPortFactory"/>. Abre con acceso exclusivo (sin comparticion) y desactiva el control automatico de RTS/DTR del controlador.</summary>
public sealed class Win32SerialPortFactory : ISerialControlPortFactory
{
    public bool IsSimulated => false;
    public ISerialControlPort OpenExclusive(string portName) => Win32SerialPort.Open(portName);
}

/// <summary>Acceso de pruebas al tamaño de la estructura nativa.</summary>
internal static class Win32SerialPortProbe { public static int DcbSize => Win32SerialPort.DcbSize; }

internal sealed class Win32SerialPort : ISerialControlPort
{
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, OPEN_EXISTING = 3;
    private const uint SETRTS = 3, CLRRTS = 4, SETDTR = 5, CLRDTR = 6;
    private const uint IOCTL_SERIAL_GET_DTRRTS = 0x001B0078;           // bit 0 = DTR, bit 1 = RTS (estado que mantiene el CONTROLADOR)

    [StructLayout(LayoutKind.Sequential)]
    private struct DCB
    {
        public uint DCBlength, BaudRate, Flags; public ushort wReserved, XonLim, XoffLim;
        public byte ByteSize, Parity, StopBits, XonChar, XoffChar, ErrorChar, EofChar, EvtChar; public ushort wReserved1;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetCommState(SafeFileHandle h, ref DCB dcb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetCommState(SafeFileHandle h, ref DCB dcb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool EscapeCommFunction(SafeFileHandle h, uint func);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetCommModemStatus(SafeFileHandle h, out uint status);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, out uint outBuf, uint outSize, out uint returned, IntPtr overlapped);

    internal static int DcbSize => Marshal.SizeOf<DCB>();

    private SafeFileHandle? _h;
    private Win32SerialPort(SafeFileHandle h) { _h = h; }

    internal static Win32SerialPort Open(string portName)
    {
        AprsStation.Core.Safety.Isolation.RequireNoDevice("puerto serie / PTT " + portName);
        var h = CreateFileW(@"\\.\" + portName, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);   // share = 0: exclusivo
        if (h.IsInvalid) { var e = Marshal.GetLastWin32Error(); h.Dispose(); throw new IOException($"CreateFile falló (código {e}): {new Win32Exception(e).Message}"); }
        try
        {
            var dcb = new DCB { DCBlength = (uint)Marshal.SizeOf<DCB>() };
            if (!GetCommState(h, ref dcb)) throw new IOException("GetCommState falló (código " + Marshal.GetLastWin32Error() + ")");
            dcb.Flags &= ~((3u << 4) | (3u << 12));                     // fDtrControl = fRtsControl = DISABLE: el controlador no las maneja por su cuenta
            if (!SetCommState(h, ref dcb)) throw new IOException("SetCommState falló (código " + Marshal.GetLastWin32Error() + ")");
        }
        catch { h.Dispose(); throw; }
        return new Win32SerialPort(h);
    }

    public void SetLine(PttLineKind line, bool high)
    {
        var h = _h ?? throw new ObjectDisposedException(nameof(Win32SerialPort));
        uint f = line == PttLineKind.Rts ? (high ? SETRTS : CLRRTS) : (high ? SETDTR : CLRDTR);
        if (!EscapeCommFunction(h, f)) throw new IOException("EscapeCommFunction falló (código " + Marshal.GetLastWin32Error() + ")");
    }

    public bool? DriverLevel(PttLineKind line)
    {
        var h = _h ?? throw new ObjectDisposedException(nameof(Win32SerialPort));
        if (!DeviceIoControl(h, IOCTL_SERIAL_GET_DTRRTS, IntPtr.Zero, 0, out var v, 4, out var n, IntPtr.Zero) || n < 4) return null;   // el controlador no lo permite
        return (v & (line == PttLineKind.Rts ? 2u : 1u)) != 0;
    }

    public bool IsAlive() => _h is { IsInvalid: false, IsClosed: false } h && GetCommModemStatus(h, out _);

    public void Dispose()
    {
        var h = _h; _h = null; if (h == null) return;
        h.Dispose();                       // no se tocan las lineas aqui: ya las dejo inactivas SerialPttLine (con polaridad invertida, "bajar" seria ACTIVAR)
    }
}

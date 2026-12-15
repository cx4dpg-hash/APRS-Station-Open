using System.Runtime.InteropServices;

namespace AprsStation.Core.Tx;

/// <summary>Fabrica REAL de salida WinMM (P/Invoke a winmm.dll, la misma ruta que probo el piloto P1). Abre el dispositivo en <c>Open</c>:
/// en esta etapa NINGUN codigo de la aplicacion la usa ni las pruebas la llaman con un indice valido.</summary>
public sealed class WinMmWaveOutFactory : IWaveOutFactory
{
    public bool IsSimulated => false;
    public IWaveOut Open(int deviceIndex, int sampleRate, int channels) => WinMmWaveOut.Open(deviceIndex, sampleRate, channels);
}

/// <summary>Acceso de pruebas a los tamaños de las estructuras nativas.</summary>
internal static class WinMmWaveOutProbe
{
    public static int FormatSize => WinMmWaveOut.FormatSize;
    public static int HeaderSize => WinMmWaveOut.HeaderSize;
}

internal sealed class WinMmWaveOut : IWaveOut
{
    private const uint WHDR_DONE = 1;
    private const uint MMSYSERR_BADDEVICEID = 2, MMSYSERR_INVALHANDLE = 5, MMSYSERR_NODRIVER = 6;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }

    [DllImport("winmm.dll")] private static extern uint waveOutOpen(out IntPtr h, uint dev, ref WAVEFORMATEX f, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] private static extern uint waveOutClose(IntPtr h);
    [DllImport("winmm.dll")] private static extern uint waveOutGetID(IntPtr h, out uint id);

    internal static int FormatSize => Marshal.SizeOf<WAVEFORMATEX>();
    internal static int HeaderSize => Marshal.SizeOf<WAVEHDR>();
    private static readonly int FlagsOffset = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags));

    private IntPtr _h, _hdr, _data; private bool _prepared, _written;

    private WinMmWaveOut(IntPtr h) { _h = h; }

    internal static WinMmWaveOut Open(int deviceIndex, int sampleRate, int channels)
    {
        AprsStation.Core.Safety.Isolation.RequireNoDevice("salida de audio");
        if (deviceIndex < 0 || sampleRate < 8000 || channels is < 1 or > 2) throw new WaveOutException("Parámetros de apertura inválidos.");
        var f = new WAVEFORMATEX
        {
            wFormatTag = 1, nChannels = (ushort)channels, nSamplesPerSec = (uint)sampleRate, wBitsPerSample = 16,
            nBlockAlign = (ushort)(channels * 2), nAvgBytesPerSec = (uint)(sampleRate * channels * 2),
        };
        var rc = waveOutOpen(out var h, (uint)deviceIndex, ref f, IntPtr.Zero, IntPtr.Zero, 0);
        if (rc != 0) throw Fail("waveOutOpen", rc);
        return new WinMmWaveOut(h);
    }

    public void Write(short[] interleaved)
    {
        if (_h == IntPtr.Zero) throw new WaveOutException("Dispositivo cerrado.");
        if (_written) throw new InvalidOperationException("Solo se admite un bloque por apertura.");
        int bytes = interleaved.Length * 2;
        _data = Marshal.AllocHGlobal(bytes); Marshal.Copy(interleaved, 0, _data, interleaved.Length);
        _hdr = Marshal.AllocHGlobal(HeaderSize);
        Marshal.StructureToPtr(new WAVEHDR { lpData = _data, dwBufferLength = (uint)bytes }, _hdr, false);
        var rc = waveOutPrepareHeader(_h, _hdr, (uint)HeaderSize);
        if (rc != 0) throw Fail("waveOutPrepareHeader", rc);
        _prepared = true;
        rc = waveOutWrite(_h, _hdr, (uint)HeaderSize);
        if (rc != 0) throw Fail("waveOutWrite", rc);
        _written = true;
    }

    public bool IsDone()
    {
        if (_h == IntPtr.Zero) throw new WaveOutException("Dispositivo cerrado.");
        var rc = waveOutGetID(_h, out _);                       // consulta barata: falla si el controlador o el dispositivo desaparecieron
        if (rc != 0) throw Fail("dispositivo perdido (waveOutGetID)", rc, forceLost: true);
        return _written && (((uint)Marshal.ReadInt32(_hdr, FlagsOffset)) & WHDR_DONE) != 0;
    }

    public void Reset()
    {
        if (_h == IntPtr.Zero) return;
        var rc = waveOutReset(_h);
        if (rc != 0) throw Fail("waveOutReset", rc);
    }

    public void Close()
    {
        if (_h == IntPtr.Zero && _data == IntPtr.Zero) return;
        uint rcUn = 0, rcCl = 0;
        if (_h != IntPtr.Zero)
        {
            if (_prepared) rcUn = waveOutUnprepareHeader(_h, _hdr, (uint)HeaderSize);
            _prepared = false;
            rcCl = waveOutClose(_h); _h = IntPtr.Zero;
        }
        if (_hdr != IntPtr.Zero) { Marshal.FreeHGlobal(_hdr); _hdr = IntPtr.Zero; }
        if (_data != IntPtr.Zero) { Marshal.FreeHGlobal(_data); _data = IntPtr.Zero; }
        if (rcUn != 0) throw Fail("waveOutUnprepareHeader", rcUn);
        if (rcCl != 0) throw Fail("waveOutClose", rcCl);
    }

    private static WaveOutException Fail(string what, uint rc, bool forceLost = false) =>
        new($"{what} falló (código {rc}).", rc, forceLost || rc is MMSYSERR_BADDEVICEID or MMSYSERR_INVALHANDLE or MMSYSERR_NODRIVER);
}

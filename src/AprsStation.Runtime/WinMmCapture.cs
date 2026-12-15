using System.Runtime.InteropServices;
using AprsStation.Core.Safety;

namespace AprsStation.Runtime;

/// <summary>Captura de una entrada de audio de Windows por WinMM (WASAPI usa su equivalente WinMM) a 48 kHz y 16 bit, con 1 o 2 canales INTERCALADOS: abrir los dos canales de un dispositivo estereo es lo que permite
/// elegir uno (en mono decide Windows). Solo captura: no reproduce ni guarda. Si el dispositivo falla o deja de entregar, se reintenta cada pocos segundos. No admite el aislamiento de pruebas.</summary>
public sealed class WinMmCapture : IDisposable
{
    private const int Rate = 48000, Frames = 480, Buffers = 50;     // trozos de 10 ms; 0,5 s de margen
    private const uint Done = 1;

    [StructLayout(LayoutKind.Sequential)] private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Header { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }

    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr h, uint device, ref Format f, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr h);

    private readonly Func<int?> _device; private readonly int _channels; private readonly Action<short[], int> _sink; private readonly Action<string, string>? _log; private readonly Thread _th; private volatile bool _stop;

    /// <param name="device">Indice WinMM de la entrada ELEGIDA, resuelto en cada apertura (null = no disponible).</param>
    /// <param name="sink">Recibe (muestras intercaladas, tramas) en el hilo de captura; el arreglo se reutiliza.</param>
    public WinMmCapture(Func<int?> device, int channels, Action<short[], int> sink, Action<string, string>? log = null)
    {
        Isolation.RequireNoDevice("captura de audio real");
        if (channels is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(channels));
        _device = device; _channels = channels; _sink = sink; _log = log;
        _th = new Thread(Loop) { IsBackground = true, Name = "rx-captura-winmm" }; _th.Start();
    }

    private void Loop()
    {
        string last = "";
        while (!_stop)
        {
            string why;
            try { why = Capture(); }
            catch (Exception e) when (!_stop) { why = e.Message; }
            if (_stop) return;
            if (why != last) { last = why; _log?.Invoke("warn", "Entrada de audio de Windows: " + why + ". Se reintenta."); }
            for (int i = 0; i < 30 && !_stop; i++) Thread.Sleep(100);
        }
    }

    /// <summary>Captura hasta que se pida parar o falle; devuelve el motivo del fallo.</summary>
    private string Capture()
    {
        if (_device() is not int index || index < 0) return "la entrada elegida no está disponible";
        int bytes = Frames * 2 * _channels;
        var f = new Format { Tag = 1, Channels = (ushort)_channels, Rate = Rate, BytesPerSecond = (uint)(Rate * 2 * _channels), Align = (ushort)(2 * _channels), Bits = 16 };
        int rc = waveInOpen(out var h, (uint)index, ref f, IntPtr.Zero, IntPtr.Zero, 0);
        if (rc != 0) return $"no se pudo abrir la entrada (código WinMM {rc})";
        int size = Marshal.SizeOf<Header>(); var headers = new IntPtr[Buffers]; var data = new IntPtr[Buffers]; var chunk = new short[Frames * _channels];
        try
        {
            for (int i = 0; i < Buffers; i++)
            {
                data[i] = Marshal.AllocHGlobal(bytes); headers[i] = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(new Header { Data = data[i], Length = (uint)bytes }, headers[i], false);
                if (waveInPrepareHeader(h, headers[i], size) != 0 || waveInAddBuffer(h, headers[i], size) != 0) return "no se pudieron preparar los búferes";
            }
            if (waveInStart(h) != 0) return "no se pudo iniciar la captura";
            int k = 0; var lastData = DateTime.UtcNow;
            while (!_stop)
            {
                var hd = Marshal.PtrToStructure<Header>(headers[k]);
                if ((hd.Flags & Done) == 0)
                {
                    if ((DateTime.UtcNow - lastData).TotalSeconds > 2) return "la entrada dejó de entregar audio";
                    Thread.Sleep(3); continue;
                }
                int n = (int)hd.Recorded / (2 * _channels);
                if (n > 0) { Marshal.Copy(data[k], chunk, 0, n * _channels); _sink(chunk, n); lastData = DateTime.UtcNow; }
                if (waveInAddBuffer(h, headers[k], size) != 0) return "la entrada rechazó un búfer (¿dispositivo desconectado?)";
                k = (k + 1) % Buffers;
            }
            return "";
        }
        finally
        {
            waveInReset(h);
            for (int i = 0; i < Buffers; i++) { if (headers[i] != IntPtr.Zero) { waveInUnprepareHeader(h, headers[i], size); Marshal.FreeHGlobal(headers[i]); } if (data[i] != IntPtr.Zero) Marshal.FreeHGlobal(data[i]); }
            waveInClose(h);
        }
    }

    public void Dispose() { _stop = true; _th.Join(3000); }
}

using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AprsStation.Core.Safety;
using AprsStation.Core.Tx;

namespace AprsStation.Runtime;

/// <summary>Solo pruebas aisladas: sustituye la captura real. Recibe el numero de canales pedido y el sumidero (muestras intercaladas, tramas).</summary>
public delegate IDisposable WindowsCaptureSource(int channels, Action<short[], int> sink);

/// <summary>Entrada de audio de Windows (WinMM / WASAPI) como alimentador de Dire Wolf, igual que el puente ASIO: UNA sola captura del dispositivo, se toma el canal ELEGIDO y las mismas muestras van a Dire Wolf
/// (UDP de bucle local, s16le mono) y al detector de portadora. Un solo decodificador. Aprobado por el propietario el 30/11/2026 para poder elegir el canal.</summary>
internal sealed class WinMmFeeder : IAudioFeeder
{
    private readonly int _port, _channels, _channel; private readonly Func<int?> _device; private readonly RxAudioObserver _observer; private readonly WindowsCaptureSource? _simulated;
    private IDisposable? _capture; private UdpClient? _udp; private long _chunks, _lastTicks, _sendErrors; private volatile bool _said;
    private readonly short[] _mono = new short[4096];

    public WinMmFeeder(int udpPort, int channels, int channel, Func<int?> device, RxAudioObserver observer, WindowsCaptureSource? simulated = null)
    { _port = udpPort; _channels = channels; _channel = channel; _device = device; _observer = observer; _simulated = simulated; }

    public string Name => "entrada de Windows";
    public string? Problem { get; private set; }
    public Action<string, string>? Log { get; set; }
    public Func<long>? AudioProgress { get; set; }
    public string? LastStats => null;
    /// <summary>Trozos entregados.</summary>
    public long Chunks => Interlocked.Read(ref _chunks);
    private bool Fresh => _capture != null && Interlocked.Read(ref _lastTicks) is var t && t != 0 && (DateTime.UtcNow - new DateTime(t, DateTimeKind.Utc)).TotalSeconds < 3;
    public bool Running => Fresh;
    public string Health => _capture == null ? "Detenida" : Fresh ? "Capturando" : Chunks == 0 ? "Iniciando la entrada de Windows…" : "Recuperando la entrada de Windows: no entrega audio";

    public string? Preflight()
    {
        if (_channels is < 1 or > 2 || _channel < 0 || _channel >= _channels) return $"canal {_channel + 1} no disponible en un dispositivo de {_channels} canales.";
        if (Isolation.Active != (_simulated != null)) return Isolation.Active ? "en pruebas aisladas no se abre un dispositivo de audio real." : "la captura simulada solo se admite en pruebas aisladas.";
        try { using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, _port)); } catch (SocketException) { return $"el puerto UDP {_port} ya está en uso: use otro."; }
        return null;
    }

    public void Start()
    {
        _udp = new UdpClient(); _udp.Connect(IPAddress.Loopback, _port);
        _capture = _simulated != null ? _simulated(_channels, Deliver) : new WinMmCapture(_device, _channels, Deliver, (l, t) => Log?.Invoke(l, t));
        Log?.Invoke("info", $"Entrada de Windows en marcha: canal {_channel + 1} de {_channels}, 48000 Hz -> udp://127.0.0.1:{_port}");
    }

    private void Deliver(short[] interleaved, int frames)
    {
        var udp = _udp; if (udp == null) return;
        for (int at = 0; at < frames; at += _mono.Length)
        {
            int n = Math.Min(_mono.Length, frames - at);
            for (int i = 0; i < n; i++) _mono[i] = interleaved[(at + i) * _channels + _channel];
            var bytes = MemoryMarshal.AsBytes(_mono.AsSpan(0, n)).ToArray();
            try { udp.Send(bytes, bytes.Length); }                                   // primero Dire Wolf, como el puente ASIO
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { Interlocked.Increment(ref _sendErrors); }
            _observer.Offer(_mono.AsSpan(0, n), 48000);
            Interlocked.Increment(ref _chunks);
        }
        Interlocked.Exchange(ref _lastTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>La captura se recupera sola; el motor sigue (APRS-IS, Dire Wolf) con el audio en «Recuperando».</summary>
    public bool Poll()
    {
        if (!Fresh && Chunks > 0 && !_said) { _said = true; Log?.Invoke("warn", "La entrada de Windows dejó de entregar audio; se reintenta."); }
        else if (Fresh && _said) { _said = false; Log?.Invoke("info", "La entrada de Windows volvió a entregar audio."); }
        return true;
    }

    public void Stop() { var c = _capture; _capture = null; c?.Dispose(); var u = _udp; _udp = null; u?.Dispose(); }
    public string Summary() => $"{Name}: trozos={Chunks} errores de envio={Interlocked.Read(ref _sendErrors)}";
    public void Dispose() { try { Stop(); } catch (Exception) { } }
}

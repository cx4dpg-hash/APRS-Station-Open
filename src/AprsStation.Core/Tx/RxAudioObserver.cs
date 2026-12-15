using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace AprsStation.Core.Tx;

public sealed record RxObserverOptions
{
    public int MaxChunkSamples { get; init; } = 4096;
    /// <summary>Trozos que caben en la cola (256 muestras ≈ 5,3 ms cada uno → 128 ≈ 0,7 s). Si se llena, se descarta: nunca se espera.</summary>
    public int Capacity { get; init; } = 128;
    /// <summary>Compara las muestras recibidas con las esperadas por reloj; desviaciones mayores se tratan como perdida de callbacks.</summary>
    public bool CheckRate { get; init; } = true;
    public double RateWindowSeconds { get; init; } = 2;
    public double RateTolerance { get; init; } = 0.10;
    public TimeSpan HoldOff { get; init; } = TimeSpan.FromSeconds(2);
}

internal delegate void FedHook(ReadOnlySpan<short> samples);

/// <summary>Gancho de diagnostico: recibe cada trozo YA entregado al detector (hilo del observador). No debe bloquear.</summary>
public delegate void RxAudioTap(ReadOnlySpan<short> samples);

/// <summary>Salida de observacion: recibe una COPIA del audio RX y la entrega al detector en su propio hilo. <c>Offer</c> no bloquea nunca
/// (cola circular preasignada de un productor y un consumidor, sin bloqueos, sin asignaciones): si el detector no da abasto se descarta el trozo, se cuenta y el
/// detector pasa a Desconocido. No guarda audio y no puede alterar lo que se envia a Dire Wolf.</summary>
public sealed class RxAudioObserver : IDisposable
{
    private readonly ChannelActivityDetector _det; private readonly IClock _clock; private readonly RxObserverOptions _o;
    private readonly short[][] _slot; private readonly int[] _len, _rate;
    private long _head, _tail; private int _gap; private long _offered, _dropped, _invalid, _fed;
    private Thread? _th; private volatile bool _stop;
    private DateTimeOffset _winStart; private long _winSamples; private int _winRate = 48000;
    internal FedHook? OnFed;
    public RxAudioTap? Tap { get; set; }
    /// <summary>Detector de portadora que recibe la misma copia, en el mismo hilo. Asignar antes de <see cref="Start"/>.</summary>
    public CarrierDetector? Carrier { get; set; }

    public RxAudioObserver(ChannelActivityDetector detector, IClock? clock = null, RxObserverOptions? options = null)
    {
        _det = detector; _clock = clock ?? new SystemClock(); _o = options ?? new RxObserverOptions();
        _slot = new short[_o.Capacity][]; for (int i = 0; i < _slot.Length; i++) _slot[i] = new short[_o.MaxChunkSamples];
        _len = new int[_o.Capacity]; _rate = new int[_o.Capacity];
    }

    public long Offered => Interlocked.Read(ref _offered);
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Invalid => Interlocked.Read(ref _invalid);
    public long FedSamples => Interlocked.Read(ref _fed);

    public void Start()
    {
        if (_th != null) return;
        _winStart = _clock.UtcNow;
        _th = new Thread(Loop) { IsBackground = true, Name = "rx-observer" }; _th.Start();
    }

    /// <summary>Copia el trozo a la cola. Devuelve false si se descarto. Un solo hilo productor (el emisor del puente). Nunca bloquea.</summary>
    public bool Offer(ReadOnlySpan<short> samples, int sampleRate)
    {
        if (samples.Length == 0 || samples.Length > _o.MaxChunkSamples) { Interlocked.Increment(ref _invalid); return false; }
        long h = Volatile.Read(ref _head), t = Volatile.Read(ref _tail);
        if (h - t >= _slot.Length) { Interlocked.Increment(ref _dropped); Volatile.Write(ref _gap, 1); return false; }
        int i = (int)(h % _slot.Length); samples.CopyTo(_slot[i]); _len[i] = samples.Length; _rate[i] = sampleRate;
        Volatile.Write(ref _head, h + 1); Interlocked.Increment(ref _offered);
        return true;
    }

    /// <summary>PCM de 16 bit little-endian mono (como lo envia el puente).</summary>
    public bool Offer(ReadOnlySpan<byte> pcm16le, int sampleRate)
    {
        if ((pcm16le.Length & 1) != 0) { Interlocked.Increment(ref _invalid); return false; }
        return Offer(MemoryMarshal.Cast<byte, short>(pcm16le), sampleRate);
    }

    /// <summary>El origen avisa de una discontinuidad (p. ej. salto de numero de secuencia).</summary>
    public void ReportGap() => Volatile.Write(ref _gap, 1);

    private void Loop()
    {
        while (!_stop)
        {
            try
            {
                if (Interlocked.Exchange(ref _gap, 0) == 1) { _det.NotifyGap("pérdida de datos entre el puente y el detector", _o.HoldOff); Carrier?.NotifyGap(); }
                long t = Volatile.Read(ref _tail);
                if (t < Volatile.Read(ref _head))
                {
                    int i = (int)(t % _slot.Length); var span = _slot[i].AsSpan(0, _len[i]); _winRate = _rate[i];
                    Carrier?.Feed(span, _rate[i]);
                    _det.Feed(span, _rate[i]); Interlocked.Add(ref _fed, span.Length); _winSamples += span.Length;
                    OnFed?.Invoke(span);
                    Tap?.Invoke(span);
                    Volatile.Write(ref _tail, t + 1);
                }
                else Thread.Sleep(2);
                CheckRate();
            }
            catch (Exception) when (!_stop) { _det.NotifyGap("error interno del observador", _o.HoldOff); }
        }
    }

    private void CheckRate()
    {
        var now = _clock.UtcNow; double el = (now - _winStart).TotalSeconds;
        if (el < _o.RateWindowSeconds) return;
        if (_o.CheckRate && _winSamples > 0)
        {
            double expected = el * _winRate;
            if (Math.Abs(_winSamples - expected) > _o.RateTolerance * expected) _det.NotifyGap($"ritmo de audio {_winSamples / el:0} Hz en lugar de {_winRate} Hz", _o.HoldOff);
        }
        _winStart = now; _winSamples = 0;
    }

    public void Dispose() { _stop = true; _th?.Join(1000); }
}

/// <summary>Receptor UDP de la copia de observacion que enviaria el puente (solo bucle local 127.0.0.1). Datagrama: 'APO1' + secuencia uint32 LE + PCM 16 bit LE mono.
/// Un salto de secuencia se informa como perdida de datos. Es un puerto distinto del de Dire Wolf: no puede alterar su entrada.</summary>
public sealed class RxAudioUdpListener : IDisposable
{
    private readonly RxAudioObserver _obs; private readonly UdpClient _sock; private Thread? _th; private volatile bool _stop;
    private uint _next; private bool _haveSeq;
    public RxAudioUdpListener(RxAudioObserver observer, int port = 0) { _obs = observer; _sock = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)); _sock.Client.ReceiveTimeout = 200; }
    public int Port => ((IPEndPoint)_sock.Client.LocalEndPoint!).Port;
    public long Datagrams { get; private set; }

    public void Start() { _th = new Thread(Loop) { IsBackground = true, Name = "rx-observer-udp" }; _th.Start(); }

    private void Loop()
    {
        var ep = new IPEndPoint(IPAddress.Any, 0);
        while (!_stop)
        {
            byte[] d;
            try { d = _sock.Receive(ref ep); } catch (SocketException) { continue; } catch (ObjectDisposedException) { return; }
            if (!IPAddress.IsLoopback(ep.Address) || d.Length < 10 || d[0] != (byte)'A' || d[1] != (byte)'P' || d[2] != (byte)'O' || d[3] != (byte)'1') continue;
            uint seq = BitConverter.ToUInt32(d, 4); Datagrams++;
            if (_haveSeq && seq != _next) _obs.ReportGap();
            _haveSeq = true; _next = seq + 1;
            _obs.Offer(d.AsSpan(8), 48000);
        }
    }

    public void Dispose() { _stop = true; try { _sock.Close(); } catch (Exception) { } _th?.Join(1000); }
}

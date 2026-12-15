using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

public enum ChannelState { Clear, Busy, Unknown }
public enum PttReadback { Unsupported, Asserted, Released }

/// <summary>Destino del audio. Hoy solo existe la version simulada: no hay reproduccion real.</summary>
public interface IAudioSink
{
    bool IsSimulated { get; }
    /// <summary>Empieza a reproducir el audio en el destino que indica <paramref name="output"/> (extremo de salida del perfil AUTORIZADO).</summary>
    void Begin(AfskAudio audio, AudioEndpoint output, DateTimeOffset now);
    bool IsFinished(DateTimeOffset now);
    void Abort();
}

/// <summary>Linea de PTT: la simulada (pruebas) y <see cref="SerialPttLine"/> (RTS/DTR; en esta etapa solo con puertos simulados).</summary>
public interface IPttLine
{
    bool IsSimulated { get; }
    /// <summary>Que clase de prueba aporta <see cref="ReadBack"/>. Solo <see cref="PttConfirmation.Electrical"/> permite hablar de liberacion fisica.</summary>
    PttConfirmation Confirmation { get; }
    void Assert();
    void Release();
    PttReadback ReadBack();
}

/// <summary>Estado del canal para CSMA. Cualquier valor distinto de <see cref="ChannelState.Clear"/> impide transmitir.
/// Implementaciones: <see cref="ScriptedChannelMonitor"/> (pruebas) y <see cref="ChannelActivityDetector"/> (audio RX; sin validar con RF en vivo).</summary>
public interface IChannelMonitor
{
    bool IsSimulated { get; }
    /// <summary>true solo cuando la fiabilidad del detector se demostro con RF en vivo. Un monitor real que no lo sea no se acepta para TX real.</summary>
    bool ValidatedForLiveRf { get; }
    ChannelState State { get; }
}

/// <summary>Estado del canal SIN la espera de silencio, para las retransmisiones del digipeater: ocupado mientras haya portadora (DCD), «desconocido» si no hay deteccion real (no se retransmite a ciegas).</summary>
public interface IImmediateChannel { ChannelState ImmediateState { get; } string ImmediateReason { get; } }

/// <summary>Registro ordenado de eventos de los simuladores (para comprobar la secuencia en pruebas).</summary>
public sealed class TxEventLog
{
    private readonly List<string> _e = new();
    public void Add(string e) { lock (_e) _e.Add(e); }
    public IReadOnlyList<string> Events { get { lock (_e) return _e.ToList(); } }
}

public sealed class SimulatedAudioSink : IAudioSink
{
    private readonly TxEventLog? _log; private DateTimeOffset? _end;
    public SimulatedAudioSink(TxEventLog? log = null) { _log = log; }
    public bool IsSimulated => true;
    public bool Playing => _end != null;
    public int Begins { get; private set; }
    public int Aborts { get; private set; }
    public bool FailOnBegin { get; set; }
    public void Begin(AfskAudio audio, AudioEndpoint output, DateTimeOffset now)
    {
        if (FailOnBegin) throw new InvalidOperationException("fallo simulado del destino de audio");
        Begins++; _end = now + TimeSpan.FromSeconds(audio.DurationSeconds); _log?.Add("audio:inicio");
    }
    public bool IsFinished(DateTimeOffset now)
    {
        if (_end == null) return true;
        if (now < _end) return false;
        _end = null; _log?.Add("audio:fin"); return true;      // terminado por si solo: ya no hay nada que abortar
    }
    public void Abort() { if (_end != null) { Aborts++; _end = null; _log?.Add("audio:abortado"); } }
}

public sealed class SimulatedPttLine : IPttLine
{
    private readonly TxEventLog? _log;
    public SimulatedPttLine(TxEventLog? log = null) { _log = log; }
    public bool IsSimulated => true;
    public PttConfirmation Confirmation => PttConfirmation.Simulated;
    public bool Asserted { get; private set; }
    public int Asserts { get; private set; }
    public int Releases { get; private set; }
    /// <summary>true: el «hardware» simulado ignora la liberacion (linea pegada).</summary>
    public bool StuckHigh { get; set; }
    public bool ReadBackSupported { get; set; } = true;
    public bool FailOnAssert { get; set; }
    public void Assert()
    {
        if (FailOnAssert) throw new InvalidOperationException("fallo simulado al activar el PTT");
        Asserted = true; Asserts++; _log?.Add("ptt:on");
    }
    public void Release()
    {
        Releases++; _log?.Add("ptt:off");
        if (!StuckHigh) Asserted = false;
    }
    public PttReadback ReadBack() => !ReadBackSupported ? PttReadback.Unsupported : Asserted ? PttReadback.Asserted : PttReadback.Released;
}

/// <summary>Estado de canal guionizado por la prueba. No detecta nada.</summary>
public sealed class ScriptedChannelMonitor : IChannelMonitor
{
    public bool IsSimulated => true;
    public bool ValidatedForLiveRf => false;
    public ChannelState State { get; set; } = ChannelState.Clear;
}

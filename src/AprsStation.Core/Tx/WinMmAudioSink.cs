using AprsStation.Core.Audio;
using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

public sealed class WaveOutException : Exception
{
    public WaveOutException(string message, uint code = 0, bool deviceLost = false) : base(message) { Code = code; DeviceLost = deviceLost; }
    public uint Code { get; }
    public bool DeviceLost { get; }
}

/// <summary>Un dispositivo de salida WinMM ya abierto (un solo bloque PCM de 16 bit estereo). Existe una version real (<see cref="WinMmWaveOutFactory"/>)
/// y una simulada para las pruebas.</summary>
public interface IWaveOut
{
    void Write(short[] interleaved);
    /// <summary>true cuando el bloque termino de reproducirse. Lanza <see cref="WaveOutException"/> si el dispositivo se perdio.</summary>
    bool IsDone();
    /// <summary>Detiene la reproduccion de inmediato (waveOutReset).</summary>
    void Reset();
    /// <summary>Libera cabecera y dispositivo. Idempotente.</summary>
    void Close();
}

public interface IWaveOutFactory
{
    bool IsSimulated { get; }
    /// <summary>Abre el dispositivo por su INDICE WinMM actual (el indice solo se conoce al abrir).</summary>
    IWaveOut Open(int deviceIndex, int sampleRate, int channels);
}

/// <summary>Destino de audio por WinMM. Reglas:
/// <list type="bullet">
/// <item>el dispositivo se elige por <b>id estable</b> del perfil: se vuelve a resolver contra un inventario recien capturado en CADA reproduccion y solo
/// entonces se obtiene el indice WinMM; un dispositivo que solo coincide por nombre, ausente o ambiguo NO se usa;</item>
/// <item>el audio mono de gen_packets se coloca en los canales elegidos de un flujo estereo (los demas, en silencio);</item>
/// <item>la cancelacion es <c>waveOutReset</c> seguido del cierre ordenado; la perdida del dispositivo o cualquier error del sistema lanzan excepcion, que
/// la secuencia convierte en fallo (PTT liberado y controlador Bloqueado).</item>
/// </list>
/// Todas las llamadas llegan serializadas desde el controlador; no tiene hilos propios.</summary>
public sealed class WinMmAudioSink : IAudioSink
{
    private readonly IWaveOutFactory _factory; private readonly Func<AudioInventory> _inventory; private readonly TxLevelMonitor? _monitor; private IWaveOut? _wave;
    private short[]? _pcm; private int _rate; private List<int> _active = new(); private System.Diagnostics.Stopwatch? _clock;
    /// <summary>Nivel de TODAS las muestras PCM entregadas en la ultima reproduccion (medido sobre el bloque que se escribio al dispositivo, en los canales elegidos). null si no hubo ninguna.</summary>
    public PcmLevel? DeliveredLevel { get; private set; }
    public int DeliveredFrames { get; private set; }

    /// <summary>Nivel de los ultimos ~50 ms de PCM YA programado para sonar, segun el tiempo transcurrido desde que se entrego el bloque (no es una lectura del hardware). null si no esta sonando.</summary>
    public PcmLevel? LiveLevel()
    {
        var pcm = _pcm; var sw = _clock; if (pcm == null || sw == null || _wave == null) return null;
        int end = Math.Clamp((int)(sw.Elapsed.TotalSeconds * _rate), 0, pcm.Length / 2), win = Math.Max(1, _rate / 20);
        return AudioMeter.MeasureInterleaved(pcm, Math.Max(0, end - win), Math.Min(win, end), 2, _active);
    }

    /// <param name="monitor">Fuente comun del nivel de audio TX: se actualiza al empezar a sonar (con el nivel en vivo), al terminar, al abortar y ante errores, tanto en la transmision real como en las pruebas.</param>
    public WinMmAudioSink(IWaveOutFactory factory, Func<AudioInventory> inventory, TxLevelMonitor? monitor = null) { _factory = factory; _inventory = inventory; _monitor = monitor; }

    public bool IsSimulated => _factory.IsSimulated;
    public bool Playing => _wave != null;

    public void Begin(AfskAudio audio, AudioEndpoint output, DateTimeOffset now)
    {
        if (_wave != null) throw new InvalidOperationException("Ya hay una reproducción en curso.");
        try { BeginCore(audio, output); }
        catch (Exception e) { _monitor?.Set(TxAudioState.Error, "error: " + e.Message); throw; }
        _monitor?.Set(TxAudioState.Playing, "reproduciendo", DeliveredLevel, LiveLevel);
    }

    private void BeginCore(AfskAudio audio, AudioEndpoint output)
    {
        if (output.Api != AudioApi.WinMM) throw new InvalidOperationException("La salida del perfil no es WinMM.");
        var r = AudioDeviceResolver.Resolve(output, AudioDirection.Output, _inventory());
        if (r.Status != ResolveStatus.Found || r.Device?.WinMmIndex is not int index)
            throw new InvalidOperationException("Salida de audio no utilizable (se exige el id estable del dispositivo): " + r.Message);
        var sel = (output.Channels.Count == 0 ? new List<int> { 0 } : output.Channels).Distinct().ToList();
        if (sel.Any(c => c < 0 || c > 1)) throw new InvalidOperationException("La salida WinMM solo admite los canales 0 y 1 (estéreo).");

        var pcm = new short[audio.Samples.Length * 2];
        for (int i = 0; i < audio.Samples.Length; i++)
        {
            if (sel.Contains(0)) pcm[2 * i] = audio.Samples[i];
            if (sel.Contains(1)) pcm[2 * i + 1] = audio.Samples[i];
        }
        var w = _factory.Open(index, audio.SampleRate, 2);
        try { w.Write(pcm); }
        catch { try { w.Close(); } catch (WaveOutException) { } throw; }
        _wave = w; _pcm = pcm; _rate = audio.SampleRate; _active = sel; DeliveredFrames = audio.Samples.Length;
        DeliveredLevel = AudioMeter.MeasureInterleaved(pcm, 0, audio.Samples.Length, 2, sel); _clock = System.Diagnostics.Stopwatch.StartNew();
    }

    public bool IsFinished(DateTimeOffset now)
    {
        var w = _wave; if (w == null) return true;
        bool done;
        try { done = w.IsDone(); }
        catch (Exception e) { _wave = null; _pcm = null; _clock = null; try { w.Close(); } catch (WaveOutException) { } _monitor?.Set(TxAudioState.Error, "error: " + e.Message); throw; }
        if (!done) return false;
        _wave = null; _pcm = null; _clock = null; w.Close();               // terminado por si solo: cierre ordenado
        _monitor?.Set(TxAudioState.Finished, "finalizado", DeliveredLevel);
        return true;
    }

    /// <summary>waveOutReset + cierre. Idempotente. Si el reset falla se intenta cerrar igualmente y se relanza el error.</summary>
    public void Abort()
    {
        var w = _wave; if (w == null) return;
        _wave = null; _pcm = null; _clock = null;
        _monitor?.Set(TxAudioState.Cancelled, "cancelado", DeliveredLevel);
        try { w.Reset(); }
        finally { w.Close(); }
    }
}

namespace AprsStation.Core.Tx;

/// <summary>Estado del audio de salida TX: inactivo, reproduciendo, finalizado, cancelado o con error.</summary>
public enum TxAudioState { Idle, Playing, Finished, Cancelled, Error }

/// <summary>Lo que ve un vumetro TX: estado, texto, nivel EN VIVO de las muestras PCM entregadas al dispositivo (mientras suena) y nivel de TODO lo entregado en la ultima reproduccion.</summary>
public sealed record AudioMeterSnapshot(TxAudioState State, string Text, PcmLevel? Live, PcmLevel? Delivered);

/// <summary>FUENTE UNICA del nivel de audio de TX. La escribe <see cref="WinMmAudioSink"/> (el mismo sumidero que usa la transmision real del motor Y el banco de pruebas) y la leen todas las pantallas
/// (principal y «Radio y PTT»): asi el vumetro TX refleja el flujo real del motor cuando transmite, no solo las pruebas. Sin transmision esta «inactivo». No abre nada ni tiene hilos: el nivel en vivo se
/// calcula al consultarlo (<see cref="Snapshot"/>) con el proveedor que registra el sumidero mientras suena.</summary>
public sealed class TxLevelMonitor
{
    private readonly object _lk = new();
    private TxAudioState _state = TxAudioState.Idle; private string _text = "inactivo"; private PcmLevel? _delivered; private Func<PcmLevel?>? _live;
    public event Action? Changed;

    public AudioMeterSnapshot Snapshot()
    {
        Func<PcmLevel?>? live; TxAudioState st; string tx; PcmLevel? d;
        lock (_lk) { live = _live; st = _state; tx = _text; d = _delivered; }
        PcmLevel? lv = null; if (st == TxAudioState.Playing && live != null) { try { lv = live(); } catch (Exception) { } }
        return new AudioMeterSnapshot(st, tx, lv, d);
    }

    /// <param name="liveProvider">Solo con <see cref="TxAudioState.Playing"/>: calcula el nivel de lo que esta sonando ahora.</param>
    public void Set(TxAudioState state, string text, PcmLevel? delivered = null, Func<PcmLevel?>? liveProvider = null)
    {
        lock (_lk) { _state = state; _text = text; _delivered = delivered; _live = state == TxAudioState.Playing ? liveProvider : null; }
        try { Changed?.Invoke(); } catch (Exception) { }
    }
}

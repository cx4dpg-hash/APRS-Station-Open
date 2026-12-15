namespace AprsStation.Core.Tx;

/// <summary>Temporizador PROPIO de la transmision: un hilo dedicado que llama a <see cref="TxController.Tick"/> cada ~20 ms, de modo que la secuencia
/// (ranuras de 100 ms, lead, tail) no depende del temporizador de 1 s de la interfaz. No decide nada: solo da el reloj al controlador, que sigue siendo
/// la unica autoridad. Una excepcion del Tick se trata como fallo: <see cref="TxController.ReportFault"/> (Bloqueado).</summary>
public sealed class TxPump : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(20);
    private readonly TxController _c; private readonly TimeSpan _interval; private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _t;

    public TxPump(TxController controller, TimeSpan? interval = null)
    {
        _c = controller; _interval = interval ?? DefaultInterval;
        if (_interval < TimeSpan.FromMilliseconds(5) || _interval > TimeSpan.FromMilliseconds(100)) throw new ArgumentOutOfRangeException(nameof(interval), "Intervalo permitido: 5-100 ms.");
    }

    public bool Running => _t is { IsAlive: true };

    public void Start()
    {
        if (_t != null) return;
        _t = new Thread(Loop) { IsBackground = true, Name = "TxPump" };
        _t.Start();
    }

    private void Loop()
    {
        while (!_stop.Wait(_interval))
        {
            try { _c.Tick(); }
            catch (Exception e) { try { _c.ReportFault("fallo del temporizador de TX: " + e.Message); } catch (Exception) { /* nada mas que hacer: el controlador ya esta en estado seguro o inaccesible */ } }
        }
    }

    public void Stop()
    {
        _stop.Set();
        var t = _t; if (t != null && t != Thread.CurrentThread) t.Join(TimeSpan.FromSeconds(2));
    }

    public void Dispose() { Stop(); _stop.Dispose(); }
}

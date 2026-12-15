using System.Collections.Concurrent;
using System.Text;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Engine;
using AprsStation.Core.Messaging;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Storage;

public sealed record RecorderStatus(bool Available, int Queued, long Dropped, long Lost, long Written, long Errors, string? LastError, long Batches = 0);

/// <summary>Conecta el motor con <see cref="StationStore"/> SIN poder afectar a la recepcion: la recepcion solo encola (cola acotada; si se llena se descarta y se cuenta), un hilo propio agrupa y escribe en
/// transacciones (cada <see cref="StoreOptions.FlushInterval"/> o <see cref="StoreOptions.MaxBatch"/> elementos: pocas escrituras), y cualquier error (disco lleno, base bloqueada o corrupta, winsqlite3 ausente) se
/// cuenta, se registra en <see cref="Status"/> y se reintenta con espera creciente, sin lanzar nunca hacia el motor. Persiste: paquetes RX (RF y APRS-IS, con fecha UTC, origen, destino, ruta, contenido y medio),
/// estaciones, mensajes, eventos relevantes (ciclo de vida, TX/APRS-IS/balizas/errores: solo su texto) y contadores diarios. <b>No guarda ni recupera jamas autorizaciones de TX ni secretos</b>.</summary>
public sealed class StoreRecorder : IRxTap, IDisposable
{
    private sealed record Stat(long AtMs, string Key);
    private readonly string _path; private readonly IClock _clock; private readonly StoreOptions _o; private readonly string[] _redact;
    private readonly ConcurrentQueue<object> _q = new(); private readonly SemaphoreSlim _sig = new(0); private readonly Thread _t; private volatile bool _stop;
    private long _batches, _enq, _done, _dropped, _lost, _written, _errors; private volatile string? _lastError; private volatile bool _available; private int _queued;
    private StationStore? _store; private HostEventSubscription? _sub;

    private sealed record HostEventSubscription(EngineHost Host, Action<HostEvent> Handler);

    private readonly Action<StationStore>? _onOpen;

    /// <param name="onOpen">Se invoca cada vez que se abre el almacen (p. ej. para importar el historial de TX de versiones anteriores). Sus errores no afectan a la recepcion.</param>
    public StoreRecorder(string dbPath, IClock? clock = null, StoreOptions? options = null, IEnumerable<string>? redactValues = null, Action<StationStore>? onOpen = null)
    {
        _onOpen = onOpen; _path = dbPath; _clock = clock ?? new SystemClock(); _o = options ?? StoreOptions.FromDataDir(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dbPath)) ?? "");
        _redact = (redactValues ?? Array.Empty<string>()).Where(s => !string.IsNullOrEmpty(s) && s.Length >= 4).ToArray();
        _t = new Thread(Loop) { IsBackground = true, Name = "store-recorder" }; _t.Start();
    }

    /// <summary>Indicativo completo (con SSID) del perfil en marcha: se guarda con cada mensaje para no mezclar conversaciones de perfiles distintos.</summary>
    public volatile string Own = "";
    public StationStore? Store => _store;
    public RecorderStatus Status() => new(_available, Volatile.Read(ref _queued), Interlocked.Read(ref _dropped), Interlocked.Read(ref _lost), Interlocked.Read(ref _written), Interlocked.Read(ref _errors), _lastError, Interlocked.Read(ref _batches));

    /// <summary>Se engancha al motor: los paquetes por <see cref="EngineHost.RxTap"/> (todos, sin pasar por la cola de eventos que puede perder) y el resto por sus eventos.</summary>
    public void Attach(EngineHost host)
    {
        host.RxTap = this; Action<HostEvent> h = OnEvent; host.Event += h; _sub = new HostEventSubscription(host, h);
    }

    // ------------------------------------------------------------------ entradas (nunca bloquean ni lanzan)
    public void Rf(RfPacket p)
    {
        try { Enqueue(new RxRecord(p.At.ToUnixTimeMilliseconds(), "RF", p.Source, p.Destination, string.Join(",", p.Path), p.Exact?.Info ?? Encoding.Latin1.GetBytes(p.Info), p.Exact != null, p.Meta?.AudioLevel, DecoderOf(p))); Enqueue(new Stat(p.At.ToUnixTimeMilliseconds(), "rx_rf")); } catch (Exception) { Interlocked.Increment(ref _dropped); }
    }

    /// <summary>Quien decodifico una recepcion RF, solo con lo que la fuente informo: el canal de Dire Wolf (y la correccion de bits aplicada) o el TNC KISS. null = no consta.</summary>
    public static string? DecoderOf(RfPacket p)
    {
        if (p.Origin == "KISS") return "TNC KISS";
        if (p.Meta?.Channel == null) return null;
        bool fix = !string.IsNullOrEmpty(p.Meta.FixBits) && p.Meta.FixBits != "0" && p.Meta.FixBits != "NONE";
        return "Dire Wolf · canal " + p.Meta.Channel + (fix ? " · bits corregidos: " + p.Meta.FixBits : "");
    }

    private long _invLastMs;
    /// <summary>Una trama que Dire Wolf imprimio pero que NO llego a ser recepcion (linea invalida o sin volcado hexadecimal verificable). Antes se perdia en silencio (solo un contador en memoria): ahora se cuenta por dia
    /// (<c>rx_rf_invalid</c>) y queda constancia en los eventos (<c>RxInvalid</c>, como maximo una cada 10 s: el motivo y la linea original completa (hasta 720 caracteres); nunca secretos).</summary>
    public void Invalid(string reason, string? line)
    {
        try
        {
            long at = _clock.UtcNow.ToUnixTimeMilliseconds(); Enqueue(new Stat(at, "rx_rf_invalid")); long last = Interlocked.Read(ref _invLastMs);
            if (at - last >= 10000 && Interlocked.CompareExchange(ref _invLastMs, at, last) == last) Enqueue(new EventRecord(at, "RxInvalid", Redact(reason + (string.IsNullOrEmpty(line) ? "" : " · " + (line.Length > 720 ? line[..720] : line)))));
        }
        catch (Exception) { Interlocked.Increment(ref _dropped); }
    }

    public void Is(AprsIsPacket p)
    {
        try { Enqueue(new RxRecord(p.At.ToUnixTimeMilliseconds(), "IS", p.Source, p.Destination, string.Join(",", p.Path), Encoding.Latin1.GetBytes(p.Info), false)); Enqueue(new Stat(p.At.ToUnixTimeMilliseconds(), "rx_is")); } catch (Exception) { Interlocked.Increment(ref _dropped); }
    }

    /// <summary>Observacion meteorologica CWOP (FireNet): se guarda como recepcion APRS-IS (el camino «qAX,CWOP-n» la identifica) y se cuenta aparte.</summary>
    public void Wx(AprsIsPacket p)
    {
        try { Enqueue(new RxRecord(p.At.ToUnixTimeMilliseconds(), "IS", p.Source, p.Destination, string.Join(",", p.Path), Encoding.Latin1.GetBytes(p.Info), false)); Enqueue(new Stat(p.At.ToUnixTimeMilliseconds(), "rx_cwop")); } catch (Exception) { Interlocked.Increment(ref _dropped); }
    }

    private void OnEvent(HostEvent e)
    {
        try
        {
            long at = e.At.ToUnixTimeMilliseconds();
            switch (e.Kind)
            {
                case HostEventKind.Message when e.Data is MessageView m:
                    Enqueue(new MessageRecord(m.Id.ToString(), m.Direction == MessageDirection.In ? "IN" : "OUT", m.Peer.ToUpperInvariant(), m.Text, m.MsgNo, m.Transport == MessageTransport.Rf ? "RF" : "IS",
                                              m.CreatedAt.ToUnixTimeMilliseconds(), m.UpdatedAt.ToUnixTimeMilliseconds(), m.State?.ToString(), m.Attempts, m.Detail ?? "", Own));
                    break;
                case HostEventKind.Gate:
                    if (e.Data is GateDecision g) Enqueue(new Stat(at, g.Verdict == GateVerdict.Forwarded ? "rf_to_is_forwarded" : g.Duplicate ? "rf_to_is_duplicate" : "rf_to_is_rejected"));      // desde alpha4 los duplicados tienen su propio contador; antes de esa version rf_to_is_rejected los incluia (no se reescribe)
                    else if (e.Data is IsToRfDecision i) { Enqueue(new Stat(at, i.Accepted ? "is_to_rf_accepted" : "is_to_rf_rejected")); Enqueue(new EventRecord(at, "IsToRf", Redact(e.Text))); }          // cada mensaje evaluado: decision y motivo, tambien rechazado
                    break;
                case HostEventKind.GateTrace when e.Data is GateEntry ge:
                    Enqueue(ge);                                                                  // recorrido RF→APRS-IS: una instantanea por cambio de etapa; el almacen actualiza la misma fila
                    break;
                case HostEventKind.Psk when e.Data is AprsStation.Core.Reporting.PskLogEntry psk:
                    Enqueue(new EventRecord(at, AprsStation.Core.Reporting.PskLogEntry.Kind, Redact(psk.ToJson())));          // envio o error de PSK Reporter: lo necesario para el Registro y sus recepciones
                    break;
                case HostEventKind.IsTx:
                    Enqueue(new EventRecord(at, "TxIs", (e.Data as string ?? "") + "|" + Redact(e.Text)));            // emision PROPIA por APRS-IS (baliza o ACK): origen|linea enviada, tal como la acepto el cliente
                    break;
                case HostEventKind.Digipeat:
                    if (e.Data is DigiDecision d)
                    {
                        Enqueue(new Stat(at, DigiStat(d.Outcome)));
                        // Lo aceptado (y lo que rechaza el motor de TX) ya figura en el historial de TX, con la ruta recibida, la transmitida y el resultado: aqui solo los descartes propios del digipeater, sin duplicar filas
                        if (d.Outcome is not (DigiOutcome.Accepted or DigiOutcome.TxRefused)) Enqueue(new EventRecord(at, "Digi", DigiDetail(d)));
                    }
                    break;
                case HostEventKind.TxActivity when e.Data is AprsStation.Core.Tx.TxActivityEvent ta:
                    Enqueue(ta); try { _sig.Release(); } catch (SemaphoreFullException) { }       // el historial de TX se escribe sin esperar al lote: un cierre inesperado no lo pierde
                    break;
                case HostEventKind.Lifecycle or HostEventKind.Tx or HostEventKind.AprsIs or HostEventKind.Beacon or HostEventKind.Error or HostEventKind.Kiss:      // Kiss: conexion, desconexion y reconexion del TNC quedan en la base (diagnostico de la fuente RX)
                    Enqueue(new EventRecord(at, e.Kind.ToString(), Redact(e.Text)));            // solo el TEXTO del evento: la autorizacion de TX no se guarda como estado
                    break;
            }
        }
        catch (Exception) { Interlocked.Increment(ref _dropped); }
    }

    /// <summary>Contador diario de cada resultado (base de las futuras estadisticas de contribucion).</summary>
    public static string DigiStat(DigiOutcome o) => o switch
    { DigiOutcome.Accepted => "digi_repeated", DigiOutcome.Duplicate => "digi_duplicate", DigiOutcome.Excluded => "digi_excluded", DigiOutcome.RouteRejected => "digi_route_rejected", DigiOutcome.RateLimited => "digi_limited", _ => "digi_discarded" };

    /// <summary>Texto de un descarte del digipeater para el Registro, con su categoria, la ruta recibida y el motivo.</summary>
    internal string DigiDetail(DigiDecision d) => Redact(DigiText(d));
    public static string DigiText(DigiDecision d)
    {
        string rx = d.Packet.Source + ">" + d.Packet.Destination + (d.Packet.Path.Count > 0 ? "," + string.Join(",", d.Packet.Path) : "");
        string cat = d.Outcome switch { DigiOutcome.Accepted => "REPITE", DigiOutcome.Duplicate => "DUPLICADO", DigiOutcome.Excluded => "EXCLUIDO", DigiOutcome.RouteRejected => "RUTA RECHAZADA", DigiOutcome.RateLimited => "LIMITE", _ => "DESCARTA" };
        return cat + " · recibida " + rx + " · " + (d.Repeated ? "regla: " + d.Reason + " · entregada a TX: " + d.Frame + " (" + d.Ax25Bytes + " B)" : "motivo: " + d.Reason);
    }

    private string Redact(string s) { foreach (var r in _redact) s = s.Replace(r, "***", StringComparison.Ordinal); return s; }

    private void Enqueue(object item)
    {
        if (_stop) return;
        if (Volatile.Read(ref _queued) >= _o.QueueLimit) { Interlocked.Increment(ref _dropped); return; }
        Interlocked.Increment(ref _queued); Interlocked.Increment(ref _enq); _q.Enqueue(item);
        if (Volatile.Read(ref _queued) >= _o.MaxBatch && _sig.CurrentCount == 0) { try { _sig.Release(); } catch (SemaphoreFullException) { } }
    }

    // ------------------------------------------------------------------ hilo de escritura
    private void Loop()
    {
        var backoff = TimeSpan.FromSeconds(1); DateTime nextOpen = DateTime.MinValue; DateTime nextPrune = DateTime.MinValue;
        while (true)
        {
            _sig.Wait(_o.FlushInterval);
            bool stopping = _stop;
            var batch = new StoreBatch(); int taken = 0;
            while (taken < _o.MaxBatch * 4 && _q.TryDequeue(out var it))
            {
                taken++; Interlocked.Decrement(ref _queued);
                switch (it)
                {
                    case RxRecord r: batch.Rx.Add(r); break;
                    case GateEntry g: batch.Gate[(g.Run, g.Seq)] = g; break;
                    case MessageRecord m: batch.Messages[m.Id] = m; break;
                    case EventRecord ev: batch.Events.Add(ev); break;
                    case AprsStation.Core.Tx.TxActivityEvent tx: batch.Tx.Add(tx); break;
                    case Stat s: batch.Stat(s.AtMs, s.Key); break;
                }
            }
            try
            {
                if (_store == null && DateTime.UtcNow >= nextOpen)
                {
                    try { _store = StationStore.Open(_path, _o); _available = true; _lastError = null; backoff = TimeSpan.FromSeconds(1);
                          try { _onOpen?.Invoke(_store); } catch (Exception oe) { batch.Events.Add(new EventRecord(_clock.UtcNow.ToUnixTimeMilliseconds(), "Storage", "no se pudo importar el historial de TX anterior: " + oe.Message)); }
                          batch.Events.Add(new EventRecord(_clock.UtcNow.ToUnixTimeMilliseconds(), "Storage", "almacenamiento abierto; cierre anterior " + (_store.PreviousShutdownClean ? "limpio" : "NO limpio"))); }
                    catch (Exception e) { Fail(e); nextOpen = DateTime.UtcNow + backoff; backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2)); }
                }
                if (_store != null)
                {
                    if (batch.Count > 0) { _store.Apply(batch); Interlocked.Increment(ref _batches); Interlocked.Add(ref _written, batch.Rx.Count + batch.Messages.Count + batch.Events.Count + batch.Tx.Count); }
                    if (DateTime.UtcNow >= nextPrune) { nextPrune = DateTime.UtcNow + _o.PruneInterval; _store.Prune(_clock.UtcNow); }
                }
                else if (batch.Count > 0) Interlocked.Add(ref _lost, batch.Rx.Count + batch.Messages.Count + batch.Events.Count);         // sin almacenamiento: se descarta y se cuenta; la recepcion sigue
            }
            catch (Exception e)
            {
                Fail(e); Interlocked.Add(ref _lost, batch.Rx.Count + batch.Messages.Count + batch.Events.Count);
                try { _store?.Dispose(); } catch (Exception) { }
                _store = null; _available = false; nextOpen = DateTime.UtcNow + backoff; backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
            Interlocked.Add(ref _done, taken);
            if (stopping && _q.IsEmpty) break;
        }
    }

    private void Fail(Exception e) { Interlocked.Increment(ref _errors); _lastError = e.GetType().Name + ": " + e.Message; _available = false; }

    /// <summary>Espera a que se escriba lo encolado hasta ahora (pruebas y cierre ordenado).</summary>
    public bool Flush(TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout; long target = Interlocked.Read(ref _enq);
        while (Interlocked.Read(ref _done) < target && DateTime.UtcNow < end) { try { _sig.Release(); } catch (SemaphoreFullException) { } Thread.Sleep(10); }
        return Interlocked.Read(ref _done) >= target;
    }

    public void Dispose()
    {
        if (_stop) return;
        if (_sub != null) { _sub.Host.Event -= _sub.Handler; if (ReferenceEquals(_sub.Host.RxTap, this)) _sub.Host.RxTap = null; }
        _stop = true; try { _sig.Release(); } catch (SemaphoreFullException) { }
        _t.Join(10000);
        try { _store?.Dispose(); } catch (Exception) { }
    }
}

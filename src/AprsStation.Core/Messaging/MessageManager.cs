using AprsStation.Core.Model;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Messaging;

public enum MessageTransport { Rf, AprsIs }
public enum MessageDirection { Out, In }

/// <summary>Estados de un mensaje SALIENTE. «SentToTransport» significa solo que el transporte (TxEngine/TxController para RF, la conexion para APRS-IS) lo ACEPTO:
/// no prueba que haya salido al aire ni que lo reciba el destinatario. Solo «Acked» indica que el destinatario confirmo (ACK) y «Rejected» que lo rechazo (REJ).</summary>
public enum MessageState { Pending, SentToTransport, Acked, Rejected, Expired, Failed, Sent }      // Sent: boletin entregado al transporte las veces pedidas (los boletines no tienen ACK)

/// <summary>ACK que esta estacion debe enviar por un mensaje ENTRANTE con identificador.</summary>
public enum AckReplyState { NotNeeded, Pending, Sent, Dropped }

public enum ReceiveResult { Ignored, NewMessage, DuplicateMessage, AckMatched, RejMatched, ConfirmationUnmatched, Invalid }

public sealed record MessageEvent(DateTimeOffset At, string Text);

/// <summary>Vista inmutable de un mensaje del historial (entrante o saliente), pensada para que la interfaz grafica la use tal cual.</summary>
public sealed record MessageView(Guid Id, MessageDirection Direction, string Peer, string Text, string? MsgNo, MessageTransport Transport,
                                 DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, MessageState? State, int Attempts, DateTimeOffset? NextAttemptAt, DateTimeOffset? ExpiresAt,
                                 int DuplicatesHeard, AckReplyState AckReply, string Detail, IReadOnlyList<MessageEvent> Events);

public sealed record SendResult(bool Accepted, MessageView? Message, string? Error);

/// <summary>Mensaje ENTRANTE guardado de una sesion anterior (para que un reintento del remitente tras reiniciar no cree otro mensaje).</summary>
public sealed record RestoredMessage(Guid Id, string Peer, string Text, string? MsgNo, MessageTransport Transport, DateTimeOffset Created);

public sealed record MessagingOptions
{
    /// <summary>Intentos totales de transmision (el primero + reintentos).</summary>
    public int MaxAttempts { get; init; } = 4;
    /// <summary>Espera tras el intento n antes del n+1 (el ultimo valor se repite). Se cuenta desde que el transporte acepta el intento.</summary>
    public int[] RetryIntervalsSeconds { get; init; } = { 30, 60, 120 };
    /// <summary>Tras el ultimo intento se espera tanto tiempo el ACK antes de declarar el mensaje expirado.</summary>
    public int FinalWaitSeconds { get; init; } = 120;
    /// <summary>Caducidad total desde la creacion (los reintentos pendientes se cancelan).</summary>
    public int ExpireAfterSeconds { get; init; } = 600;
    /// <summary>Espera maxima por esperas transitorias (canal no verificable, otra transmision, separacion minima, APRS-IS desconectado) para un intento.</summary>
    public int PendingWindowSeconds { get; init; } = 60;
    public int RetryEverySeconds { get; init; } = 5;
    /// <summary>No se acepta un mensaje identico (mismo destinatario y texto) creado hace menos de esto, ni mientras el anterior siga en curso.</summary>
    public int DuplicateSendWindowSeconds { get; init; } = 60;
    /// <summary>Un mensaje entrante con el mismo remitente e identificador dentro de esta ventana es un duplicado (reintento o copia por digipetidor).</summary>
    public int DuplicateReceiveWindowSeconds { get; init; } = 1800;
    /// <summary>Sin identificador no hay ACK: se descarta por remitente y texto identicos dentro de esta ventana.</summary>
    public int DuplicateNoIdWindowSeconds { get; init; } = 30;
    /// <summary>Separacion minima entre dos ACK para el mismo mensaje entrante (una copia directa y otra por digipetidor no deben duplicar el ACK).</summary>
    public int AckMinGapSeconds { get; init; } = 10;
    /// <summary>Un ACK que no puede enviarse en este tiempo se descarta (el remitente reintentara y se confirmara entonces).</summary>
    public int AckWindowSeconds { get; init; } = 30;
    public int MaxOutstanding { get; init; } = 10;
    public int MaxHistory { get; init; } = 200;
    /// <summary>Ruta de digipetidores de los mensajes y ACK por RF.</summary>
    public string Via { get; init; } = "WIDE1-1";

    public string? Validate()
    {
        if (MaxAttempts < 1 || MaxAttempts > 10) return "MaxAttempts fuera de 1-10.";
        if (RetryIntervalsSeconds == null || RetryIntervalsSeconds.Length == 0 || RetryIntervalsSeconds.Any(i => i < 10 || i > 3600)) return "RetryIntervalsSeconds: al menos un valor y todos entre 10 y 3600 s.";
        if (FinalWaitSeconds < 10 || ExpireAfterSeconds < 30 || PendingWindowSeconds < 5 || RetryEverySeconds < 1) return "Tiempos fuera de rango.";
        if (MaxOutstanding < 1 || MaxHistory < MaxOutstanding) return "MaxOutstanding/MaxHistory invalidos.";
        return null;
    }
}

/// <summary>Salida de mensajes hacia APRS-IS, INDEPENDIENTE de la de balizas y de la ruta RF. La implementacion real usara la conexion, el inicio de sesion y la
/// validacion de APRS-IS; el gestor no abre conexiones. En el motor, <c>EngineHost</c> la conecta al UNICO cliente de APRS-IS del perfil (salida conmutable); las pruebas usan la simulada.</summary>
public interface IAprsIsMessageSink
{
    bool IsSimulated { get; }
    bool IsConnected { get; }
    AprsIsSendResult Send(string line);
}

public sealed class SimulatedAprsIsMessageSink : IAprsIsMessageSink
{
    private readonly List<string> _lines = new();
    public bool IsSimulated => true;
    public bool IsConnected { get; set; } = true;
    public bool FailOnSend { get; set; }
    public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToList(); } }
    public AprsIsSendResult Send(string line)
    {
        if (!IsConnected) return new AprsIsSendResult(false, "sin conexion (simulada)");
        if (FailOnSend) return new AprsIsSendResult(false, "fallo simulado");
        lock (_lines) _lines.Add(line);
        return new AprsIsSendResult(true, "escrita en la conexion simulada");
    }
}

/// <summary>Nucleo de mensajeria APRS: composicion y validacion, identificadores, correlacion de ACK/REJ, reintentos limitados, expiracion, prevencion de duplicados
/// (salientes y entrantes), ACK automatico e historial. Sin hilos: alguien llama a <see cref="Tick"/>. Todo mensaje RF (y todo ACK RF) sale SOLO por
/// <see cref="TxEngine.Submit"/> (autorizacion vigente, validacion, canal, limites, controlador); los de APRS-IS salen solo por <see cref="IAprsIsMessageSink"/>.
/// Sin autorizacion o ante un error el mensaje FALLA de inmediato: no se encola ni se acumula (el usuario decide si lo vuelve a enviar).</summary>
public sealed class MessageManager
{
    private sealed class Entry
    {
        public Guid Id = Guid.NewGuid(); public MessageDirection Dir; public string Peer = ""; public string Text = ""; public string? MsgNo; public MessageTransport Transport;
        public DateTimeOffset Created, Updated; public MessageState? State; public int Attempts, Slot, DupHeard; public AckReplyState Ack = AckReplyState.NotNeeded;
        public DateTimeOffset? DueAt, NextTry, FinalDeadline, ExpiresAt, LastAttemptAt, AckRequestedAt, LastAckAt; public string Detail = "";
        public List<MessageEvent> Events = new();
        public bool Bulletin; public int Repeats = 1, GapSeconds = 1800;
        public bool Outstanding => Dir == MessageDirection.Out && State is MessageState.Pending or MessageState.SentToTransport;
    }

    private sealed record Seen(Entry E, DateTimeOffset First);
    private enum Outcome { Sent, Transient, Fatal }
    private sealed record Attempt(Outcome O, string Reason, TimeSpan? RetryAfter = null);

    private readonly TxEngine _engine; private readonly IAprsIsMessageSink? _is; private readonly IClock _clock; private readonly MessagingOptions _o;
    private readonly object _lk = new();
    private readonly List<Entry> _hist = new();
    private readonly Dictionary<(string, string), Seen> _seen = new();
    private readonly List<MessageView> _outbox = new();
    private Profile _profile = new(); private string _own = ""; private int _nextId;
    public event Action<MessageView>? Changed;
    /// <summary>Un ACK/REJ propio fue aceptado por el cliente de APRS-IS (linea enviada). Los textos de mensaje constan en el historial de mensajes; esta es la otra emision propia por APRS-IS.</summary>
    public event Action<string>? IsAckSent;

    public MessageManager(TxEngine engine, IAprsIsMessageSink? isSink, IClock? clock = null, MessagingOptions? options = null, Func<int>? idSeed = null)
    {
        _engine = engine; _is = isSink; _clock = clock ?? new SystemClock(); _o = options ?? new MessagingOptions();
        var bad = _o.Validate(); if (bad != null) throw new ArgumentException(bad, nameof(options));
        _nextId = idSeed?.Invoke() ?? (int)(_clock.UtcNow.ToUnixTimeSeconds() % 89999) + 1;     // los identificadores no empiezan siempre en 1: tras un reinicio no chocan con los de la sesion anterior
    }

    public void SetProfile(Profile p) { lock (_lk) { _profile = TxReadiness.Clone(p); _own = _profile.Station.FullCallsign.ToUpperInvariant(); } }

    /// <summary>Repone los mensajes ENTRANTES recientes de la sesion anterior (solo dentro de la ventana de duplicados) con su mismo identificador: si el remitente repite uno tras reiniciar,
    /// se detecta como duplicado (misma fila, se vuelve a confirmar con ACK) en vez de mostrarse como otro mensaje. NO repone salientes: sin seguimiento no se inventa su estado.</summary>
    public int RestoreInbound(IEnumerable<RestoredMessage> items)
    {
        int n = 0;
        lock (_lk)
        {
            var now = _clock.UtcNow;
            foreach (var m in items.OrderBy(x => x.Created))
            {
                var win = TimeSpan.FromSeconds(m.MsgNo != null ? _o.DuplicateReceiveWindowSeconds : _o.DuplicateNoIdWindowSeconds);
                if (now - m.Created >= win || now < m.Created || _hist.Any(h => h.Id == m.Id)) continue;
                var e = new Entry { Id = m.Id, Dir = MessageDirection.In, Peer = m.Peer.ToUpperInvariant(), Text = m.Text, MsgNo = m.MsgNo, Transport = m.Transport, Created = m.Created, Updated = m.Created, Detail = "restaurado del historial al iniciar" };
                Ev(e, now, "restaurado del historial guardado: sirve solo para detectar copias repetidas"); _hist.Add(e);
                _seen[(e.Peer, m.MsgNo != null ? "#" + m.MsgNo : "T:" + m.Text)] = new Seen(e, m.Created); n++;
            }
        }
        return n;
    }

    // ------------------------------------------------------------------ envio
    /// <summary>Valida y registra un mensaje saliente (estado Pendiente). Los errores de validacion NO crean entrada en el historial.</summary>
    public SendResult Send(string? to, string? text, MessageTransport transport)
    {
        try
        {
            lock (_lk)
            {
                var now = _clock.UtcNow; to = (to ?? "").Trim().ToUpperInvariant();
                if (_own.Length == 0) return Reject("No hay perfil con indicativo.");
                var err = AprsMessageFormat.ValidateAddressee(to, _own) ?? AprsMessageFormat.ValidateText(text);
                if (err != null) return Reject(err);
                if (transport == MessageTransport.AprsIs)
                {
                    if (_is == null) return Reject("No hay salida de APRS-IS configurada.");
                    if (!_profile.AprsIs.Enabled) return Reject("APRS-IS esta desactivado en el perfil.");
                }
                if (_hist.Any(e => e.Dir == MessageDirection.Out && e.Peer == to && e.Text == text && (e.Outstanding || now - e.Created < TimeSpan.FromSeconds(_o.DuplicateSendWindowSeconds))))
                    return Reject("Mensaje identico reciente o aun en curso para ese destinatario.");
                if (_hist.Count(e => e.Outstanding) >= _o.MaxOutstanding) return Reject($"Hay {_o.MaxOutstanding} mensajes en curso: espere a que terminen.");
                var e2 = new Entry { Dir = MessageDirection.Out, Peer = to, Text = text!, MsgNo = NextId(to), Transport = transport, Created = now, Updated = now, State = MessageState.Pending,
                                     DueAt = now, NextTry = now, ExpiresAt = now + TimeSpan.FromSeconds(_o.ExpireAfterSeconds), Detail = "pendiente de entrega al transporte" };
                Add(e2, now, $"creado ({transport}), id {e2.MsgNo}");
                return new SendResult(true, View(e2), null);
            }
        }
        finally { Flush(); }
        SendResult Reject(string m) => new(false, null, m);
    }

    /// <summary>Boletin APRS (BLNn…): trama SIN identificador y sin ACK, por RF o APRS-IS, con la MISMA via de transmision y las mismas politicas que los mensajes (TxEngine.Submit / salida de APRS-IS). Se envia ahora y, solo si el operador lo pide,
    /// se repite hasta <paramref name="repeats"/> veces con una separacion minima de 10 minutos (maximo 5 envios, 120 min). Nada se envia solo.</summary>
    public SendResult SendBulletin(string? name, string? text, MessageTransport transport, int repeats = 1, int gapMinutes = 30)
    {
        try
        {
            lock (_lk)
            {
                var now = _clock.UtcNow; name = (name ?? "").Trim().ToUpperInvariant();
                if (_own.Length == 0) return Reject2("No hay perfil con indicativo.");
                var err = AprsMessageFormat.ValidateBulletinName(name) ?? AprsMessageFormat.ValidateText(text);
                if (err != null) return Reject2(err);
                if (repeats < 1 || repeats > 5) return Reject2("Los envíos deben ser de 1 a 5.");
                if (repeats > 1 && (gapMinutes < 10 || gapMinutes > 120)) return Reject2("La separación entre repeticiones debe ser de 10 a 120 minutos.");
                if (transport == MessageTransport.AprsIs) { if (_is == null) return Reject2("No hay salida de APRS-IS configurada."); if (!_profile.AprsIs.Enabled) return Reject2("APRS-IS esta desactivado en el perfil."); }
                if (_hist.Any(e => e.Dir == MessageDirection.Out && e.Bulletin && e.Peer == name && e.Text == text && (e.Outstanding || now - e.Created < TimeSpan.FromSeconds(_o.DuplicateSendWindowSeconds)))) return Reject2("Boletín idéntico reciente o aún en curso.");
                if (_hist.Count(e => e.Outstanding) >= _o.MaxOutstanding) return Reject2($"Hay {_o.MaxOutstanding} mensajes en curso: espere a que terminen.");
                int gap = repeats > 1 ? gapMinutes * 60 : 0;
                var e2 = new Entry { Dir = MessageDirection.Out, Peer = name, Text = text!, MsgNo = null, Bulletin = true, Repeats = repeats, GapSeconds = gap, Transport = transport, Created = now, Updated = now, State = MessageState.Pending, DueAt = now, NextTry = now,
                                     ExpiresAt = now + TimeSpan.FromSeconds((repeats - 1) * gap + _o.PendingWindowSeconds + 300), Detail = "boletín pendiente de entrega al transporte" };
                Add(e2, now, $"creado boletín ({transport}), {repeats} envío(s)");
                return new SendResult(true, View(e2), null);
            }
        }
        finally { Flush(); }
        SendResult Reject2(string m) => new(false, null, m);
    }

    private void ProcessBulletin(Entry e, DateTimeOffset now)
    {
        if (now >= e.ExpiresAt) { Terminal(e, e.Attempts > 0 ? MessageState.Sent : MessageState.Expired, e.Attempts > 0 ? $"boletín entregado al transporte {e.Attempts} vez/veces; el plazo terminó" : "caducó antes de entregarse al transporte", now); return; }
        if (now < e.DueAt || now < e.NextTry) return;
        var window = TimeSpan.FromSeconds(_o.PendingWindowSeconds);
        if (e.Attempts == 0 && now - e.DueAt > window) { Terminal(e, MessageState.Failed, "no se pudo entregar al transporte en " + _o.PendingWindowSeconds + " s: " + e.Detail, now); return; }
        e.NextTry = now + TimeSpan.FromSeconds(_o.RetryEverySeconds);
        string info = AprsMessageFormat.ComposeBulletin(e.Peer, e.Text); var r = e.Transport == MessageTransport.Rf ? SendRf(info, $"boletín {e.Peer}") : SendIs(info);
        switch (r.O)
        {
            case Outcome.Sent:
                e.Attempts++; e.LastAttemptAt = now; e.Updated = now;
                if (e.Attempts >= e.Repeats) Terminal(e, MessageState.Sent, $"boletín entregado al transporte {e.Transport} ({e.Attempts} envío(s)); los boletines no tienen ACK", now);
                else { e.State = MessageState.SentToTransport; e.DueAt = now + TimeSpan.FromSeconds(e.GapSeconds); e.NextTry = e.DueAt; e.Detail = $"boletín enviado {e.Attempts} de {e.Repeats}; próxima repetición a las {e.DueAt:HH:mm}"; Ev(e, now, e.Detail); Notify(e); }
                break;
            case Outcome.Transient: e.Detail = r.Reason; if (r.RetryAfter is TimeSpan ra) e.NextTry = now + ra; break;
            default: Terminal(e, MessageState.Failed, (e.Attempts == 0 ? "" : "no se pudo repetir: ") + r.Reason, now); break;
        }
    }

    private string NextId(string peer)
    {
        for (int i = 0; i < 100000; i++)
        {
            var id = (_nextId = _nextId % 99999 + 1).ToString();
            if (!_hist.Any(e => e.Dir == MessageDirection.Out && e.Peer == peer && e.MsgNo == id)) return id;
        }
        throw new InvalidOperationException("Sin identificadores libres.");
    }

    // ------------------------------------------------------------------ recepcion
    /// <summary>Un paquete recibido (por RF o por APRS-IS) con origen e informacion APRS. Solo interpreta los mensajes dirigidos a esta estacion.</summary>
    public ReceiveResult Receive(string source, string info, MessageTransport via)
    {
        try
        {
            lock (_lk)
            {
                var now = _clock.UtcNow; source = (source ?? "").Trim().ToUpperInvariant();
                var m = AprsMessageFormat.Parse(info);
                if (m.Kind == AprsMessageKind.Invalid) return ReceiveResult.Invalid;
                if (_own.Length == 0 || source.Length == 0 || source == _own) return ReceiveResult.Ignored;          // propio eco o sin perfil
                if (!string.Equals(m.Addressee, _own, StringComparison.OrdinalIgnoreCase) || m.Kind == AprsMessageKind.Bulletin) return ReceiveResult.Ignored;

                if (m.Kind is AprsMessageKind.Ack or AprsMessageKind.Rej) return Confirm(source, m.MsgNo!, m.Kind == AprsMessageKind.Ack, now);

                // mensaje dirigido a nosotros
                var res = ReceiveResult.NewMessage;
                var key = (source, m.MsgNo != null ? "#" + m.MsgNo : "T:" + m.Text);
                var win = TimeSpan.FromSeconds(m.MsgNo != null ? _o.DuplicateReceiveWindowSeconds : _o.DuplicateNoIdWindowSeconds);
                if (_seen.TryGetValue(key, out var s) && now - s.First < win)
                {
                    s.E.DupHeard++; s.E.Updated = now; res = ReceiveResult.DuplicateMessage;
                    Ev(s.E, now, $"duplicado oido ({via}); total {s.E.DupHeard}");
                    if (s.E.MsgNo != null && s.E.Ack != AckReplyState.Pending && (s.E.LastAckAt == null || now - s.E.LastAckAt >= TimeSpan.FromSeconds(_o.AckMinGapSeconds)))
                    { s.E.Ack = AckReplyState.Pending; s.E.AckRequestedAt = now; s.E.NextTry = now; }
                    Notify(s.E);
                }
                else
                {
                    var e = new Entry { Dir = MessageDirection.In, Peer = source, Text = m.Text, MsgNo = m.MsgNo, Transport = via, Created = now, Updated = now,
                                        Ack = m.MsgNo != null ? AckReplyState.Pending : AckReplyState.NotNeeded, AckRequestedAt = now, NextTry = now, Detail = "recibido" };
                    _seen[key] = new Seen(e, now);
                    Add(e, now, $"recibido por {via}" + (m.MsgNo != null ? $", id {m.MsgNo}" : ", sin id (no se confirma)"));
                }
                if (m.ReplyAck != null) Confirm(source, m.ReplyAck, true, now);       // confirmacion «de respuesta» incluida en el mensaje
                return res;
            }
        }
        finally { Flush(); }
    }

    /// <summary>Atajo para una linea TNC2 «ORIGEN&gt;DESTINO,RUTA:info».</summary>
    public ReceiveResult ReceiveTnc2(string line, MessageTransport via)
    {
        int gt = line.IndexOf('>'), colon = line.IndexOf(':');
        return gt <= 0 || colon < gt ? ReceiveResult.Invalid : Receive(line.Substring(0, gt), line.Substring(colon + 1), via);
    }

    private ReceiveResult Confirm(string from, string id, bool ack, DateTimeOffset now)
    {
        var e = _hist.LastOrDefault(x => x.Dir == MessageDirection.Out && x.Peer == from && x.MsgNo == id && (x.Outstanding || (x.State is MessageState.Expired or MessageState.Failed && x.Attempts > 0)));
        if (e == null) { return ReceiveResult.ConfirmationUnmatched; }                       // otra estacion, id desconocido, repetido o de un mensaje que nunca salio
        bool late = !e.Outstanding;
        Terminal(e, ack ? MessageState.Acked : MessageState.Rejected, (ack ? "ACK" : "REJ") + " recibido de " + from + (late ? " (tardio, despues de " + e.State + ")" : ""), now);
        return ack ? ReceiveResult.AckMatched : ReceiveResult.RejMatched;
    }

    // ------------------------------------------------------------------ reloj
    public void Tick()
    {
        try
        {
            lock (_lk)
            {
                var now = _clock.UtcNow;
                foreach (var e in _hist.ToList())
                {
                    if (e.Dir == MessageDirection.Out) ProcessOut(e, now); else if (e.Ack == AckReplyState.Pending) ProcessAck(e, now);
                }
                foreach (var k in _seen.Where(kv => now - kv.Value.First > TimeSpan.FromSeconds(Math.Max(_o.DuplicateReceiveWindowSeconds, _o.DuplicateNoIdWindowSeconds))).Select(kv => kv.Key).ToList()) _seen.Remove(k);
            }
        }
        finally { Flush(); }
    }

    private void ProcessOut(Entry e, DateTimeOffset now)
    {
        if (!e.Outstanding) return;
        if (e.Bulletin) { ProcessBulletin(e, now); return; }
        if (now >= e.ExpiresAt) { Terminal(e, MessageState.Expired, e.Attempts == 0 ? "caduco antes de entregarse al transporte" : $"caduco sin ACK tras {e.Attempts} intento(s)", now); return; }
        if (e.FinalDeadline is DateTimeOffset fd) { if (now >= fd) Terminal(e, MessageState.Expired, $"sin ACK tras {e.Attempts} intento(s)", now); return; }
        if (now < e.DueAt || now < e.NextTry) return;
        var window = TimeSpan.FromSeconds(_o.PendingWindowSeconds);
        if (now - e.DueAt > window) { Missed(e, now, "no se pudo entregar al transporte en " + _o.PendingWindowSeconds + " s: " + e.Detail); return; }
        e.NextTry = now + TimeSpan.FromSeconds(_o.RetryEverySeconds);
        var r = e.Transport == MessageTransport.Rf ? SendRf(AprsMessageFormat.Compose(e.Peer, e.Text, e.MsgNo!), $"mensaje a {e.Peer}") : SendIs(AprsMessageFormat.Compose(e.Peer, e.Text, e.MsgNo!));
        switch (r.O)
        {
            case Outcome.Sent:
                e.Attempts++; e.Slot++; e.State = MessageState.SentToTransport; e.LastAttemptAt = now; e.Updated = now;
                e.Detail = $"entregado al transporte {e.Transport} (intento {e.Attempts}); falta el ACK del destinatario";
                Ev(e, now, e.Detail); Schedule(e, now); Notify(e); break;
            case Outcome.Transient:
                e.Detail = r.Reason;
                if (r.RetryAfter is TimeSpan ra) { if (ra > window - (now - e.DueAt)) Missed(e, now, "espera demasiado larga: " + r.Reason); else e.NextTry = now + ra; }
                break;
            default:
                Terminal(e, MessageState.Failed, (e.Attempts == 0 ? "" : "no se pudo reintentar: ") + r.Reason, now); break;
        }
    }

    private void Missed(Entry e, DateTimeOffset now, string why)
    {
        if (e.Attempts == 0) { Terminal(e, MessageState.Failed, why, now); return; }
        e.Slot++; Ev(e, now, why + " (reintento omitido)"); Schedule(e, now); Notify(e);
    }

    private void Schedule(Entry e, DateTimeOffset now)
    {
        if (e.Slot < _o.MaxAttempts) { e.DueAt = now + TimeSpan.FromSeconds(_o.RetryIntervalsSeconds[Math.Min(e.Slot - 1, _o.RetryIntervalsSeconds.Length - 1)]); e.NextTry = e.DueAt; }
        else { e.DueAt = null; e.NextTry = null; e.FinalDeadline = now + TimeSpan.FromSeconds(_o.FinalWaitSeconds); }
    }

    private void ProcessAck(Entry e, DateTimeOffset now)
    {
        if (now - e.AckRequestedAt > TimeSpan.FromSeconds(_o.AckWindowSeconds)) { e.Ack = AckReplyState.Dropped; e.Detail = "ACK descartado: no se pudo enviar a tiempo"; Ev(e, now, e.Detail); e.Updated = now; Notify(e); return; }
        if (now < e.NextTry) return;
        e.NextTry = now + TimeSpan.FromSeconds(_o.RetryEverySeconds);
        var info = AprsMessageFormat.ComposeAck(e.Peer, e.MsgNo!);
        _sendingAck = true; Attempt r; try { r = e.Transport == MessageTransport.Rf ? SendRf(info, $"ACK a {e.Peer}") : SendIs(info); } finally { _sendingAck = false; }
        switch (r.O)
        {
            case Outcome.Sent: e.Ack = AckReplyState.Sent; e.LastAckAt = now; e.Updated = now; e.Detail = $"ACK enviado al transporte {e.Transport} (sin confirmación de que el remitente lo reciba)"; Ev(e, now, e.Detail); Notify(e); break;
            case Outcome.Transient: break;
            default: e.Ack = AckReplyState.Dropped; e.Updated = now; e.Detail = "ACK no enviado: " + r.Reason; Ev(e, now, e.Detail); Notify(e); break;
        }
    }

    // ------------------------------------------------------------------ transportes
    private Attempt SendRf(string info, string description)
    {
        var via = (_o.Via ?? "").Trim().ToUpperInvariant();
        var text = $"{_own}>{BeaconFormat.ToCall}{(via.Length == 0 ? "" : "," + via)}:{info}";
        var r = _engine.Submit(text, TxKind.Message, description);                       // UNICA via RF: autorizacion vigente, validacion, canal, limites y controlador
        if (r.Accepted) return new Attempt(Outcome.Sent, "");
        if (r.Stage == TxStage.Channel) return new Attempt(Outcome.Transient, "canal no verificable: " + r.Message);
        if (r.Stage == TxStage.Controller && r.Decision?.Code == TxRejectCode.Busy) return new Attempt(Outcome.Transient, "hay otra transmision en curso");
        if (r.Stage == TxStage.Controller && r.Decision?.Code == TxRejectCode.TooSoon) return new Attempt(Outcome.Transient, "separacion minima entre transmisiones", r.Decision!.RetryAfter ?? TimeSpan.FromSeconds(_o.RetryEverySeconds));
        return new Attempt(Outcome.Fatal, $"rechazado en {r.Stage}: {r.Message}");
    }

    private bool _sendingAck;

    private Attempt SendIs(string info)
    {
        if (_is == null) return new Attempt(Outcome.Fatal, "no hay salida de APRS-IS");
        if (!_profile.AprsIs.Enabled) return new Attempt(Outcome.Fatal, "APRS-IS desactivado en el perfil");
        var line = $"{_own}>{BeaconFormat.ToCall},TCPIP*:{info}";
        var err = AprsIsLineValidator.Validate(line, _own);
        if (err != null) return new Attempt(Outcome.Fatal, "linea no valida para APRS-IS: " + err);
        if (!_is.IsConnected) return new Attempt(Outcome.Transient, "APRS-IS sin conexion");
        var res = _is.Send(line);
        if (res.Ok && _sendingAck) { try { IsAckSent?.Invoke(line); } catch (Exception) { } }
        if (!res.Ok && res.Detail.Contains("duplicado reciente", StringComparison.Ordinal))            // el cliente descarta una linea identica reciente (ventana de 55 s): el reintento espera a que pase, NO es un fallo del mensaje
            return new Attempt(Outcome.Transient, "APRS-IS descarta la repetición idéntica reciente: el reintento espera a que termine esa ventana");
        return res.Ok ? new Attempt(Outcome.Sent, res.Detail) : new Attempt(Outcome.Fatal, "APRS-IS no lo acepto: " + res.Detail);
    }

    // ------------------------------------------------------------------ historial
    public IReadOnlyList<MessageView> History() { lock (_lk) return _hist.Select(View).ToList(); }
    public IReadOnlyList<MessageView> Conversation(string peer) { lock (_lk) { peer = (peer ?? "").ToUpperInvariant(); return _hist.Where(e => e.Peer == peer).Select(View).ToList(); } }
    public MessageView? Find(Guid id) { lock (_lk) { var e = _hist.FirstOrDefault(x => x.Id == id); return e == null ? null : View(e); } }

    private void Add(Entry e, DateTimeOffset now, string firstEvent)
    {
        Ev(e, now, firstEvent); _hist.Add(e);
        while (_hist.Count > _o.MaxHistory)
        {
            var old = _hist.FirstOrDefault(x => !x.Outstanding && x.Ack != AckReplyState.Pending);
            if (old == null) break;
            _hist.Remove(old);
        }
        Notify(e);
    }

    private void Terminal(Entry e, MessageState s, string detail, DateTimeOffset now)
    {
        e.State = s; e.Detail = detail; e.Updated = now; e.DueAt = e.NextTry = e.FinalDeadline = null;
        Ev(e, now, s + ": " + detail); Notify(e);
    }

    private static void Ev(Entry e, DateTimeOffset at, string text) { e.Events.Add(new MessageEvent(at, text)); if (e.Events.Count > 50) e.Events.RemoveAt(0); }
    private void Notify(Entry e) => _outbox.Add(View(e));
    private void Flush() { List<MessageView> items; lock (_lk) { items = _outbox.ToList(); _outbox.Clear(); } foreach (var v in items) Changed?.Invoke(v); }

    private static MessageView View(Entry e) => new(e.Id, e.Dir, e.Peer, e.Text, e.MsgNo, e.Transport, e.Created, e.Updated, e.State, e.Attempts, e.DueAt, e.ExpiresAt,
                                                     e.DupHeard, e.Ack, e.Detail, e.Events.ToList());
}

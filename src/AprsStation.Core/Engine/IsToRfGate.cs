using System.Text.RegularExpressions;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Engine;

/// <param name="Ax25Bytes">Tamano REAL de la trama AX.25 enviada (direcciones, control, PID, informacion y FCS; sin banderas ni relleno de bits). 0 si no se llego a construir.</param>
public sealed record IsToRfDecision(bool Accepted, string Reason, string? Frame, AprsIsPacket Packet, int Ax25Bytes = 0);

public sealed record IsToRfOptions
{
    /// <summary>Deshabilitado por defecto: solo el anfitrion lo activa, y solo para un perfil Igate con TX e IS→RF activos.</summary>
    public bool Enabled { get; init; } = false;
    /// <summary>Ventana de «oido por RF» del destinatario, y de «NO oido» del remitente y «NO oido por Internet» del destinatario. APRS-IS solo dice «un periodo predefinido»: valor conservador.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>Alcance del destinatario en saltos de digipetidor (0 = directo). APRS-IS admite saltos, distancia o ambos; aqui solo hay saltos (no hay posicion del destinatario).</summary>
    public int MaxHops { get; init; } = 2;
    public TimeSpan DedupeWindow { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxPerMinute { get; init; } = 2;
    public int MaxPer10Minutes { get; init; } = 10;
    /// <summary>Ruta RF de los paquetes reenviados (GATEPATH). Sin marcas «*» ni TCPIP/q.</summary>
    public string GatePath { get; init; } = "WIDE1-1";
    public int History { get; init; } = 2048;
    /// <summary>POLITICA (aprs-is.net/IGating): tras transmitir el mensaje de un remitente se reenvia SU PROXIMA posicion recibida de APRS-IS (no se recuperan posiciones historicas). Si es true, al aceptar un
    /// mensaje se registra al remitente; la siguiente posicion APRS (<c>! = / @</c>, ASCII) que llegue de el dentro de <see cref="Window"/> se ofrece al motor de TX con los mismos filtros y limites, una sola vez.
    /// Una posicion sin mensaje previo nunca sale. Si no puede transmitirse se descarta (sin cola ni reintento). Desactivado por defecto.</summary>
    public bool GateAssociatedPositions { get; init; } = false;
}

/// <summary>Reenvio APRS-IS → RF (iGate bidireccional). NUCLEO: decide y construye la trama; la UNICA salida es el delegado <c>submit</c>, que en el motor es
/// <see cref="TxEngine.Submit"/> (autorizacion, validacion, canal, modulacion, limites y <see cref="TxController"/>). No conoce el audio, el PTT ni el transporte, y no acumula nada: lo que el
/// controlador no acepta ahora se pierde. Reglas de aprs-is.net/IGateDetails: se reenvian SOLO mensajes cuando (1) el destinatario se oyo por RF en la ventana y a ≤ MaxHops, (2) el remitente NO se oyo por RF
/// en la ventana (no cuentan los paquetes de terceros que otro iGate puso en RF), (3) la ruta del remitente no lleva TCPXX/NOGATE/RFONLY, (4) el destinatario no se oyo por Internet (TCPIP*/TCPXX* en su
/// encabezado, o actuando de iGate: tercero con TCPIP/TCPXX). Formato en RF: <c>PROPIO&gt;APRS,GATEPATH:}ORIGEN&gt;DESTINO,TCPIP,PROPIO*:informacion</c> (se quitan q/I y toda la ruta de APRS-IS).
/// <para>Bucles: lo que ya se reenvio de RF a IS se recuerda y no vuelve; quien se oye por RF no se reenvia; el origen propio y los mensajes para esta estacion no se reenvian; duplicados de 30 s.</para>
/// <para>No verificado (se mantiene el bloqueo): paquetes de posicion «asociados» al mensaje, distancia del destinatario, rutas con bits H no oidos, informacion no ASCII imprimible.</para></summary>
public sealed class IsToRfGate
{
    private static readonly Regex CallRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex PathRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly string[] Blocked = { "TCPXX", "NOGATE", "RFONLY" };

    private readonly Func<string, string, SubmitResult> _submit; private readonly Func<string> _own; private readonly IClock _clock; private readonly IsToRfOptions _o;
    private readonly object _lk = new();
    private readonly Dictionary<string, (DateTimeOffset at, int hops)> _heard = new();        // oidos por RF (emisor directo de la trama)
    private readonly Dictionary<string, DateTimeOffset> _inet = new();                       // oidos por Internet
    private readonly Dictionary<string, DateTimeOffset> _toIs = new();                       // claves reenviadas de RF a IS (anti-bucle)
    private readonly Dictionary<string, DateTimeOffset> _sent = new();                       // claves ya aceptadas hacia RF (duplicados)
    private readonly Queue<DateTimeOffset> _txTimes = new();
    private readonly Dictionary<string, long> _reasons = new(); private long _ok, _rej;
    public event Action<IsToRfDecision>? Decided;

    public IsToRfGate(Func<string, string, SubmitResult> submit, Func<string> ownCallsign, IClock? clock = null, IsToRfOptions? options = null)
    { _submit = submit; _own = ownCallsign; _clock = clock ?? new SystemClock(); _o = options ?? new IsToRfOptions(); }

    public bool Enabled => _o.Enabled;

    /// <summary>Estaciones oidas por RF dentro de la ventana y del alcance (saltos), sin las vistas por Internet: son las que de verdad podria atender este iGate. Mas recientes primero.</summary>
    public IReadOnlyList<string> HeardCallsigns(int max = 20)
    {
        var now = _clock.UtcNow; var own = Up(_own());
        lock (_lk)
            return _heard.Where(kv => kv.Key != own && now - kv.Value.at <= _o.Window && kv.Value.hops <= _o.MaxHops && !(_inet.TryGetValue(kv.Key, out var ti) && now - ti <= _o.Window))
                         .OrderByDescending(kv => kv.Value.at).Take(max).Select(kv => kv.Key).ToList();
    }

    /// <summary>Conserva lo ya oido por RF al activar otro perfil o cambiar un interruptor: sin esto cada cambio reiniciaba la memoria de 30 minutos.</summary>
    public void CopyHeardFrom(IsToRfGate other)
    {
        if (ReferenceEquals(other, this)) return;
        Dictionary<string, (DateTimeOffset at, int hops)> h; Dictionary<string, DateTimeOffset> i, t;
        lock (other._lk) { h = new(other._heard); i = new(other._inet); t = new(other._toIs); }
        lock (_lk) { foreach (var kv in h) _heard[kv.Key] = kv.Value; foreach (var kv in i) _inet[kv.Key] = kv.Value; foreach (var kv in t) _toIs[kv.Key] = kv.Value; }
    }
    /// <summary>true si el controlador de TX esta AUTORIZADO ahora (Enabled/Transmitting). La pone el anfitrion; null = nunca capaz. Sirve para no declarar «qAR» (iGate que entrega a RF) con TX bloqueado.</summary>
    public Func<bool>? TxCapable { get; set; }

    /// <summary>¿Esta estacion entregaria ahora un mensaje a <paramref name="callsign"/> por RF? Solo si el reenvio esta activo, TX autorizado, y la estacion se oyo por RF en la ventana, dentro del alcance
    /// configurado (saltos) y no por Internet: son las mismas condiciones del destinatario de <see cref="Offer"/>. De ello depende elegir «qAR» o «qAO» para sus paquetes en APRS-IS.</summary>
    public bool CanDeliverTo(string callsign)
    {
        if (!_o.Enabled) return false;
        try { if (TxCapable?.Invoke() != true) return false; } catch (Exception) { return false; }
        var c = Up(callsign); var now = _clock.UtcNow;
        lock (_lk)
        {
            if (!_heard.TryGetValue(c, out var h) || now - h.at > _o.Window || h.hops > _o.MaxHops) return false;
            return !(_inet.TryGetValue(c, out var ti) && now - ti <= _o.Window);
        }
    }

    private readonly Dictionary<string, DateTimeOffset> _pending = new();     // remitentes cuyo mensaje se acepto para RF → caducidad de la espera de su proxima posicion
    public long Accepted { get { lock (_lk) return _ok; } }
    public long Rejected { get { lock (_lk) return _rej; } }
    public IReadOnlyDictionary<string, long> RejectionsByReason() { lock (_lk) return new Dictionary<string, long>(_reasons); }

    private static string Name(string h) => h.TrimEnd('*');
    private static string NoSsid(string h) { h = Name(h); int d = h.IndexOf('-'); return d > 0 ? h.Substring(0, d) : h; }
    private static string Up(string s) => (s ?? "").ToUpperInvariant();

    // ------------------------------------------------------------------ lo que se oye por RF
    /// <summary>Registra una recepcion de RF: quien la emitio (oido por RF, a cuantos saltos) o si viene de Internet (TCPIP*/TCPXX*, o tercero con TCPIP/TCPXX en su encabezado interno).</summary>
    public void ObserveRf(RfPacket p)
    {
        var src = Up(p.Source); if (src.Length == 0 || src == Up(_own())) return;
        var now = _clock.UtcNow; bool inet = false;
        if (p.Path.Any(h => h.EndsWith('*') && (NoSsid(h) is "TCPIP" or "TCPXX"))) inet = true;
        if (p.Info.Length > 0 && p.Info[0] == '}')
        {
            int colon = p.Info.IndexOf(':'), gt = p.Info.IndexOf('>');
            if (gt > 0 && colon > gt && p.Info.Substring(gt + 1, colon - gt - 1).Split(',').Skip(1).Any(h => NoSsid(h) is "TCPIP" or "TCPXX")) inet = true;     // actua de iGate
        }
        int last = -1;      // saltos = posicion del ultimo digipetidor USADO; con la trama exacta se leen los bits H reales
        if (p.Exact != null) { for (int i = 0; i < p.Exact.Digis.Count; i++) if (p.Exact.Digis[i].Used) last = i; }
        else for (int i = 0; i < p.Path.Count; i++) if (p.Path[i].EndsWith('*')) last = i;
        lock (_lk)
        {
            if (inet) _inet[src] = now; else _heard[src] = (now, last + 1);
            Trim(_heard, now); Trim(_inet, now);
        }
    }

    /// <summary>Anti-bucle: un paquete que RfToIsGate envio a APRS-IS no puede volver a RF cuando el servidor lo devuelva.</summary>
    public void NoteForwardedToIs(string isLine)
    {
        var p = AprsIsPacket.TryParse(isLine, _clock.UtcNow); if (p == null) return;
        lock (_lk) { _toIs[Key(p)] = _clock.UtcNow; Trim(_toIs, _clock.UtcNow); }
    }

    private void Trim<T>(Dictionary<string, T> d, DateTimeOffset now)
    {
        if (d.Count <= _o.History) return;
        foreach (var k in d.Keys.Take(d.Count - _o.History + 64).ToList()) d.Remove(k);
    }

    private static string Key(AprsIsPacket p) => Up(p.Source) + ">" + Up(p.Destination) + ":" + p.Info.TrimEnd('\r', '\n', ' ');

    // ------------------------------------------------------------------ APRS-IS → RF
    public IsToRfDecision Offer(AprsIsPacket p)
    {
        IsToRfDecision d;
        try { d = Evaluate(p); } catch (Exception e) { d = new IsToRfDecision(false, "error interno del reenvio IS→RF: " + e.GetType().Name, null, p); }
        lock (_lk) { if (d.Accepted) _ok++; else { _rej++; _reasons[d.Reason] = _reasons.GetValueOrDefault(d.Reason) + 1; } }
        try { Decided?.Invoke(d); } catch (Exception) { }
        return d;
    }

    private IsToRfDecision Evaluate(AprsIsPacket p)
    {
        IsToRfDecision Rej(string why) => new(false, why, null, p);
        if (!_o.Enabled) return Rej("reenvio IS→RF deshabilitado");
        var own = Up(_own()); if (own.Length == 0 || !CallRx.IsMatch(own)) return Rej("indicativo propio no valido");

        foreach (var h in p.Path)
        {
            var n = NoSsid(h);
            if (Blocked.Contains(n)) return Rej("la ruta del remitente lleva " + n);
            if (n == "qAX") return Rej("remitente sin verificar (qAX)");
        }
        var info = p.Info ?? "";
        if (info.Length > 0 && info[0] is '!' or '=' or '/' or '@') return HandlePosit(p, info);
        if (info.Length < 11 || info[0] != ':' || info[10] != ':') return Rej("no es un mensaje (solo se reenvian mensajes y, si la politica lo permite, la posicion asociada de su remitente)");
        var to = Up(info.Substring(1, 9).TrimEnd(' ')); var text = info.Substring(11);
        var src = Up(p.Source); var dst = Up(p.Destination);
        if (text.Length == 0) return Rej("mensaje sin texto");
        if (!CallRx.IsMatch(src)) return Rej("origen no valido para RF");
        if (!CallRx.IsMatch(to)) return Rej("destinatario no es un indicativo (boletines y grupos no se reenvian)");
        if (to.StartsWith("BLN") || to.StartsWith("NWS")) return Rej("boletin: no se reenvia");
        if (!PathRx.IsMatch(dst)) return Rej("destino del paquete no valido para RF");
        if (src == own) return Rej("el origen es esta estacion");
        if (to == own) return Rej("el mensaje es para esta estacion (lo atiende el gestor de mensajes, no RF)");
        if (src == to) return Rej("origen y destinatario iguales");
        if (info.Any(c => c < 0x20 || c > 0x7E) || info.Contains("<0x")) return Rej("la informacion no es ASCII imprimible (no se altera ni se escapa)");

        var now = _clock.UtcNow; var key = Key(p); var win = _o.Window;
        lock (_lk)
        {
            if (_toIs.TryGetValue(key, out var t0) && now - t0 <= win) return Rej("bucle: ese mismo paquete lo envio esta estacion de RF a APRS-IS");
            if (!_heard.TryGetValue(to, out var h) || now - h.at > win) return Rej("el destinatario no se oyo por RF en los ultimos " + (int)win.TotalMinutes + " min");
            if (h.hops > _o.MaxHops) return Rej($"el destinatario se oyo a {h.hops} saltos (maximo {_o.MaxHops})");
            if (_heard.TryGetValue(src, out var hs) && now - hs.at <= win) return Rej("el remitente se oyo por RF (ya llego por RF)");
            if (_inet.TryGetValue(to, out var ti) && now - ti <= win) return Rej("el destinatario se oyo por Internet (TCPIP/TCPXX)");
            if (_sent.TryGetValue(key, out var ts) && now - ts <= _o.DedupeWindow) return Rej("duplicado de los ultimos " + (int)_o.DedupeWindow.TotalSeconds + " s");
            while (_txTimes.Count > 0 && now - _txTimes.Peek() > TimeSpan.FromMinutes(10)) _txTimes.Dequeue();
            if (_txTimes.Count >= _o.MaxPer10Minutes) return Rej("limite de " + _o.MaxPer10Minutes + " reenvios IS→RF en 10 min");
            if (_txTimes.Count(x => now - x <= TimeSpan.FromMinutes(1)) >= _o.MaxPerMinute) return Rej("limite de " + _o.MaxPerMinute + " reenvios IS→RF por minuto");
        }
        var gp = _o.GatePath.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (gp.Length > 2 || gp.Any(x => !PathRx.IsMatch(x))) return Rej("GATEPATH no valido");

        var head = $"{own}>APRS{(gp.Length > 0 ? "," + string.Join(",", gp) : "")}:}}";
        var frame = Third(head, src, dst, own, info);
        var vf = TncFrameValidator.Validate(frame, own);                                                         // el MISMO validador estricto que usa TxEngine: tamano real, sin truncar
        if (vf.Frame == null)
        {
            int infoLen = frame.Length - frame.IndexOf(':') - 1;
            return Rej(infoLen > TncFrameValidator.MaxInfoBytes
                ? $"la trama de tercero excede el limite: informacion de {infoLen} bytes (maximo {TncFrameValidator.MaxInfoBytes}); no se trunca"
                : "trama de tercero no valida para TX: " + string.Join(" ", vf.Issues.Select(i => i.Message)));
        }
        var r = _submit(frame, $"IS→RF {src}→{to}");                                                            // UNICA via: TxEngine → TxController
        if (!r.Accepted) return Rej($"el motor de TX no lo acepto ({r.Stage}): {r.Message}");
        lock (_lk) { _sent[key] = now; _txTimes.Enqueue(now); Trim(_sent, now); }
        if (_o.GateAssociatedPositions) lock (_lk) { _pending[src] = now + _o.Window; Trim(_pending, now); }       // espera su PROXIMA posicion
        return new IsToRfDecision(true, "aceptado por el controlador de TX", frame, p, vf.Frame.Ax25Bytes);
    }

    private static string Third(string head, string src, string dst, string own, string info) => $"{head}{src}>{dst},TCPIP,{own}*:{info}";

    /// <summary>Posicion recibida de APRS-IS: solo sale si es la PROXIMA de un remitente cuyo mensaje se acepto para RF y no caduco la espera. Se consume la espera (una sola posicion) salga o no.</summary>
    private IsToRfDecision HandlePosit(AprsIsPacket p, string info)
    {
        IsToRfDecision Rej(string why) => new(false, why, null, p);
        if (!_o.GateAssociatedPositions) return Rej("posicion: no se reenvia sola (politica de posiciones asociadas desactivada)");
        var own = Up(_own()); var src = Up(p.Source); var now = _clock.UtcNow;
        if (!CallRx.IsMatch(src) || src == own) return Rej("posicion de origen no valido o propio");
        if (info.Any(c => c < 0x20 || c > 0x7E) || info.Contains("<0x")) return Rej("posicion no ASCII imprimible");
        var dst = Up(p.Destination); if (!PathRx.IsMatch(dst)) return Rej("destino de la posicion no valido");
        lock (_lk)
        {
            if (!_pending.TryGetValue(src, out var until) || now > until) { _pending.Remove(src); return Rej("posicion sin mensaje reciente de ese remitente reenviado a RF: no se reenvia sola ni se recuperan posiciones historicas"); }
            _pending.Remove(src);                                                                                 // se consume: aunque no pueda transmitirse, no se espera otra
            if (_heard.TryGetValue(src, out var hs) && now - hs.at <= _o.Window) return Rej("el remitente se oyo por RF (ya llego por RF)");
            while (_txTimes.Count > 0 && now - _txTimes.Peek() > TimeSpan.FromMinutes(10)) _txTimes.Dequeue();
            if (_txTimes.Count >= _o.MaxPer10Minutes) return Rej("limite de " + _o.MaxPer10Minutes + " reenvios IS→RF en 10 min");
            if (_txTimes.Count(x => now - x <= TimeSpan.FromMinutes(1)) >= _o.MaxPerMinute) return Rej("limite de " + _o.MaxPerMinute + " reenvios IS→RF por minuto");
        }
        var head = Head(own); if (head == null) return Rej("GATEPATH no valido");
        var f = Third(head, src, dst, own, info);
        var v = TncFrameValidator.Validate(f, own);
        if (v.Frame == null) return Rej($"posicion no valida o excede el limite ({f.Length - f.IndexOf(':') - 1} bytes de informacion, maximo {TncFrameValidator.MaxInfoBytes}); no se trunca");
        var r = _submit(f, $"IS→RF posicion de {src}");                                                           // tambien por TxEngine → TxController
        if (!r.Accepted) return Rej($"el motor de TX no acepto la posicion ({r.Stage}): {r.Message}; se descarta");
        lock (_lk) _txTimes.Enqueue(now);
        return new IsToRfDecision(true, "posicion asociada (proxima del remitente) aceptada por el controlador de TX", f, p, v.Frame.Ax25Bytes);
    }

    private string? Head(string own)
    {
        var gp = _o.GatePath.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (gp.Length > 2 || gp.Any(x => !PathRx.IsMatch(x))) return null;
        return $"{own}>APRS{(gp.Length > 0 ? "," + string.Join(",", gp) : "")}:}}";
    }
}

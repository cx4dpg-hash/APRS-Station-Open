using System.Net;
using System.Text.RegularExpressions;
using AprsStation.Core.Messaging;
using AprsStation.Core.Model;
using AprsStation.Core.Tx;

namespace AprsStation.Core.AprsIs;

/// <summary>Cliente de APRS-IS: UNA conexion TCP para todo (balizas, mensajes y, mas adelante, el iGate). Un hilo propio gestiona conexion, inicio de sesion, lectura,
/// escritura de la cola, mantenimiento y reconexion con esperas progresivas; <see cref="Start"/> es idempotente (nunca hay dos conexiones) y <see cref="Stop"/> cancela de forma ordenada.
/// Implementa <see cref="IAprsIsBeaconSink"/> e <see cref="IAprsIsMessageSink"/>: el planificador de balizas y el gestor de mensajes comparten la misma conexion.
/// El passcode se pide a un <see cref="ISecretProvider"/> en cada intento, se usa solo para escribir la linea de inicio de sesion y NUNCA se registra, se guarda en el estado ni sale en errores.
/// Solo envia lineas cuyo origen es la propia estacion (no reenvia paquetes de terceros: eso es el iGate, aun no implementado) y no implementa IS→RF.</summary>
public sealed class AprsIsClient : IAprsIsBeaconSink, IAprsIsMessageSink, IAprsIsGateSink, IDisposable
{
    private sealed record QItem(string Line, DateTimeOffset Expires, long Ticket = 0);

    private AprsIsEndpoint _ep; private volatile bool _filterDirty; private readonly Func<string?> _passcode; private readonly IAprsIsConnector _connector; private readonly IClock _clock; private readonly AprsIsOptions _o;
    private readonly Random _rnd; private readonly object _lk = new();
    private readonly LinkedList<QItem> _gq = new(); private readonly Queue<DateTimeOffset> _gTimes = new(); private long _gSent, _gRefused;
    private readonly LinkedList<QItem> _queue = new(); private readonly Queue<DateTimeOffset> _sentTimes = new(); private readonly Dictionary<string, DateTimeOffset> _recent = new();
    private readonly List<AprsIsEvent> _events = new();
    private AprsIsState _state = AprsIsState.Stopped; private AprsIsLogin _login = AprsIsLogin.None; private string? _serverName, _lastError, _secret;
    private DateTimeOffset? _connectedSince, _nextAttempt; private int _attempt; private long _sent, _received, _expired, _refused, _dups, _connections;
    private Thread? _thread; private CancellationTokenSource? _cts; private IAprsIsStream? _stream; private volatile bool _reconnect, _stableReset;

    public event Action<AprsIsPacket>? PacketReceived;
    public event Action<AprsIsState>? StateChanged;
    /// <summary>Resultado de cada linea de reenvio RF→IS aceptada en cola (escrita en la conexion, caducada, descartada al parar o fallo de escritura). Se entrega FUERA del cerrojo, en el hilo de la conexion o de quien para.</summary>
    public event Action<GateLineOutcome>? GateOutcome;
    private long _gTicket; private readonly List<GateLineOutcome> _gOut = new();

    public AprsIsClient(AprsIsEndpoint endpoint, Func<string?> passcodeProvider, IAprsIsConnector? connector = null, IClock? clock = null, AprsIsOptions? options = null, Random? random = null)
    {
        _ep = endpoint; _passcode = passcodeProvider; _connector = connector ?? new TcpAprsIsConnector(); _clock = clock ?? new SystemClock(); _o = options ?? new AprsIsOptions();
        var bad = _o.Validate(); if (bad != null) throw new ArgumentException(bad, nameof(options));
        if (string.IsNullOrWhiteSpace(_ep.Host) || _ep.Port < 1 || _ep.Port > 65535) throw new ArgumentException("Servidor invalido.", nameof(endpoint));
        _rnd = random ?? new Random();
    }

    /// <summary>Crea el cliente desde el perfil: servidor, puerto y filtro del perfil; indicativo de la estacion; el passcode se obtiene por <c>SecretRef</c> al conectar.</summary>
    public static AprsIsClient FromProfile(Profile p, ISecretProvider secrets, IAprsIsConnector? connector = null, IClock? clock = null, AprsIsOptions? options = null, string? loginCallsign = null)
    {
        if (!p.AprsIs.Enabled) throw new InvalidOperationException("APRS-IS esta desactivado en el perfil.");
        if (string.IsNullOrWhiteSpace(p.AprsIs.SecretRef)) throw new InvalidOperationException("El perfil no indica el nombre del secreto (passcode).");
        var call = p.Station.FullCallsign.ToUpperInvariant();
        var filter = string.IsNullOrWhiteSpace(p.AprsIs.Filter) ? AprsIsFilter.WithOwnPackets(AprsIsFilter.ForMessaging(call), call, p.AprsIs.TrackOwnPackets) : p.AprsIs.Filter.Trim();
        var fe = AprsIsFilter.Validate(filter); if (fe != null) throw new InvalidOperationException("Filtro invalido: " + fe);
        var name = p.AprsIs.SecretRef;
        return new AprsIsClient(new AprsIsEndpoint(p.AprsIs.Host, p.AprsIs.Port, (loginCallsign ?? call).ToUpperInvariant(), call, filter), () => secrets.Get(name), connector, clock, options);
    }

    /// <summary>Cambia el filtro del servidor SIN reconectar (linea «#filter …» por la conexion ya abierta) y lo recuerda para las reconexiones. Sin cambios si es el mismo.</summary>
    public bool UpdateFilter(string filter)
    {
        if (AprsIsFilter.Validate(filter) != null) return false;
        lock (_lk) { if (string.Equals(_ep.Filter, filter, StringComparison.Ordinal)) return false; _ep = _ep with { Filter = filter }; _filterDirty = true; }
        return true;
    }
    public string CurrentFilter { get { lock (_lk) return _ep.Filter; } }

    public bool IsSimulated => false;
    public string LoginCallsign => _ep.LoginCallsign;
    /// <summary>true solo con sesion VERIFICADA: es lo que consultan el planificador y el gestor antes de enviar.</summary>
    public bool IsConnected { get { lock (_lk) return _state == AprsIsState.Connected; } }
    public AprsIsState State { get { lock (_lk) return _state; } }

    public override string ToString() => $"AprsIsClient({_ep.Host}:{_ep.Port}, {State})";      // sin credenciales

    // ------------------------------------------------------------------ ciclo de vida
    public void Start()
    {
        lock (_lk)
        {
            if (_thread != null && _thread.IsAlive) return;                 // nunca una segunda conexion
            if (_state == AprsIsState.Stopping) return;
            _cts = new CancellationTokenSource(); var ct = _cts.Token;
            _thread = new Thread(() => Run(ct)) { IsBackground = true, Name = "aprs-is" };
            _attempt = 0; _thread.Start();
        }
    }

    /// <summary>Parada ordenada: cancela, cierra el socket, espera al hilo y descarta lo que quedaba en cola.</summary>
    public void Stop()
    {
        Thread? t; IAprsIsStream? s;
        lock (_lk)
        {
            t = _thread; s = _stream; if (t == null) return;
            if (_state != AprsIsState.Failed) SetState(AprsIsState.Stopping);
            _cts?.Cancel();
        }
        try { s?.Close(); } catch (Exception) { }
        t.Join(5000);
        lock (_lk)
        {
            var now = _clock.UtcNow; foreach (var g in _gq) _gOut.Add(new GateLineOutcome(g.Ticket, GateLineResult.Discarded, now, "conexión APRS-IS detenida antes de escribirse"));
            _refused += _queue.Count; _queue.Clear(); _gRefused += _gq.Count; _gq.Clear(); _thread = null; _stream = null;
            if (_state != AprsIsState.Failed) SetState(AprsIsState.Stopped);
        }
        FlushGateOutcomes();
    }

    private void FlushGateOutcomes()
    {
        List<GateLineOutcome> l; lock (_lk) { if (_gOut.Count == 0) return; l = _gOut.ToList(); _gOut.Clear(); }
        var h = GateOutcome; if (h == null) return;
        foreach (var o in l) { try { h(o); } catch (Exception) { } }
    }

    /// <summary>Cierra la conexion actual y vuelve a conectar (p. ej. tras cambiar el filtro). No abre una segunda conexion.</summary>
    public void Reconnect() { _reconnect = true; try { lock (_lk) _stream?.Close(); } catch (Exception) { } }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ envio
    /// <summary>Encola una linea propia («ORIGEN&gt;DEST,TCPIP*:info»). Se acepta con sesion verificada o mientras se (re)conecta; caduca si no sale a tiempo. No devuelve «enviada»
    /// hasta que el servidor la reciba: solo que quedo aceptada en la cola.</summary>
    public AprsIsSendResult Send(string line)
    {
        lock (_lk)
        {
            var now = _clock.UtcNow;
            if (_state == AprsIsState.ReadOnly) return Refuse("sesion no verificada (solo lectura): no se envia");
            if (_state is not (AprsIsState.Connected or AprsIsState.Connecting or AprsIsState.LoggingIn or AprsIsState.Backoff)) return Refuse("sin conexion");
            var err = AprsIsLineValidator.Validate(line, _ep.StationCallsign) ?? (line.Length > 510 ? "linea de mas de 510 caracteres" : null);
            if (err != null) return Refuse("linea no valida: " + err);
            foreach (var k in _recent.Where(kv => now - kv.Value > _o.DuplicateSuppress).Select(kv => kv.Key).ToList()) _recent.Remove(k);
            if (_recent.ContainsKey(line)) { _dups++; return new AprsIsSendResult(false, "duplicado reciente descartado"); }
            while (_sentTimes.Count > 0 && now - _sentTimes.Peek() > _o.RateWindow) _sentTimes.Dequeue();
            if (_sentTimes.Count + _queue.Count >= _o.MaxLinesPerWindow) return Refuse($"limite de envio ({_o.MaxLinesPerWindow} lineas por {_o.RateWindow.TotalSeconds:0} s)");
            if (_queue.Count >= _o.QueueLimit) return Refuse("cola llena");
            _queue.AddLast(new QItem(line, now + _o.QueueTtl)); _recent[line] = now;
            return new AprsIsSendResult(true, _state == AprsIsState.Connected ? "en cola de escritura" : "en cola; se escribira al conectar");
        }
        AprsIsSendResult Refuse(string why) { _refused++; return new AprsIsSendResult(false, why); }
    }

    /// <summary>Reenvio RF→IS: encola una linea de un tercero con su construccion q. Solo con sesion VERIFICADA (no se acumulan paquetes atrasados) y con su propia cola y limite.</summary>
    public AprsIsSendResult SendGated(string line)
    {
        lock (_lk)
        {
            var now = _clock.UtcNow;
            if (_state != AprsIsState.Connected) { _gRefused++; return new AprsIsSendResult(false, "sin sesion verificada: el reenvio no se encola"); }
            var err = AprsIsGateLine.Validate(line, _ep.LoginCallsign);
            if (err != null) { _gRefused++; return new AprsIsSendResult(false, "linea de reenvio no valida: " + err); }
            while (_gTimes.Count > 0 && now - _gTimes.Peek() > _o.RateWindow) _gTimes.Dequeue();
            if (_gTimes.Count + _gq.Count >= _o.GateMaxLinesPerWindow) { _gRefused++; return new AprsIsSendResult(false, "limite de reenvio"); }
            if (_gq.Count >= _o.GateQueueLimit) { _gRefused++; return new AprsIsSendResult(false, "cola de reenvio llena"); }
            var ticket = ++_gTicket; _gq.AddLast(new QItem(line, now + _o.GateQueueTtl, ticket));
            return new AprsIsSendResult(true, "en cola de escritura", ticket);
        }
    }

    // ------------------------------------------------------------------ estado
    public AprsIsStatus Status()
    {
        lock (_lk) return new AprsIsStatus(_state, $"{_ep.Host}:{_ep.Port}", _login, _serverName, _connectedSince, _attempt, _nextAttempt, _queue.Count, _sent, _received, _expired, _refused, _dups, _connections, _lastError, _gSent, _gRefused, _gq.Count, _ep.Filter);
    }

    public IReadOnlyList<AprsIsEvent> Events() { lock (_lk) return _events.ToList(); }

    // ------------------------------------------------------------------ hilo de conexion
    private void Run(CancellationToken ct)
    {
        try
        {
            if (!HostAllowed())
            {
                lock (_lk) { _lastError = "host remoto no permitido en esta etapa (AllowRemoteHosts=false)"; SetState(AprsIsState.Failed); Log("error", _lastError); }
                return;
            }
            int attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                lock (_lk) { _attempt = attempt; _nextAttempt = null; _login = AprsIsLogin.None; SetState(AprsIsState.Connecting); }
                IAprsIsStream? stream = null; string reason;
                var pass = _passcode();                                                      // antes de conectar: sin passcode no se abre ninguna conexion
                if (pass == null || !Regex.IsMatch(pass, "^-?[0-9]{1,6}$")) reason = "passcode no disponible o con formato invalido (se esperan digitos); no se conecta";
                else
                {
                    lock (_lk) _secret = pass;
                    try { stream = _connector.Connect(_ep.Host, _ep.Port, _o.ConnectTimeout, ct); reason = ""; }
                    catch (OperationCanceledException) { break; }
                    catch (Exception e) { reason = "no se pudo conectar: " + Scrub(e.GetType().Name + " " + e.Message); }
                }

                if (stream != null)
                {
                    var started = _clock.UtcNow;
                    lock (_lk) { _stream = stream; _connections++; }
                    try { reason = Session(stream, ct, pass!); }
                    catch (OperationCanceledException) { reason = "cancelado"; }
                    catch (Exception e) { reason = ct.IsCancellationRequested ? "cancelado" : "conexion perdida: " + Scrub(e.GetType().Name + " " + e.Message); }
                    lock (_lk) { _stream = null; _connectedSince = null; _login = AprsIsLogin.None; }
                    FlushGateOutcomes();
                    try { stream.Close(); } catch (Exception) { }
                    if (_stableReset || _clock.UtcNow - started >= _o.StableAfter) attempt = 0;      // solo una conexion estable reinicia la espera progresiva
                    _stableReset = false;
                }
                if (ct.IsCancellationRequested) break;
                attempt++;
                bool immediate = _reconnect; _reconnect = false;
                var wait = immediate ? TimeSpan.Zero : _o.Backoff(attempt, _rnd.NextDouble());
                lock (_lk) { _lastError = reason; _attempt = attempt; Log("aviso", reason + (immediate ? " (reconexion solicitada)" : $"; reintento {attempt} en {wait.TotalSeconds:0.##} s")); if (!immediate) { _nextAttempt = _clock.UtcNow + wait; SetState(AprsIsState.Backoff); } }
                WaitBackoff(wait, ct);
            }
        }
        catch (Exception e) { lock (_lk) { _lastError = "error interno: " + Scrub(e.GetType().Name + " " + e.Message); Log("error", _lastError); } }
        finally { lock (_lk) { if (_state != AprsIsState.Failed) SetState(AprsIsState.Stopped); } }
    }

    private bool HostAllowed()
    {
        if (_o.AllowRemoteHosts) return true;
        if (string.Equals(_ep.Host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(_ep.Host, out var ip) && IPAddress.IsLoopback(ip);
    }

    private void WaitBackoff(TimeSpan wait, CancellationToken ct)
    {
        var end = DateTime.UtcNow + wait;
        while (!ct.IsCancellationRequested && DateTime.UtcNow < end && !_reconnect)
        {
            lock (_lk) PurgeExpired(_clock.UtcNow);
            FlushGateOutcomes();
            ct.WaitHandle.WaitOne(20);
        }
        _reconnect = false;
    }

    private string Session(IAprsIsStream stream, CancellationToken ct, string? pass)
    {
        lock (_lk) SetState(AprsIsState.LoggingIn);
        var filter = string.IsNullOrWhiteSpace(_ep.Filter) ? "" : " filter " + _ep.Filter;
        stream.WriteLine($"user {_ep.LoginCallsign} pass {pass} vers {_o.Version}{filter}");       // unica linea con el passcode: no se registra ni se guarda
        pass = null;

        var deadline = _clock.UtcNow + _o.LoginTimeout; DateTimeOffset lastRx = _clock.UtcNow, lastTx = _clock.UtcNow, loggedAt = DateTimeOffset.MinValue; bool stableMarked = false;
        while (!ct.IsCancellationRequested && !_reconnect)
        {
            var now = _clock.UtcNow;
            var line = stream.ReadLine(50);
            if (line != null) { lastRx = now; HandleLine(line, now); }
            bool loggedIn; lock (_lk) loggedIn = _login != AprsIsLogin.None;
            if (!loggedIn) { if (now > deadline) return "sin respuesta de inicio de sesion (tiempo agotado)"; continue; }
            if (loggedAt == DateTimeOffset.MinValue) loggedAt = now;
            if (!stableMarked && now - loggedAt >= _o.StableAfter) { stableMarked = true; _stableReset = true; lock (_lk) _attempt = 0; }       // conexion estable: se olvidan los fallos anteriores
            if (now - lastRx > _o.IdleTimeout) return "el servidor no envia datos";
            if (_filterDirty) { string nf; lock (_lk) { _filterDirty = false; nf = _ep.Filter; } stream.WriteLine("#filter " + nf); lastTx = now; }          // filtro dinamico: estaciones oidas por RF
            bool canSend; lock (_lk) { PurgeExpired(now); canSend = _state == AprsIsState.Connected; }
            bool wrote = canSend && Drain(stream, now); FlushGateOutcomes();
            if (wrote) lastTx = now;
            if (now - lastTx > _o.KeepAlive) { stream.WriteLine("# keepalive"); lastTx = now; }
        }
        return ct.IsCancellationRequested ? "cancelado" : "reconexion solicitada";
    }

    private bool Drain(IAprsIsStream stream, DateTimeOffset now)
    {
        bool any = false;
        for (int i = 0; i < 10; i++)
        {
            string? line; long ticket = 0;
            bool gated = false;
            lock (_lk)
            {
                if (_queue.Count > 0) { line = _queue.First!.Value.Line; _queue.RemoveFirst(); _sentTimes.Enqueue(now); }
                else if (_gq.Count > 0) { var g = _gq.First!.Value; line = g.Line; ticket = g.Ticket; _gq.RemoveFirst(); _gTimes.Enqueue(now); gated = true; }
                else break;
            }
            try { stream.WriteLine(line); }
            catch (Exception e) { if (gated) lock (_lk) _gOut.Add(new GateLineOutcome(ticket, GateLineResult.WriteFailed, _clock.UtcNow, "falló la escritura en la conexión: " + Scrub(e.GetType().Name))); throw; }
            lock (_lk) { if (gated) { _gSent++; _gOut.Add(new GateLineOutcome(ticket, GateLineResult.Written, _clock.UtcNow, "escrito en la conexión")); } else _sent++; }
            any = true;
        }
        return any;
    }

    private void PurgeExpired(DateTimeOffset now)
    {
        for (var g = _gq.First; g != null;)
        {
            var gn = g.Next;
            if (g.Value.Expires <= now) { _gq.Remove(g); _expired++; _gOut.Add(new GateLineOutcome(g.Value.Ticket, GateLineResult.Expired, now, "caducó en la cola de reenvío sin escribirse (la conexión no estuvo disponible a tiempo)")); }
            g = gn;
        }
        for (var n = _queue.First; n != null;)
        {
            var next = n.Next;
            if (n.Value.Expires <= now) { _queue.Remove(n); _expired++; Log("aviso", "linea descartada por caducidad en la cola"); }
            n = next;
        }
    }

    private void HandleLine(string line, DateTimeOffset now)
    {
        if (line.StartsWith('#'))
        {
            var m = Regex.Match(line, @"^#\s*logresp\s+(\S+)\s+(verified|unverified)(?:,?\s*server\s+(\S+))?", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                lock (_lk)
                {
                    bool ok = m.Groups[2].Value.Equals("verified", StringComparison.OrdinalIgnoreCase);
                    _login = ok ? AprsIsLogin.Verified : AprsIsLogin.Unverified; _serverName = m.Groups[3].Success ? m.Groups[3].Value : _serverName; _connectedSince = now;
                    Log(ok ? "info" : "aviso", ok ? $"sesion verificada en {_serverName}" : $"sesion NO verificada en {_serverName}: solo lectura");
                    SetState(ok ? AprsIsState.Connected : AprsIsState.ReadOnly);
                }
            }
            return;
        }
        var pkt = AprsIsPacket.TryParse(line, now);
        lock (_lk) _received++;
        if (pkt == null) return;
        try { PacketReceived?.Invoke(pkt); } catch (Exception e) { lock (_lk) Log("error", "un receptor de paquetes fallo: " + Scrub(e.GetType().Name)); }
    }

    // ------------------------------------------------------------------ utilidades (dentro del cerrojo cuando se indica)
    private void SetState(AprsIsState s)
    {
        if (_state == s) return;
        _state = s; Log("estado", s.ToString());
        var h = StateChanged; if (h != null) ThreadPool.QueueUserWorkItem(_ => { try { h(s); } catch (Exception) { } });
    }

    private string Scrub(string text)
    {
        var secret = _secret;
        if (!string.IsNullOrEmpty(secret)) text = text.Replace(secret, "***");
        return Regex.Replace(text, @"\bpass\s+\S+", "pass ***", RegexOptions.IgnoreCase);
    }

    private void Log(string level, string text)
    {
        _events.Add(new AprsIsEvent(_clock.UtcNow, level, Scrub(text)));
        if (_events.Count > 200) _events.RemoveRange(0, _events.Count - 200);
    }
}

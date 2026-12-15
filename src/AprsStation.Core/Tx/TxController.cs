using AprsStation.Core.Model;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Tx;

public sealed record PrepareResult(bool Ok, IReadOnlyList<Issue> Issues);
public sealed record EnableResult(bool Enabled, string Message);

/// <summary>AUTORIDAD UNICA sobre la transmision. La interfaz grafica, los perfiles y Dire Wolf piden; este controlador decide.
/// <list type="bullet">
/// <item>Siempre arranca en <see cref="TxState.Disabled"/>. No guarda ni recupera nada: no hay autorizacion persistente, ni siquiera el
/// indicador <c>tx.enabled</c> del perfil (que solo es configuracion) puede habilitar TX por si mismo.</item>
/// <item>Camino unico: Disabled → <see cref="Prepare"/> (requisitos) → Ready → <see cref="Enable"/> (confirmacion explicita del operador)
/// → Enabled → <see cref="RequestTransmit"/> → Transmitting → Enabled. Cualquier fallo → Blocked, que solo sale por <see cref="ResetBlock"/> hacia Disabled.</item>
/// <item><see cref="DisableTx"/> es prioritaria: desde cualquier estado invalida de inmediato las nuevas solicitudes y pide detener la actual.
/// Que se haya SOLICITADO la parada no equivale a una liberacion fisica del PTT: ver <see cref="StopReport"/>.</item>
/// </list>
/// Sin hilos, servicios ni temporizadores propios: el anfitrion llama a <see cref="Tick"/> y <see cref="CheckEnvironment"/> periodicamente.
/// Los contadores de limites viven solo en memoria (un reinicio los pone a cero).</summary>
public sealed class TxController
{
    public static readonly TimeSpan DefaultAuthorizationTtl = TimeSpan.FromHours(4);
    private static readonly TimeSpan WatchdogGrace = TimeSpan.FromSeconds(2);
    private const int MaxAudit = 500;
    private const double MaxWaitAllowance = 120;

    private readonly object _lk = new();
    private readonly ITxTransport _transport;
    private readonly IClock _clock;
    private readonly TimeSpan _ttl;
    private volatile bool _disableRequested;

    private TxState _state = TxState.Disabled;
    private string _reason = "TX deshabilitado (estado inicial)";
    private Profile? _profile;                       // copia congelada al preparar: guardar el perfil no cambia lo autorizado
    private DateTimeOffset? _authorizedUntil;
    private Guid? _starting;                         // solicitud que el controlador esta entregando al transporte ahora mismo (unica via valida de arranque)
    private Guid? _active;
    private DateTimeOffset _activeStart;
    private double _activeMax;
    private readonly Queue<DateTimeOffset> _starts = new();
    private DateTimeOffset? _lastEnd;                // fin de la ultima transmision PROPIA (base de la separacion minima)
    // Retransmisiones del digipeater: cuentas APARTE (no consumen ni sufren la separacion ni el cupo de las emisiones propias)
    private readonly Queue<DateTimeOffset> _digiStarts = new();
    private DateTimeOffset? _lastDigiEnd; private bool _activeDigi;
    private StopReport? _lastStop;
    private bool _pttReleasePending;
    private readonly List<TxAuditEntry> _audit = new();

    public event Action<TxState, TxState, string>? StateChanged;
    /// <summary>Se dispara al final de cada <see cref="Tick"/>, FUERA del cerrojo: la cola unica de TX lo usa como reloj para despachar. Nunca debe lanzar.</summary>
    public event Action? Ticked;
    /// <summary>Hora del controlador (su reloj).</summary>
    public DateTimeOffset Now => _clock.UtcNow;

    public TxController(ITxTransport transport, IClock? clock = null, TimeSpan? authorizationTtl = null)
    {
        _transport = transport; _clock = clock ?? new SystemClock(); _ttl = authorizationTtl ?? DefaultAuthorizationTtl;
        Log("inicio", "controlador creado: TX deshabilitado" + (transport.IsSimulated ? " (transporte SIMULADO)" : ""));
    }

    public TxState State { get { lock (_lk) return _state; } }
    public string Reason { get { lock (_lk) return _reason; } }
    public IReadOnlyList<TxAuditEntry> AuditLog() { lock (_lk) return _audit.ToList(); }

    // ------------------------------------------------------------------ habilitacion
    /// <summary>Comprueba todos los requisitos (perfil, modalidad, audio, PTT, limites) y, si se cumplen, pasa a Ready. No habilita.</summary>
    public PrepareResult Prepare(Profile profile, TxEnvironment env)
    {
        lock (_lk)
        {
            if (_state == TxState.Blocked) return Refuse("TX bloqueado: " + _reason + ". Restablezca el bloqueo primero.");
            if (_state is TxState.Enabled or TxState.Transmitting) return Refuse("TX ya está habilitado; desactívelo antes de volver a preparar.");
            if (_pttReleasePending) return Refuse("Hay una parada sin liberación física confirmada del PTT: confírmela antes de preparar TX.");
            var issues = TxReadiness.Evaluate(profile, env);
            if (issues.Any(i => i.Severity == Severity.Error))
            {
                Log("preparar-rechazado", string.Join("; ", issues.Select(i => i.Code)));
                SetState(TxState.Disabled, "no se cumplen los requisitos de TX");
                return new PrepareResult(false, issues);
            }
            if (_transport is ITxPreparable tp)
            {
                string? why;
                try { why = tp.PrepareForTx(profile); } catch (Exception e) { why = e.Message; }
                if (why != null)
                {
                    Log("preparar-rechazado", "PTT: " + why);
                    SetState(TxState.Disabled, "no se pudo dejar el PTT en estado seguro");
                    return new PrepareResult(false, new[] { new Issue(Severity.Error, "ptt", "arm", "PTT no preparado: " + why) });
                }
            }
            _profile = TxReadiness.Clone(profile);
            SetState(TxState.Ready, "requisitos cumplidos; falta la confirmación explícita del operador");
            return new PrepareResult(true, issues);
        }

        PrepareResult Refuse(string msg) { Log("preparar-rechazado", msg); return new PrepareResult(false, new[] { new Issue(Severity.Error, "tx", "state", msg) }); }
    }

    /// <summary>Confirmacion EXPLICITA del operador: debe teclear su indicativo completo (con SSID). Vuelve a verificar los dispositivos.
    /// La autorizacion vive solo en memoria y caduca (<see cref="DefaultAuthorizationTtl"/> por defecto).</summary>
    public EnableResult Enable(string typedCallsign, TxEnvironment env)
    {
        lock (_lk)
        {
            if (_state != TxState.Ready || _profile == null) return Deny($"No se puede habilitar desde el estado {_state}: primero deben cumplirse los requisitos (Prepare).");
            var dev = TxReadiness.CheckDevices(_profile, env).Where(i => i.Severity == Severity.Error).ToList();
            if (dev.Count > 0) { _profile = null; SetState(TxState.Disabled, "dispositivos no disponibles al habilitar"); return Deny("Dispositivos no disponibles: " + dev[0].Message); }
            if (_transport is ITxPreparable tp && !tp.IsReadyForTx) { _profile = null; SetState(TxState.Disabled, "el PTT ya no está en estado inactivo verificado"); return Deny("El PTT no está en estado inactivo verificado: prepare TX de nuevo."); }
            if (!string.Equals((typedCallsign ?? "").Trim(), _profile.Station.FullCallsign, StringComparison.OrdinalIgnoreCase))
                return Deny($"Confirmación incorrecta: escriba exactamente el indicativo {_profile.Station.FullCallsign}.");
            _authorizedUntil = _clock.UtcNow + _ttl; OperatorDisabled = false;
            SetState(TxState.Enabled, $"habilitado por el operador hasta {_authorizedUntil:u} (en memoria; no se guarda)");
            return new EnableResult(true, "TX habilitado.");
        }

        EnableResult Deny(string msg) { Log("habilitar-rechazado", msg); return new EnableResult(false, msg); }
    }

    // ------------------------------------------------------------------ solicitudes
    public TxDecision RequestTransmit(TxRequest req)
    {
        if (_disableRequested) return Reject(TxRejectCode.Disabling, "Se está desactivando TX: solicitud rechazada.");
        lock (_lk)
        {
            if (_disableRequested) return Reject(TxRejectCode.Disabling, "Se está desactivando TX: solicitud rechazada.");
            var now = _clock.UtcNow;
            ExpireIfNeeded(now);
            if (_state == TxState.Transmitting) return Reject(TxRejectCode.Busy, "Ya hay una transmisión en curso.");
            if (_state != TxState.Enabled || _profile == null) return Reject(_authorizedUntil == null && _reason.StartsWith("autorización expirada") ? TxRejectCode.AuthorizationExpired : TxRejectCode.NotEnabled, $"TX no está habilitado (estado: {_state}).");
            if (req == null || double.IsNaN(req.DurationSeconds) || double.IsInfinity(req.DurationSeconds) || req.DurationSeconds <= 0)
                return Reject(TxRejectCode.InvalidRequest, "Duración de la solicitud inválida.");
            var lim = _profile.Tx.Safety; bool digi = req.Kind == TxKind.Digipeat;
            if (req.DurationSeconds > lim.MaxTransmitSeconds) return Reject(TxRejectCode.TooLong, $"Duración {req.DurationSeconds:0.#} s mayor que el máximo {lim.MaxTransmitSeconds} s.");
            if (digi)
            {
                var dg = _profile.Tx.Digipeater;
                if (!dg.Enabled) return Reject(TxRejectCode.DigipeaterOff, "El digipeater está apagado: no se retransmite.");
                while (_digiStarts.Count > 0 && now - _digiStarts.Peek() >= TimeSpan.FromHours(1)) _digiStarts.Dequeue();
                if (_digiStarts.Count >= dg.EffectivePerHour()) return Reject(TxRejectCode.DigipeatLimit, $"Límite de {dg.EffectivePerHour()} retransmisiones por hora alcanzado.");
                if (_digiStarts.Count(x => now - x < TimeSpan.FromMinutes(1)) >= dg.MaxPerMinute) return Reject(TxRejectCode.DigipeatLimit, $"Límite de {dg.MaxPerMinute} retransmisiones por minuto alcanzado.");
            }
            if (!digi && _lastEnd is DateTimeOffset end && now - end < TimeSpan.FromSeconds(lim.MinSecondsBetweenTransmissions))
            {
                var wait = end + TimeSpan.FromSeconds(lim.MinSecondsBetweenTransmissions) - now;
                return Reject(TxRejectCode.TooSoon, $"Separación mínima de {lim.MinSecondsBetweenTransmissions} s: espere {Math.Ceiling(wait.TotalSeconds)} s.", retry: wait);
            }
            while (_starts.Count > 0 && now - _starts.Peek() >= TimeSpan.FromHours(1)) _starts.Dequeue();
            if (!digi && _starts.Count >= lim.MaxTransmissionsPerHour)
            {
                var wait = _starts.Peek() + TimeSpan.FromHours(1) - now;
                return Reject(TxRejectCode.HourlyLimit, $"Límite de {lim.MaxTransmissionsPerHour} transmisiones por hora alcanzado.", retry: wait);
            }

            var id = req.OperationId ?? Guid.NewGuid();
            TxStartResult sr;
            _starting = id;
            try { sr = _transport.Start(id, req); }
            catch (Exception e) { Block("el transporte falló al iniciar: " + e.Message); return Reject(TxRejectCode.TransportFailed, "El transporte falló al iniciar: " + e.Message); }
            finally { _starting = null; }
            if (!sr.Started) { Block("el transporte no inició la transmisión: " + sr.Detail); return Reject(TxRejectCode.TransportFailed, "El transporte no inició la transmisión: " + sr.Detail); }
            (digi ? _digiStarts : _starts).Enqueue(now); _active = id; _activeDigi = digi; _activeStart = now; _activeMax = lim.MaxTransmitSeconds + Math.Clamp(double.IsFinite(req.WaitAllowanceSeconds) ? req.WaitAllowanceSeconds : 0, 0, MaxWaitAllowance);
            SetState(TxState.Transmitting, $"{req.Kind}: {req.Description} ({req.DurationSeconds:0.#} s)");
            return new TxDecision(true, TxRejectCode.None, "Aceptada.", id);
        }

        TxDecision Reject(TxRejectCode code, string msg, TimeSpan? retry = null) { Log("solicitud-rechazada", $"{code}: {msg}"); return new TxDecision(false, code, msg, null, retry); }
    }

    /// <summary>El transporte avisa del fin de una transmision.</summary>
    public bool CompleteTransmission(Guid id, TxOutcome outcome, string? detail = null)
    {
        lock (_lk)
        {
            if (_active != id) { Log("fin-ignorado", $"{id}: no es la transmisión activa"); return false; }
            _active = null; if (_activeDigi) _lastDigiEnd = _clock.UtcNow; else _lastEnd = _clock.UtcNow;
            Log("fin", $"{outcome} {detail}");
            if (_state != TxState.Transmitting) return true;       // ya se desactivó o bloqueó: solo se registra
            if (outcome == TxOutcome.Failed) { StopInternal("la transmisión terminó con error"); Block("la transmisión falló: " + detail); }
            else SetState(TxState.Enabled, "transmisión finalizada");
            return true;
        }
    }

    // ------------------------------------------------------------------ digipeater
    /// <summary>Aplica en vivo SOLO los ajustes del digipeater a lo autorizado (interruptor rapido). No concede ni renueva ninguna autorizacion de TX. Al apagarlo retira la retransmision entregada que aun no activo el PTT.</summary>
    public void UpdateDigipeater(DigipeaterSettings settings)
    {
        lock (_lk)
        {
            if (_profile != null) _profile.Tx.Digipeater = settings.Copy();
            Log("digipeater", settings.Enabled ? "encendido" : "apagado");
            if (settings.Enabled || _state != TxState.Transmitting || !_activeDigi || _active is not Guid id || _transport is not ITxCancellable c) return;
            try { if (!c.CancelUnkeyed(id, "digipeater apagado")) return; }          // ya activo el PTT: termina
            catch (Exception e) { _active = null; Block(e.Message); return; }          // sin PTT comprobado: estado seguro
            _active = null; SetState(TxState.Enabled, "retransmisión cancelada antes de activar el PTT: digipeater apagado");
        }
    }

    /// <summary>Fin de la ultima retransmision: las emisiones propias dejan despues la espera de silencio habitual.</summary>
    public DateTimeOffset? LastDigipeatEnd { get { lock (_lk) return _lastDigiEnd; } }

    public int DigipeatsLastHour() { lock (_lk) { var now = _clock.UtcNow; return _digiStarts.Count(x => now - x < TimeSpan.FromHours(1)); } }

    // ------------------------------------------------------------------ parada prioritaria y estado seguro
    /// <summary>ORDEN PRIORITARIA. Desde cualquier estado: invalida al instante las nuevas solicitudes, pide detener la transmision en curso y
    /// borra la autorizacion. Devuelve un informe que NO presenta la solicitud como liberacion fisica salvo confirmacion real del transporte.</summary>
    /// <summary>true si el operador desactivo TX a proposito: la habilitacion automatica al iniciar NO lo vuelve a habilitar hasta que el operador lo habilite de nuevo.</summary>
    public bool OperatorDisabled { get; private set; }

    public StopReport DisableTx(string reason = "orden del operador")
    {
        OperatorDisabled = true; _disableRequested = true;                    // visible de inmediato para solicitudes concurrentes, antes de tomar el cerrojo
        try
        {
            lock (_lk)
            {
                StopReport? report = null;
                if (_state == TxState.Transmitting || _active != null) report = StopInternal(reason);
                if (_state != TxState.Blocked) SetState(TxState.Disabled, "TX desactivado: " + reason);
                _authorizedUntil = null; _profile = null;
                Log("desactivar", $"{reason}; {(report?.Text ?? "sin transmisión en curso")}");
                return report ?? new StopReport(false, _transport.IsSimulated, false, "Sin transmisión en curso: nada que detener.");
            }
        }
        finally { _disableRequested = false; }
    }

    /// <summary>Cualquier error, perdida de dispositivo o desconexion del controlador: estado seguro (Blocked) y parada solicitada.</summary>
    public void ReportFault(string reason)
    {
        lock (_lk)
        {
            if (_state == TxState.Transmitting || _active != null) StopInternal(reason);
            Block(reason);
        }
    }

    /// <summary>Vuelve a comprobar audio y PTT de lo preparado. Si falta alguno: Blocked (y parada si se transmitia). true = todo presente.</summary>
    public bool CheckEnvironment(TxEnvironment env)
    {
        lock (_lk)
        {
            if (_profile == null || _state is TxState.Disabled or TxState.Blocked) return true;
            var lost = TxReadiness.CheckDevices(_profile, env).Where(i => i.Severity == Severity.Error).ToList();
            if (lost.Count == 0) return true;
            if (_state == TxState.Transmitting || _active != null) StopInternal("pérdida de dispositivo");
            Block("pérdida de dispositivo: " + lost[0].Message);
            return false;
        }
    }

    /// <summary>Vigilancia periodica: caducidad de la autorizacion y limite de duracion de la transmision en curso (perro guardian).</summary>
    public void Tick()
    {
        lock (_lk)
        {
            var now = _clock.UtcNow;
            ExpireIfNeeded(now);
            if (_state == TxState.Transmitting && now - _activeStart > TimeSpan.FromSeconds(_activeMax) + WatchdogGrace)
            {
                StopInternal("perro guardián: duración máxima superada");
                Block($"perro guardián: la transmisión superó {_activeMax:0.#} s; el PTT podría seguir activo");
            }
            (_transport as ITxTickable)?.Tick();      // avanza la secuencia del transporte (unica via de avance)
        }
        try { Ticked?.Invoke(); } catch (Exception) { }
    }

    /// <summary>Guardar o cambiar el perfil invalida lo autorizado: hay que preparar y confirmar de nuevo.</summary>
    public void NotifyProfileChanged()
    {
        lock (_lk)
        {
            if (_state == TxState.Transmitting) { DisableTx("perfil modificado"); return; }
            if (_state is TxState.Ready or TxState.Enabled) { _authorizedUntil = null; _profile = null; SetState(TxState.Disabled, "perfil modificado: se requiere preparar y confirmar de nuevo"); }
        }
    }

    /// <summary>El transporte confirma que el PTT quedo liberado fisicamente.</summary>
    public void ConfirmPttReleased()
    {
        lock (_lk)
        {
            _pttReleasePending = false;
            _lastStop = new StopReport(true, false, true, "Liberación del PTT confirmada por el transporte.");
            Log("ptt-liberado", "confirmado por el transporte");
        }
    }

    /// <summary>Accion explicita del operador: Blocked → Disabled (nunca directamente a Enabled).</summary>
    public EnableResult ResetBlock(string operatorNote)
    {
        lock (_lk)
        {
            if (_state != TxState.Blocked) return new EnableResult(false, $"No hay bloqueo que restablecer (estado: {_state}).");
            if (_pttReleasePending) return new EnableResult(false, "No se puede restablecer: la liberación física del PTT no está confirmada.");
            _profile = null; _authorizedUntil = null;
            SetState(TxState.Disabled, "bloqueo restablecido por el operador: " + operatorNote);
            return new EnableResult(true, "Bloqueo restablecido. TX sigue deshabilitado.");
        }
    }

    /// <summary>Un transporte solo puede arrancar una transmision mientras el controlador se la esta entregando (dentro de <c>RequestTransmit</c>, con el
    /// mismo identificador). Llamar al transporte directamente falla: no hay otra via para empezar a transmitir.</summary>
    internal Profile? AuthorizedProfile { get { lock (_lk) return _state == TxState.Enabled ? _profile : null; } }
    /// <summary>Perfil autorizado tambien mientras se transmite: una retransmision que llega entonces espera su turno en la cola en vez de perderse.</summary>
    internal Profile? QueueableProfile { get { lock (_lk) return _state is TxState.Enabled or TxState.Transmitting ? _profile : null; } }

    /// <summary>Perfil autorizado SOLO mientras hay una transmision en curso del controlador (lo consulta la linea PTT antes de activarse).</summary>
    internal Profile? TransmittingProfile { get { lock (_lk) return _state == TxState.Transmitting && _active != null ? _profile : null; } }

    internal bool IsStartAuthorized(Guid requestId)
    {
        lock (_lk) return _starting == requestId && _state == TxState.Enabled;
    }

    public TxStatus Status()
    {
        lock (_lk)
        {
            var now = _clock.UtcNow;
            while (_starts.Count > 0 && now - _starts.Peek() >= TimeSpan.FromHours(1)) _starts.Dequeue();
            DateTimeOffset? next = null;
            if (_profile != null)
            {
                var lim = _profile.Tx.Safety;
                if (_lastEnd is DateTimeOffset e) next = e + TimeSpan.FromSeconds(lim.MinSecondsBetweenTransmissions);
                if (_starts.Count >= lim.MaxTransmissionsPerHour) { var h = _starts.Peek() + TimeSpan.FromHours(1); if (next == null || h > next) next = h; }
                if (next != null && next < now) next = null;
            }
            return new TxStatus(_state, _reason, _authorizedUntil, _starts.Count, next, _transport.IsSimulated, _lastStop, _pttReleasePending);
        }
    }

    // ------------------------------------------------------------------ internos (siempre dentro del cerrojo)
    private StopReport StopInternal(string reason)
    {
        bool sim = _transport.IsSimulated;
        var id = _active; _active = null; if (_activeDigi) _lastDigiEnd = _clock.UtcNow; else _lastEnd = _clock.UtcNow;
        TxStopResult r;
        try { r = _transport.RequestStop(id, reason); }
        catch (Exception e)
        {
            _pttReleasePending = !sim;
            _lastStop = new StopReport(false, sim, false, "La solicitud de parada FALLÓ: " + e.Message + ". El PTT podría seguir activo.");
            Block("no se pudo solicitar la parada: " + e.Message);
            return _lastStop;
        }
        bool confirmed = r.Requested && r.PhysicalReleaseConfirmed && !sim;
        _pttReleasePending = r.Requested && !sim && !confirmed;
        string text = sim ? "Parada SOLICITADA (SIMULADA: no hay PTT físico; no es una liberación confirmada)."
                    : confirmed ? "Liberación del PTT confirmada por el transporte."
                    : "Parada SOLICITADA; la liberación física del PTT NO está confirmada todavía.";
        _lastStop = new StopReport(r.Requested, sim, confirmed, text + (string.IsNullOrEmpty(r.Detail) ? "" : " " + r.Detail));
        Log("parada", $"{reason}: {_lastStop.Text}");
        return _lastStop;
    }

    private void Block(string reason)
    {
        _authorizedUntil = null; _profile = null;
        SetState(TxState.Blocked, reason);
    }

    private void ExpireIfNeeded(DateTimeOffset now)
    {
        if (_state == TxState.Enabled && _authorizedUntil is DateTimeOffset until && now >= until)
        {
            _authorizedUntil = null; _profile = null;
            SetState(TxState.Disabled, "autorización expirada: confirme de nuevo");
        }
    }

    private void SetState(TxState to, string reason)
    {
        var from = _state; _state = to; _reason = reason;        Log("estado", $"{from} → {to}: {reason}");
        if (to is TxState.Disabled or TxState.Blocked && _transport is ITxPreparable tp)
        {
            try { tp.Disarm(); }
            catch (Exception e)
            {
                _pttReleasePending = !_transport.IsSimulated;          // sin lectura de PTT inactivo: hace falta confirmacion del operador antes de volver a preparar
                Log("ptt-sin-confirmar", e.Message);
            }
        }
        StateChanged?.Invoke(from, to, reason);
    }

    private void Log(string ev, string detail)
    {
        _audit.Add(new TxAuditEntry(_clock.UtcNow, ev, detail));
        if (_audit.Count > MaxAudit) _audit.RemoveRange(0, _audit.Count - MaxAudit);
    }
}

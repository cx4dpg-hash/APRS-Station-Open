namespace AprsStation.Core.Tx;

public enum TxStage { Authorization, Validation, Channel, Modulation, Limits, Controller, Accepted }

public sealed record SubmitResult(bool Accepted, TxStage Stage, string Message, TxDecision? Decision = null, ValidatedFrame? Frame = null)
{
    /// <summary>true si no salio de inmediato: quedo en la COLA UNICA esperando el fin de la actividad APRS, la separacion minima o su turno.</summary>
    public bool Queued { get; init; }
    public Guid? OperationId { get; init; }
}

/// <summary>Estado de la cola unica de TX para la interfaz.</summary>
public sealed record TxQueueStatus(int Count, string? WaitText, string? Head, ActivitySnapshot? Activity, int QuietSeconds, long Expired, long Sent)
{
    public bool Waiting => Count > 0;
}

/// <summary>Camino de una trama hacia la antena y COLA UNICA de TX (manual, automatica, mensajes e iGate APRS-IS → RF entran todas por aqui; hay una sola autoridad sobre el PTT: el <see cref="TxController"/>).
/// <para>Autorizacion vigente → validacion estricta → modulacion (gen_packets) → limites → <b>cola</b>. La cola despacha UN paquete cada vez cuando el controlador esta libre, se cumplio la separacion minima y la politica de
/// actividad APRS lo permite (DCD inactivo y 5 s continuos de silencio; ver <see cref="AprsActivityTracker"/>); si aparece actividad durante la espera, se vuelve a esperar. Los paquetes <b>vencen</b> (por tipo) y la cola esta acotada,
/// sin duplicados. Una trama invalida o sin autorizacion se rechaza ANTES de modular; el motor no tiene otra via hacia el transporte que el controlador.</para></summary>
public sealed class TxEngine
{
    public const int AmplitudePercent = 50, MaxQueue = 20, MaxQueuedDigipeats = 5;
    private readonly TxController _controller; private readonly IAfskModulator _modulator; private readonly AppTxTransport _transport;
    private readonly object _qlk = new(); private readonly List<Pending> _q = new();
    private long _expired, _sent; private DateTimeOffset? _notBefore; private string? _gapText;

    private sealed class Pending
    {
        public Guid Id; public TxRequest Req = null!; public TxKind Kind; public string Description = ""; public string Key = ""; public DateTimeOffset Enqueued, Expires; public TxActivityContext? Ctx; public int Prio;
    }

    /// <summary>Segundos que un paquete puede esperar en la cola antes de vencer, por tipo (un mensaje espera mas que un reenvio o una baliza, que se repiten solos).</summary>
    public static int ExpirySeconds(TxKind k) => k switch { TxKind.Manual => 180, TxKind.Message => 300, TxKind.Beacon => 120, TxKind.IgateToRf => 90, _ => 30 };
    private static int Priority(TxKind k) => k switch { TxKind.Digipeat => 0, TxKind.Manual => 1, TxKind.Message => 2, TxKind.IgateToRf => 3, TxKind.Beacon => 4, _ => 5 };

    public TxEngine(TxController controller, IAfskModulator modulator, AppTxTransport transport)
    { _controller = controller; _modulator = modulator; _transport = transport; _controller.Ticked += Dispatch; }

    public SubmitResult Submit(string? frameText, TxKind kind, string description)
    {
        var profile = _controller.AuthorizedProfile;
        if (profile == null) return new SubmitResult(false, TxStage.Authorization, $"TX no está habilitado (estado: {_controller.State}); no se genera audio.");
        if (kind == TxKind.Digipeat) return new SubmitResult(false, TxStage.Validation, "Las retransmisiones de otras estaciones solo entran por SubmitDigipeat.");

        var (frame, issues) = TncFrameValidator.Validate(frameText, profile.Station.FullCallsign);
        if (frame == null) return new SubmitResult(false, TxStage.Validation, "Trama rechazada: " + string.Join(" ", issues.Select(i => i.Message)));
        return Continue(profile, frame, kind, description);
    }

    /// <summary>Retransmision de una trama de OTRA estacion (digipeater): misma autorizacion, cola, modulacion y controlador que cualquier trama. Cambian la validacion (origen ajeno y «*») y los tiempos: tiene la maxima prioridad,
    /// sale en cuanto no hay portadora (sin espera de silencio ni separacion minima), caduca pronto y tiene sus propios limites en el controlador.</summary>
    public SubmitResult SubmitDigipeat(string? frameText, string description)
    {
        var profile = _controller.QueueableProfile;
        if (profile == null) return new SubmitResult(false, TxStage.Authorization, $"TX no está habilitado (estado: {_controller.State}); no se genera audio.");
        var (frame, issues) = TncFrameValidator.ValidateRepeat(frameText);
        if (frame == null) return new SubmitResult(false, TxStage.Validation, "Trama rechazada: " + string.Join(" ", issues.Select(i => i.Message)));
        if (!profile.Tx.Digipeater.Enabled) return new SubmitResult(false, TxStage.Authorization, "El digipeater está apagado.");
        return Continue(profile, frame, TxKind.Digipeat, description);
    }

    /// <summary>Descarta las retransmisiones que todavia no empezaron (al apagar el digipeater).</summary>
    public void CancelDigipeats(string reason)
    {
        List<Pending> l; lock (_qlk) { l = _q.Where(p => p.Kind == TxKind.Digipeat).ToList(); _q.RemoveAll(p => p.Kind == TxKind.Digipeat); }
        foreach (var p in l) Record(p.Id, TxActivityStage.Cancelled, "cancelada: " + reason, p.Ctx);
    }

    private SubmitResult Continue(Model.Profile profile, ValidatedFrame frame, TxKind kind, string description)
    {
        bool digi = kind == TxKind.Digipeat; var received = _controller.Now;      // la caducidad de una retransmision cuenta desde antes de modular
        int level = profile.Tx.AudioLevelPercent is >= 5 and <= 100 ? profile.Tx.AudioLevelPercent : AmplitudePercent;
        if (digi && ImmediateState() == ChannelState.Unknown)
            return Refused(profile, frame, kind, description, level, 0, new SubmitResult(false, TxStage.Channel, "Estado del canal no fiable (" + ((_transport.Monitor as IImmediateChannel)?.ImmediateReason ?? "sin detección") + "): no se retransmite sin comprobarlo.", Frame: frame));
        if (_transport.Monitor.State == ChannelState.Unknown)         // solo monitores que NO siguen la politica de silencio (nunca el del motor): sin informacion no se transmite
            return Refused(profile, frame, kind, description, level, 0, new SubmitResult(false, TxStage.Channel, "No hay detector de canal operativo: no se transmite sin comprobar el canal.", Frame: frame));

        AfskAudio audio;
        try { audio = _modulator.Modulate(frame, level); }
        catch (ModulationException e) { return Refused(profile, frame, kind, description, level, 0, new SubmitResult(false, TxStage.Modulation, "Modulación rechazada: " + e.Message, Frame: frame)); }
        catch (Exception e) { return Refused(profile, frame, kind, description, level, 0, new SubmitResult(false, TxStage.Modulation, "Fallo del modulador: " + e.Message, Frame: frame)); }

        double planned = profile.Tx.TxDelayMs / 1000.0 + audio.DurationSeconds + profile.Tx.TxTailMs / 1000.0;
        var ctx = TxActivityContext.From(frame, kind, description, profile, level, planned, _transport.IsSimulated);
        DateTimeOffset? deadline = digi ? received + TimeSpan.FromSeconds(profile.Tx.Digipeater.EffectiveExpirySeconds()) : null;
        var prep = new PreparedTransmission(frame, audio, profile.Audio.Output, profile.Tx.TxDelayMs, profile.Tx.TxTailMs, ctx) { Immediate = digi, Deadline = deadline };
        if (prep.KeyedSeconds > profile.Tx.Safety.MaxTransmitSeconds)
            return Refused(profile, frame, kind, description, level, planned, new SubmitResult(false, TxStage.Limits, $"Con PTT la transmisión duraría {prep.KeyedSeconds:0.0} s, más que el máximo de {profile.Tx.Safety.MaxTransmitSeconds} s.", Frame: frame));

        var id = Guid.NewGuid(); string key = kind + "|" + frame.Text;
        var req = new TxRequest(kind, prep.KeyedSeconds, description) { Payload = prep, WaitAllowanceSeconds = _transport.Csma.WaitTimeoutSeconds + 5, OperationId = id };
        var now = _controller.Now;

        lock (_qlk)
        {
            if (_q.Any(p => p.Key == key)) return Refused(profile, frame, kind, description, level, planned, new SubmitResult(false, TxStage.Limits, "Ya hay una igual esperando en la cola de TX (se evitan duplicados).", Frame: frame));
            if (digi ? !_q.Any(p => p.Kind == TxKind.Digipeat) && CanDispatchDigipeat() : _q.Count == 0 && CanDispatchNow())
            {
                var d = _controller.RequestTransmit(req);
                if (d.Accepted) { _sent++; return new SubmitResult(true, TxStage.Accepted, "Aceptada por el controlador.", d, frame) { OperationId = id }; }
                if (d.Code is not (TxRejectCode.Busy or TxRejectCode.TooSoon or TxRejectCode.HourlyLimit))
                    return Refused(profile, frame, kind, description, level, planned, new SubmitResult(false, TxStage.Controller, d.Message, d, frame));
                if (d.Code == TxRejectCode.TooSoon && d.RetryAfter is TimeSpan ra) { _notBefore = _controller.Now + ra; _gapText = "Esperando la separación mínima entre transmisiones"; }
            }
            if (digi && _q.Count(p => p.Kind == TxKind.Digipeat) >= MaxQueuedDigipeats) return Refused(profile, frame, kind, description, level, planned, new SubmitResult(false, TxStage.Limits, $"Ya hay {MaxQueuedDigipeats} retransmisiones esperando: no se acumulan más.", Frame: frame));
            if (_q.Count >= MaxQueue) return Refused(profile, frame, kind, description, level, planned, new SubmitResult(false, TxStage.Limits, $"La cola de TX está llena ({MaxQueue}): no se acepta más tráfico hasta que salga lo pendiente.", Frame: frame));
            _q.Add(new Pending { Id = id, Req = req, Kind = kind, Description = description, Key = key, Enqueued = now, Expires = deadline ?? now + TimeSpan.FromSeconds(ExpirySeconds(kind)), Ctx = ctx, Prio = Priority(kind) });
        }
        Record(id, TxActivityStage.Requested, "en cola: " + (WaitReason() ?? "esperando su turno"), ctx);
        return new SubmitResult(true, TxStage.Accepted, "En la cola de TX: " + (WaitReason() ?? "esperando su turno") + ".", null, frame) { Queued = true, OperationId = id };
    }

    private void Record(Guid id, TxActivityStage st, string detail, TxActivityContext? ctx = null)
    { try { _transport.Activity?.Record(new TxActivityEvent(id, DateTimeOffset.UtcNow, st, detail, ctx)); } catch (Exception) { } }

    private bool CanDispatchNow() => _controller.State == TxState.Enabled && _transport.Monitor.State != ChannelState.Busy && (_notBefore == null || _controller.Now >= _notBefore) && !AfterDigipeat();

    private ChannelState ImmediateState() => _transport.Monitor is IImmediateChannel i ? i.ImmediateState : _transport.Monitor.State;
    private bool CanDispatchDigipeat() => _controller.State == TxState.Enabled && ImmediateState() == ChannelState.Clear;

    /// <summary>Tras una retransmision del digipeater, las emisiones propias esperan el mismo silencio que tras cualquier actividad en el canal.</summary>
    private bool AfterDigipeat() => _transport.Monitor is IImmediateChannel && _controller.LastDigipeatEnd is DateTimeOffset end
        && _controller.Now - end < TimeSpan.FromSeconds(_controller.QueueableProfile?.Tx.QuietSeconds ?? AprsActivityTracker.DefaultQuietSeconds);

    /// <summary>Por que espera ahora el primero de la cola (para la interfaz y el historial).</summary>
    private string? WaitReason()
    {
        if (_controller.State == TxState.Transmitting) return "hay otra transmisión en curso";
        if (_notBefore != null && _controller.Now < _notBefore) return _gapText ?? "esperando la separación mínima entre transmisiones";
        if (_transport.Monitor is QuietPeriodMonitor qm) return qm.Snapshot.WaitText(qm.Tracker.QuietSeconds);
        return _transport.Monitor.State == ChannelState.Busy ? "canal ocupado" : null;
    }

    /// <summary>Llamado por el reloj del controlador (cada ~20 ms): vence lo antiguo y despacha UN paquete si se puede. Nunca lanza.</summary>
    private void Dispatch()
    {
        try
        {
            List<(Pending p, string why)> drop = new();
            lock (_qlk)
            {
                if (_q.Count == 0) return;
                var now = _controller.Now;
                var st = _controller.State;
                if (st is TxState.Disabled or TxState.Blocked or TxState.Ready) { foreach (var p in _q) drop.Add((p, st == TxState.Blocked ? "TX bloqueado" : "TX deshabilitado")); _q.Clear(); }
                else
                {
                    foreach (var p in _q.Where(p => now >= p.Expires).ToList()) { _q.Remove(p); _expired++; drop.Add((p, p.Kind == TxKind.Digipeat ? $"retransmisión caducada: {(now - p.Enqueued).TotalSeconds:0} s sin canal libre" : $"venció en la cola tras {(now - p.Enqueued).TotalSeconds:0} s sin poder transmitir")); }
                    var head = _q.Where(p => p.Kind == TxKind.Digipeat).OrderBy(p => p.Enqueued).FirstOrDefault();
                    if (head == null || !CanDispatchDigipeat()) head = CanDispatchNow() ? _q.Where(p => p.Kind != TxKind.Digipeat).OrderBy(p => p.Prio).ThenBy(p => p.Enqueued).FirstOrDefault() : null;
                    if (head != null)
                    {
                        var d = _controller.RequestTransmit(head.Req);
                        if (d.Accepted) { _q.Remove(head); _sent++; _notBefore = null; _gapText = null; }
                        else if (d.Code == TxRejectCode.TooSoon && d.RetryAfter is TimeSpan ra) { _notBefore = _controller.Now + ra; _gapText = "Esperando la separación mínima entre transmisiones"; }
                        else if (d.Code is TxRejectCode.Busy or TxRejectCode.HourlyLimit) { }                       // sigue esperando (o vence)
                        else { _q.Remove(head); drop.Add((head, $"rechazada por el controlador ({d.Code}): {d.Message}")); }
                    }
                }
            }
            foreach (var (p, why) in drop) Record(p.Id, TxActivityStage.Refused, why, p.Ctx);
        }
        catch (Exception) { }
    }

    /// <summary>Estado de la cola para la interfaz: cuantos esperan, por que y la base de la politica de actividad.</summary>
    public TxQueueStatus QueueStatus()
    {
        ActivitySnapshot? act = (_transport.Monitor as QuietPeriodMonitor)?.Snapshot; int quiet = (_transport.Monitor as QuietPeriodMonitor)?.Tracker.QuietSeconds ?? 0;
        lock (_qlk)
        {
            var head = _q.Count == 0 ? null : _q.OrderBy(p => p.Prio).ThenBy(p => p.Enqueued).First();
            return new TxQueueStatus(_q.Count, _q.Count == 0 ? null : WaitReason(), head == null ? null : $"{head.Kind}: {head.Description}", act, quiet, _expired, _sent);
        }
    }

    /// <summary>Vacia la cola (cierre o desactivacion): lo pendiente se registra como no transmitido.</summary>
    public void ClearQueue(string reason)
    {
        List<Pending> l; lock (_qlk) { l = _q.ToList(); _q.Clear(); }
        foreach (var p in l) Record(p.Id, TxActivityStage.Refused, reason, p.Ctx);
    }

    /// <summary>Intento RECHAZADO antes de emitir (modulador, limites o controlador): queda en el historial como «rechazada», aparte de las emisiones. Las pre-condiciones de autorizacion y validacion no se registran.</summary>
    private SubmitResult Refused(Model.Profile profile, ValidatedFrame frame, TxKind kind, string description, int level, double planned, SubmitResult r)
    {
        try { _transport.Activity?.Record(new TxActivityEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, TxActivityStage.Refused, $"{r.Stage}: {r.Message}", TxActivityContext.From(frame, kind, description, profile, level, planned, _transport.IsSimulated))); } catch (Exception) { }
        return r;
    }
}

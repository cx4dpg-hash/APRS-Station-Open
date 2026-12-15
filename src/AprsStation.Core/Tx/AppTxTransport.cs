using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

/// <summary>Transporte de TX de la aplicacion: ejecuta una <see cref="PreparedTransmission"/> con un destino de audio, una linea PTT y un monitor de canal.
/// NO decide: solo arranca si el controlador se la esta entregando ahora mismo (<c>IsStartAuthorized</c>), y avanza solo por el reloj del controlador
/// (<c>Tick</c>, interno). No tiene hilos ni temporizadores. Con destinos simulados <see cref="IsSimulated"/> es true y ninguna parada se presenta
/// como liberacion fisica.</summary>
public sealed class AppTxTransport : ITxTransport, ITxTickable, ITxPreparable, ITxCancellable
{
    private readonly IAudioSink _audio; private readonly IPttLine _ptt; private readonly IChannelMonitor _mon;
    private readonly IClock _clock; private readonly Func<int> _rand; private readonly CsmaParams _csma;
    private readonly object _lk = new();
    private TxController? _controller; private TxSequence? _seq;

    public AppTxTransport(IAudioSink audio, IPttLine ptt, IChannelMonitor monitor, IClock? clock = null, Func<int>? rand = null, CsmaParams? csma = null)
    { _audio = audio; _ptt = ptt; _mon = monitor; _clock = clock ?? new SystemClock(); _rand = rand ?? Random.Shared.Next; _csma = csma ?? new CsmaParams(); }

    public bool IsSimulated => _audio.IsSimulated || _ptt.IsSimulated || _mon.IsSimulated;
    public CsmaParams Csma => _csma;
    public IChannelMonitor Monitor => _mon;
    public bool Busy { get { lock (_lk) return _seq != null; } }

    /// <summary>Une el transporte a SU controlador (una sola vez). Sin esto no arranca nada.</summary>
    public void Bind(TxController controller)
    {
        lock (_lk) { if (_controller != null) throw new InvalidOperationException("El transporte ya está unido a un controlador."); _controller = controller; }
        (_ptt as IPttArmable)?.Bind(controller);
    }

    /// <summary>Historial de TX (lo conecta el motor). null = no se registra. Nunca lanza.</summary>
    public ITxActivitySink? Activity { get; set; }

    private void Emit(TxActivityEvent e) { try { Activity?.Record(e); } catch (Exception) { } }

    public TxStartResult Start(Guid requestId, TxRequest request)
    {
        var r = StartCore(requestId, request);
        if (!r.Started && request.Payload is PreparedTransmission p && p.Activity != null) Emit(new TxActivityEvent(requestId, _clock.UtcNow, TxActivityStage.Refused, r.Detail, p.Activity));
        return r;
    }

    private TxStartResult StartCore(Guid requestId, TxRequest request)
    {
        TxController? c; lock (_lk) c = _controller;
        if (c == null) return new TxStartResult(false, "transporte sin controlador: no se transmite");
        if (!c.IsStartAuthorized(requestId)) return new TxStartResult(false, "el controlador no autoriza este arranque");
        if (request.Payload is not PreparedTransmission prep) return new TxStartResult(false, "solicitud sin trama validada");
        if (Math.Abs(request.DurationSeconds - prep.KeyedSeconds) > 0.001) return new TxStartResult(false, "la duración solicitada no coincide con la secuencia preparada");
        if (_ptt is IPttArmable { IsArmed: false }) return new TxStartResult(false, "el PTT no está armado con las líneas inactivas verificadas: no se transmite");
        if ((prep.Immediate && _mon is IImmediateChannel ic ? ic.ImmediateState : _mon.State) == ChannelState.Unknown) return new TxStartResult(false, "no hay detector de canal operativo: no se transmite sin comprobar el canal");
        lock (_lk)
        {
            if (_seq != null) return new TxStartResult(false, "ya hay una secuencia en curso");
            _seq = new TxSequence(requestId, prep, _audio, _ptt, _mon, _clock, _rand, _csma, Activity);
        }
        if (prep.Activity != null) Emit(new TxActivityEvent(requestId, _clock.UtcNow, TxActivityStage.Requested, "solicitud aceptada por el controlador", prep.Activity));
        return new TxStartResult(true, IsSimulated ? "secuencia SIMULADA iniciada: no se emite audio ni se acciona PTT" : "secuencia iniciada");
    }

    void ITxTickable.Tick() => Tick();

    /// <summary>Cancela la secuencia indicada SOLO si aun no activo el PTT. true = cancelada.</summary>
    bool ITxCancellable.CancelUnkeyed(Guid requestId, string reason)
    {
        TxSequence? s; lock (_lk) { s = _seq; if (s == null || s.Id != requestId || s.Keyed) return false; _seq = null; }
        s.Cancel(reason);
        if (s.Outcome == TxOutcome.Failed) throw new InvalidOperationException("la cancelación no pudo completarse: " + s.Detail);
        return true;
    }

    string? ITxPreparable.PrepareForTx(Profile profile)
    {
        if (!_mon.IsSimulated && !_mon.ValidatedForLiveRf && _mon is not IManualChannelGate { Armed: true }) return "el detector de canal no está validado con RF en vivo: TX real bloqueado";
        if (_ptt is not IPttArmable a) return null;
        var r = a.Arm(profile.Ptt);
        return r.Ok ? null : r.Message;
    }
    bool ITxPreparable.IsReadyForTx => _ptt is not IPttArmable a || a.IsArmed;
    void ITxPreparable.Disarm() { if (_ptt is IPttArmable a) a.Disarm(); }

    /// <summary>Solo lo invoca <see cref="TxController.Tick"/> (con su cerrojo): avanza la secuencia y notifica el final.</summary>
    internal void Tick()
    {
        TxSequence? s; TxController? c; lock (_lk) { s = _seq; c = _controller; }
        if (s == null || c == null) return;
        s.Advance();
        if (!s.Finished) return;
        lock (_lk) { if (ReferenceEquals(_seq, s)) _seq = null; }
        c.CompleteTransmission(s.Id, s.Outcome, s.Detail);        // fuera del cerrojo propio; Failed bloquea el controlador
    }

    public TxStopResult RequestStop(Guid? requestId, string reason)
    {
        TxSequence? s; lock (_lk) { s = _seq; _seq = null; }
        s?.Cancel(reason);
        if (s is { Outcome: TxOutcome.Failed }) throw new InvalidOperationException("la cancelación no pudo completarse: " + s.Detail);   // el controlador pasa a Bloqueado
        string note = "";
        PttReadback rb;
        try
        {
            if (s != null && s.Finished) rb = s.FinalReadback;          // la secuencia ya detuvo el audio y libero el PTT
            else { _audio.Abort(); _ptt.Release(); rb = _ptt.ReadBack(); }   // sin secuencia: liberacion defensiva
        }
        catch (Exception e) { return new TxStopResult(false, false, "no se pudo liberar el PTT: " + e.Message); }
        if (rb == PttReadback.Asserted) note = " El PTT SIGUE ACTIVO según la lectura de la línea.";
        else if (rb == PttReadback.Unsupported) note = " La línea PTT no permite comprobar su estado.";
        else if (_ptt.Confirmation == PttConfirmation.DriverReported) note = " Liberación según el controlador del puerto: no prueba que el transmisor haya dejado de emitir; requiere confirmación del operador.";
        if (!_ptt.IsSimulated && rb != PttReadback.Released) throw new InvalidOperationException("PTT real sin liberación comprobada:" + note);   // el controlador pasa a Bloqueado
        return new TxStopResult(true, _ptt.Confirmation == PttConfirmation.Electrical && rb == PttReadback.Released, "audio detenido y PTT liberado." + note);
    }
}

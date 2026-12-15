using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

/// <summary>Trama validada + audio generado + tiempos de PTT, listos para el transporte. Solo <see cref="TxEngine"/> la construye.</summary>
public sealed class PreparedTransmission
{
    internal PreparedTransmission(ValidatedFrame frame, AfskAudio audio, AudioEndpoint output, int leadMs, int tailMs, TxActivityContext? activity = null)
    { Frame = frame; Audio = audio; Output = output; LeadMs = leadMs; TailMs = tailMs; Activity = activity; }
    /// <summary>Contexto para el historial de TX (trama, tipo, configuracion). null = no se registra.</summary>
    public TxActivityContext? Activity { get; }
    /// <summary>Extremo de salida del perfil autorizado (copia congelada por el controlador).</summary>
    public AudioEndpoint Output { get; }
    public ValidatedFrame Frame { get; }
    public AfskAudio Audio { get; }
    public int LeadMs { get; }
    public int TailMs { get; }
    /// <summary>Retransmision del digipeater: sale con el canal sin portadora, sin espera de silencio ni persistencia.</summary>
    internal bool Immediate { get; init; }
    /// <summary>Pasado este instante sin haber activado el PTT, no se transmite.</summary>
    internal DateTimeOffset? Deadline { get; init; }
    /// <summary>Tiempo total con el PTT activo: lead + audio + tail.</summary>
    public double KeyedSeconds => LeadMs / 1000.0 + Audio.DurationSeconds + TailMs / 1000.0;
}

/// <summary>Parametros de acceso al canal (valores por defecto de Dire Wolf: slottime 100 ms, persist 63, espera maxima 60 s).</summary>
public sealed record CsmaParams(int SlotMs = 100, int Persist = 63, int WaitTimeoutSeconds = 60);

/// <summary>Secuencia de una transmision: esperar canal libre → persistencia → PTT → lead → audio → tail → liberar PTT y comprobar.
/// Maquina de estados sin hilos: avanza SOLO cuando se llama a <see cref="Advance"/> (desde el reloj del controlador). Cancelar detiene todo.</summary>
internal sealed class TxSequence
{
    private enum Phase { WaitChannel, Persist, Lead, Playing, Tail, Done }

    private readonly PreparedTransmission _prep; private readonly IAudioSink _audio; private readonly IPttLine _ptt; private readonly IChannelMonitor _mon;
    private readonly IClock _clock; private readonly Func<int> _rand; private readonly CsmaParams _csma; private readonly ITxActivitySink? _act;
    private Phase _phase = Phase.WaitChannel; private bool _audioBegan, _audioDone; private Phase? _errPhase;
    private DateTimeOffset? _waitStart, _nextSlot, _pttOn, _phaseEnd;

    public TxSequence(Guid id, PreparedTransmission prep, IAudioSink audio, IPttLine ptt, IChannelMonitor mon, IClock clock, Func<int> rand, CsmaParams csma, ITxActivitySink? activity = null)
    { Id = id; _prep = prep; _audio = audio; _ptt = ptt; _mon = mon; _clock = clock; _rand = rand; _csma = csma; _act = activity; }

    private void Report(TxActivityStage st, string detail, string? ptt = null, string? audio = null)
    { try { _act?.Record(new TxActivityEvent(Id, _clock.UtcNow, st, detail, null, ptt, audio)); } catch (Exception) { } }

    public Guid Id { get; }
    public bool Keyed => _pttOn != null;
    private ChannelState Channel => _prep.Immediate && _mon is IImmediateChannel i ? i.ImmediateState : _mon.State;
    public bool Finished => _phase == Phase.Done;
    public TxOutcome Outcome { get; private set; }
    public string Detail { get; private set; } = "";
    public PttReadback FinalReadback { get; private set; } = PttReadback.Unsupported;

    public void Advance()
    {
        if (_phase == Phase.Done) return;
        try
        {
            var now = _clock.UtcNow;
            if (_pttOn is DateTimeOffset on && now - on > TimeSpan.FromSeconds(_prep.KeyedSeconds + 2))
            { Finish(TxOutcome.Failed, "la transmisión superó su duración prevista; PTT liberado"); return; }

            if (_pttOn == null && _prep.Deadline is DateTimeOffset dl && now >= dl) { Finish(TxOutcome.Aborted, "retransmisión caducada antes de activar el PTT: no se transmitió"); return; }

            if (_phase == Phase.WaitChannel)
            {
                _waitStart ??= now;
                if (Channel == ChannelState.Clear) { _phase = Phase.Persist; _nextSlot = _prep.Immediate ? now : now + TimeSpan.FromMilliseconds(_csma.SlotMs); }
                else if (now - _waitStart >= TimeSpan.FromSeconds(_csma.WaitTimeoutSeconds)) { Finish(TxOutcome.Aborted, "canal ocupado o no verificable: tiempo de espera agotado, no se transmitió"); return; }
            }
            if (_phase == Phase.Persist && now >= _nextSlot)
            {
                if (Channel != ChannelState.Clear) _phase = Phase.WaitChannel;          // el canal se ocupo: volver a esperar (el plazo total sigue contando)
                else if (_prep.Immediate || (_rand() & 0xFF) <= _csma.Persist)
                {
                    _ptt.Assert(); _pttOn = now; _phaseEnd = now + TimeSpan.FromMilliseconds(_prep.LeadMs); _phase = Phase.Lead;
                    (_mon as IManualChannelGate)?.Consume();       // una autorizacion manual de canal sirve para UNA emision
                    Report(TxActivityStage.PttOn, "PTT activado (inicio efectivo de la emisión)");
                }
                else _nextSlot = now + TimeSpan.FromMilliseconds(_csma.SlotMs);
            }
            if (_phase == Phase.Lead && now >= _phaseEnd) { _audio.Begin(_prep.Audio, _prep.Output, now); _phase = Phase.Playing; _audioBegan = true; Report(TxActivityStage.AudioDelivered, "audio entregado al dispositivo"); }
            if (_phase == Phase.Playing && _audio.IsFinished(now)) { _phaseEnd = now + TimeSpan.FromMilliseconds(_prep.TailMs); _phase = Phase.Tail; _audioDone = true; Report(TxActivityStage.AudioDone, "el dispositivo confirmó el fin de la reproducción"); }
            if (_phase == Phase.Tail && now >= _phaseEnd) Finish(TxOutcome.Completed, "transmisión completada");
        }
        catch (Exception e) { _errPhase = _phase; Finish(TxOutcome.Failed, "error en la secuencia: " + e.Message); }
    }

    /// <summary>Cancelacion prioritaria: detiene el audio, libera el PTT y no ejecuta ningun paso mas.</summary>
    public void Cancel(string reason) { if (_phase != Phase.Done) Finish(TxOutcome.Aborted, "cancelada: " + reason); }

    private void Finish(TxOutcome outcome, string detail)
    {
        _phase = Phase.Done; Outcome = outcome; Detail = detail;
        try { _audio.Abort(); } catch (Exception e) { Outcome = TxOutcome.Failed; Detail += "; el audio no pudo detenerse: " + e.Message; }
        try
        {
            if (_pttOn != null || _ptt.ReadBack() == PttReadback.Asserted) _ptt.Release();
            FinalReadback = _ptt.ReadBack();
            if (FinalReadback == PttReadback.Asserted) { Outcome = TxOutcome.Failed; Detail += "; el PTT sigue activo tras liberarlo"; }
            else if (FinalReadback == PttReadback.Unsupported && !_ptt.IsSimulated) { Outcome = TxOutcome.Failed; Detail += "; la liberación del PTT no se pudo comprobar"; }
            else if (_ptt.Confirmation == PttConfirmation.DriverReported) Detail += " (PTT liberado según el controlador del puerto; no prueba que el transmisor haya dejado de emitir)";
        }
        catch (Exception e) { Outcome = TxOutcome.Failed; Detail += "; el PTT no pudo liberarse: " + e.Message; _pttReleaseError = true; }
        string pttRes = _pttOn == null ? (_errPhase == Phase.Persist ? "error al activar el PTT" : "no se activó")
            : _pttReleaseError ? "activado; ERROR al liberarlo"
            : FinalReadback == PttReadback.Asserted ? "activado; SIGUE ACTIVO tras liberarlo"
            : FinalReadback == PttReadback.Unsupported ? "activado y liberado; la liberación no se pudo comprobar"
            : _ptt.IsSimulated ? "activado y liberado (simulado)" : _ptt.Confirmation == PttConfirmation.DriverReported ? "activado y liberado según el controlador del puerto (no es una medición eléctrica)" : "activado y liberado (verificado)";
        string audRes = !_audioBegan ? (_errPhase == Phase.Lead ? "error: no se pudo entregar el audio al dispositivo" : "no iniciado")
            : _audioDone ? "reproducido hasta el final (el dispositivo confirmó el fin)" : _errPhase == Phase.Playing || Outcome == TxOutcome.Failed ? "error durante la reproducción" : "interrumpido antes del final";
        Report(Outcome == TxOutcome.Completed ? TxActivityStage.Finished : Outcome == TxOutcome.Aborted ? TxActivityStage.Cancelled : TxActivityStage.Failed, Detail, pttRes, audRes);
    }
    private bool _pttReleaseError;
}

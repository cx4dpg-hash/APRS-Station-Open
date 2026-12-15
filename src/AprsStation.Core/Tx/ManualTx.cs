using AprsStation.Core.Model;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Tx;

/// <summary>Autorizacion MANUAL, EXCEPCIONAL y de UN SOLO USO del canal para la primera prueba supervisada. No valida el detector (<c>ValidatedForLiveRf</c> sigue false): solo sustituye, durante unos
/// segundos y para UNA transmision, el «desconocido» por «libre» porque el operador comprobo el canal escuchando y mirando el receptor. Cualquier evidencia de OCUPADO sigue vetando.</summary>
public interface IManualChannelGate
{
    /// <summary>true mientras la autorizacion manual esta vigente (armada, no consumida y no caducada).</summary>
    bool Armed { get; }
    /// <summary>La secuencia de TX lo llama al activar el PTT: la autorizacion se gasta (no sirve para una segunda emision).</summary>
    void Consume();
}

/// <summary>Monitor de canal con veto: delega en el monitor real (detector AFSK + confirmacion de portadora) y SOLO con la autorizacion manual armada convierte «desconocido» en «libre».
/// «Ocupado» del monitor real NUNCA se anula. Sin autorizacion se comporta exactamente como el monitor real (no cambia ninguna proteccion de la transmision automatica). Sin hilos.</summary>
public sealed class SupervisedChannelMonitor : IChannelMonitor, IManualChannelGate, IImmediateChannel
{
    private readonly IChannelMonitor _inner; private readonly IClock _clock; private readonly object _lk = new();
    private DateTimeOffset? _until; private int _grants, _consumed;

    public SupervisedChannelMonitor(IChannelMonitor inner, IClock? clock = null) { _inner = inner; _clock = clock ?? new SystemClock(); }

    public bool IsSimulated => _inner.IsSimulated;
    public bool ValidatedForLiveRf => _inner.ValidatedForLiveRf;       // la excepcion manual NO valida nada
    public int Grants { get { lock (_lk) return _grants; } }
    public int Consumed { get { lock (_lk) return _consumed; } }

    public bool Armed { get { lock (_lk) return _until != null && _clock.UtcNow < _until; } }
    /// <summary>Estado del monitor REAL (sin la excepcion manual): lo que el programa sabe por si mismo del canal.</summary>
    public ChannelState RealState => _inner.State;
    public string RealReason => (_inner as CsmaChannelMonitor)?.Reason ?? "";

    /// <summary>Arma la autorizacion para UNA transmision durante <paramref name="ttl"/>.</summary>
    public void Arm(TimeSpan ttl) { lock (_lk) { _until = _clock.UtcNow + ttl; _grants++; } }
    public void Revoke() { lock (_lk) _until = null; }
    public void Consume() { lock (_lk) { if (_until != null) { _until = null; _consumed++; } } }

    /// <summary>La excepcion manual no vale para retransmisiones: manda el monitor real.</summary>
    public ChannelState ImmediateState => (_inner as IImmediateChannel)?.ImmediateState ?? _inner.State;
    public string ImmediateReason => (_inner as IImmediateChannel)?.ImmediateReason ?? "";

    public ChannelState State
    {
        get
        {
            var s = _inner.State;
            if (s == ChannelState.Busy) return ChannelState.Busy;           // veto: la evidencia de ocupado nunca se anula
            return Armed ? ChannelState.Clear : s;
        }
    }
}

public enum ManualTxPhase { Idle, Running, Completed, Aborted, Failed, Refused }

public sealed record ManualTxStatus(ManualTxPhase Phase, string Message, string Frame = "");

/// <summary>Primera transmision APRS REAL, manual y supervisada: UNA trama por cada autorizacion del operador. Reutiliza el controlador, el motor y la secuencia (sin motor propio).
/// Camino: <see cref="Authorize"/> (confirmaciones + indicativo) → <see cref="Start"/> (consume la autorizacion; arma el canal manual, Preparar, Habilitar y enviar UNA trama) → <see cref="Poll"/> hasta el
/// fin → siempre se deshabilita TX y se revoca el canal. Sin repeticiones, sin balizas, sin digipetidor ni IS→RF. Nada se guarda: tras cerrar o reiniciar no queda autorizacion alguna.</summary>
public sealed class ManualTxTest
{
    public const int AuthorizationSeconds = 120, ChannelSeconds = 90;
    private readonly Func<TxController?> _ctl; private readonly Func<TxEngine?> _eng; private readonly Func<IManualChannelGate?> _gate; private readonly TxBenchLog _log; private readonly IClock _clock;
    private readonly object _lk = new();
    private DateTimeOffset? _authUntil; private ManualTxStatus _status = new(ManualTxPhase.Idle, "Sin prueba en curso.");
    private bool _running; private DateTimeOffset _startedAt;

    public ManualTxTest(Func<TxController?> controller, Func<TxEngine?> engine, Func<IManualChannelGate?> gate, TxBenchLog log, IClock? clock = null)
    { _ctl = controller; _eng = engine; _gate = gate; _log = log; _clock = clock ?? new SystemClock(); }

    public ManualTxStatus Status { get { lock (_lk) return _status; } }
    public bool Running { get { lock (_lk) return _running; } }
    public bool Authorized { get { lock (_lk) return _authUntil != null && _clock.UtcNow < _authUntil; } }
    /// <summary>Trama de la prueba: estado APRS directo (sin digipetidores en la ruta), origen = indicativo propio.</summary>
    /// <summary>Lo que el programa sabe del canal, en palabras: «ocupado» veta; «desconocido» (lo normal) exige la verificacion manual del operador. NUNCA dice «libre».</summary>
    public string ChannelEvidenceText()
    {
        if (_gate() is not SupervisedChannelMonitor g) return "sin detector de canal (motor detenido)";
        return g.RealState switch
        {
            ChannelState.Busy => "OCUPADO (veto): " + g.RealReason + ". No se transmitirá.",
            ChannelState.Clear => "libre confirmado por el detector",
            _ => "desconocido: el programa no puede confirmar canal libre (" + g.RealReason + "). Ausencia de paquetes no es canal libre: verifíquelo usted."
        };
    }

    public string BuildFrame(Profile p) => $"{p.Station.FullCallsign}>APRS:>APRS Station 2.0 - prueba manual de TX";

    /// <summary>Autorizacion del operador para UNA emision: debe confirmar que comprobo el canal escuchando y mirando el receptor, que es el titular del indicativo y teclear el indicativo completo.</summary>
    public bool Authorize(string typedCallsign, string expectedCallsign, bool channelChecked, bool licenseChecked, out string why)
    {
        lock (_lk)
        {
            _authUntil = null;
            if (_running) { why = "Hay una prueba en curso."; return false; }
            if (!channelChecked) { why = "Falta la confirmación de que verificó el canal escuchando y observando el receptor."; return false; }
            if (!licenseChecked) { why = "Falta la confirmación de licencia vigente para el indicativo."; return false; }
            if (!string.Equals((typedCallsign ?? "").Trim(), expectedCallsign, StringComparison.OrdinalIgnoreCase)) { why = $"Escriba exactamente el indicativo {expectedCallsign}."; return false; }
            _authUntil = _clock.UtcNow + TimeSpan.FromSeconds(AuthorizationSeconds); why = "";
            _log.Add(BenchOp.Transmit, true, $"Autorización manual de UNA emisión concedida a {expectedCallsign} (caduca en {AuthorizationSeconds} s; el operador declara haber verificado el canal por escucha y observación del receptor).");
            return true;
        }
    }

    /// <summary>Consume la autorizacion (siempre, aunque se rechace) y, si todo se cumple, envia UNA trama.</summary>
    public ManualTxStatus Start(Profile working, TxEnvironment env)
    {
        lock (_lk)
        {
            bool had = _authUntil != null && _clock.UtcNow < _authUntil; _authUntil = null;
            if (_running) return Refuse("Ya hay una prueba en curso.");
            if (!had) return Refuse("Sin autorización vigente del operador: se requiere una nueva autorización para cada emisión.");
            var ctl = _ctl(); var eng = _eng(); var gate = _gate() as SupervisedChannelMonitor;
            if (ctl == null || eng == null || gate == null) return Refuse("La emisión requiere el motor en marcha (controlador de TX, motor y detector de canal): inícielo y vuelva a abrir esta pantalla.");
            if (ctl.State != TxState.Disabled) return Refuse($"El controlador de TX no está en su estado inicial (estado: {ctl.State}). Desactive TX o restablezca el bloqueo antes de emitir.");

            var p = TxReadiness.Clone(working);                                     // copia en memoria: el perfil guardado NO se toca
            p.Tx.Enabled = true; p.Tx.LicenseAcknowledged = true; p.Tx.LicenseAcknowledgedUtc = DateTime.UtcNow;
            p.Tx.Digipeater.Enabled = false; p.Tx.IgateToRf.Enabled = false;
            foreach (var b in p.Station.Beacons.Where(b => b.SendTo != BeaconDestination.AprsIs)) b.Enabled = false;
            string frame = BuildFrame(p);

            gate.Arm(TimeSpan.FromSeconds(ChannelSeconds));
            var prep = ctl.Prepare(p, env);
            if (!prep.Ok) return Abort(ctl, gate, "No se puede preparar TX: " + string.Join(" ", prep.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Message)), frame);
            var en = ctl.Enable(p.Station.FullCallsign, env);
            if (!en.Enabled) return Abort(ctl, gate, "No se pudo habilitar TX: " + en.Message, frame);
            var sub = eng.Submit(frame, TxKind.Manual, "prueba manual supervisada");
            if (!sub.Accepted) return Abort(ctl, gate, "Trama rechazada (" + sub.Stage + "): " + sub.Message, frame);
            _running = true; _startedAt = _clock.UtcNow;
            _log.Add(BenchOp.Transmit, true, $"Emisión manual iniciada: «{frame}». Esperando canal libre (veto si hay actividad), PTT, audio y liberación.");
            return _status = new ManualTxStatus(ManualTxPhase.Running, "Emisión en curso: el controlador espera/comprueba el canal, activa el PTT, reproduce el audio y lo libera.", frame);
        }

        ManualTxStatus Refuse(string m) { _log.Add(BenchOp.Transmit, false, m); return _status = new ManualTxStatus(ManualTxPhase.Refused, m); }
        ManualTxStatus Abort(TxController c, SupervisedChannelMonitor g, string m, string fr) { g.Revoke(); c.DisableTx("prueba manual rechazada"); _log.Add(BenchOp.Transmit, false, m); return _status = new ManualTxStatus(ManualTxPhase.Refused, m, fr); }
    }

    /// <summary>Avanza el seguimiento: al terminar (completada, abortada o con error) SIEMPRE deshabilita TX y revoca el canal manual.</summary>
    public ManualTxStatus Poll()
    {
        lock (_lk)
        {
            if (!_running) return _status;
            var ctl = _ctl(); var gate = _gate() as SupervisedChannelMonitor;
            if (ctl != null && (ctl.State == TxState.Transmitting || (_eng()?.QueueStatus().Count ?? 0) > 0)) return _status;          // en curso, o en la cola unica esperando el fin de actividad APRS
            return Finish(ctl, gate, null);
        }
    }

    /// <summary>Cancela: para audio y PTT (prioritario) y cierra la prueba.</summary>
    public ManualTxStatus Cancel(string reason)
    {
        lock (_lk)
        {
            var ctl = _ctl(); var gate = _gate() as SupervisedChannelMonitor; _authUntil = null;
            if (!_running) { gate?.Revoke(); return _status; }
            var rep = ctl?.DisableTx(reason); gate?.Revoke();
            return Finish(ctl, gate, ManualTxPhase.Aborted, "Cancelada por el operador: " + (rep?.Text ?? "sin parada pendiente"));
        }
    }

    /// <summary>Cierre ordenado de la pantalla: sin autorizacion ni canal armado, TX deshabilitado.</summary>
    public void Close(string reason) { lock (_lk) { _authUntil = null; if (_running) Cancel(reason); else { (_gate() as SupervisedChannelMonitor)?.Revoke(); } } }

    private ManualTxStatus Finish(TxController? ctl, SupervisedChannelMonitor? gate, ManualTxPhase? forced, string? note = null)
    {
        _running = false; gate?.Revoke();
        string frame = _status.Frame; var phase = forced ?? ManualTxPhase.Aborted; string detail = note ?? "";
        if (forced == null && ctl != null)
        {
            var fin = ctl.AuditLog().LastOrDefault(a => a.Event == "fin" && a.At >= _startedAt.AddSeconds(-1));
            if (fin != null) { detail = fin.Detail.Contains(' ') ? fin.Detail.Substring(fin.Detail.IndexOf(' ') + 1) : fin.Detail; phase = fin.Detail.StartsWith("Completed") ? ManualTxPhase.Completed : fin.Detail.StartsWith("Failed") ? ManualTxPhase.Failed : ManualTxPhase.Aborted; }
            else detail = "La transmisión terminó sin resultado registrado (TX desactivado o bloqueado: " + ctl.Reason + ").";
            if (ctl.State == TxState.Blocked) phase = ManualTxPhase.Failed;
        }
        bool blocked = ctl?.State == TxState.Blocked;
        if (ctl != null && ctl.State is TxState.Enabled or TxState.Ready) ctl.DisableTx("fin de la prueba manual: una autorización, una emisión");
        string msg = phase switch
        {
            ManualTxPhase.Completed => "Emisión completada. PTT liberado según el controlador del puerto (el programa no mide la RF: confirme en el equipo). " + detail,
            ManualTxPhase.Failed => "ERROR en la emisión: " + detail + (blocked ? " TX quedó BLOQUEADO." : ""),
            _ => "Emisión no realizada o interrumpida: " + detail
        };
        _log.Add(BenchOp.Transmit, phase == ManualTxPhase.Completed, msg);
        return _status = new ManualTxStatus(phase, msg, frame);
    }
}

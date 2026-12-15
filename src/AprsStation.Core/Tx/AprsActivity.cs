namespace AprsStation.Core.Tx;

/// <summary>Fase de la POLITICA COMUN de espera por actividad APRS (decision del operador: la deteccion de ocupacion del canal NO es un requisito para transmitir; solo se respeta la actividad APRS 1200 baudios que Dire Wolf
/// reconoce). <see cref="Active"/> = Dire Wolf indica portadora (DCD) → «Esperando fin de actividad APRS». <see cref="Quiet"/> = termino la actividad: se cuentan 5 s continuos → «Espera de 5 segundos». <see cref="Clear"/> = se puede transmitir.</summary>
public enum ActivityPhase { Clear, Active, Quiet }

/// <summary>Base de la decision. <see cref="Dcd"/>: estado real DCD de Dire Wolf 1.8.1 (<c>-d o</c> imprime «DCD n = 0|1»); fiable para AFSK 1200 (es el bloqueo del DPLL). <see cref="DecodedPacketApprox"/>: APROXIMACION (fin del ultimo paquete decodificado +
/// espera): NO es deteccion completa del canal (no ve lo que Dire Wolf no decodifica ni lo anterior a decodificar). <see cref="None"/>: aun no se ha observado ninguna actividad.</summary>
public enum ActivityBasis { None, Dcd, DecodedPacketApprox }

public sealed record ActivitySnapshot(ActivityPhase Phase, double RemainingSeconds, ActivityBasis Basis, bool DcdSeen, bool DcdProlonged, DateTimeOffset? LastActivityEnd, double ActiveSeconds = 0)
{
    /// <summary>Texto de interfaz para quien esta esperando; null si no hay espera.</summary>
    public string? WaitText(int quietSeconds) => Phase switch
    {
        ActivityPhase.Active => DcdProlonged ? $"Esperando fin de actividad APRS (DCD activo desde hace {ActiveSeconds:0} s: actividad prolongada; lo pendiente vence sin transmitir)" : "Esperando fin de actividad APRS",
        ActivityPhase.Quiet => $"Espera de {quietSeconds} segundos ({Math.Ceiling(RemainingSeconds):0} s restantes)",
        _ => null
    };
    public string BasisText => Basis switch
    {
        ActivityBasis.Dcd => "DCD real de Dire Wolf",
        ActivityBasis.DecodedPacketApprox => "APROXIMACIÓN: fin del último paquete decodificado + espera (no es detección completa del canal)",
        _ => "sin actividad observada todavía"
    };
}

/// <summary>Sigue la actividad APRS y aplica la espera comun a TODA la transmision (manual, automatica e iGate APRS-IS → RF). Sin hilos: se alimenta con los eventos DCD de Dire Wolf y con los paquetes decodificados, y se consulta con el reloj.
/// <list type="bullet"><item>Mientras DCD esta activo, todo queda pendiente.</item><item>Al pasar a inactivo, se exigen <see cref="QuietSeconds"/> continuos; si aparece nueva actividad, la cuenta se reinicia desde el nuevo fin.</item>
/// <item>Sin DCD (TNC KISS externo, Dire Wolf sin <c>-d o</c> o DCD aun no observado) se usa la aproximacion del ultimo paquete decodificado, y se rotula como tal.</item>
/// <item>DCD PROLONGADO (activo mas de <see cref="ProlongedSeconds"/>, p. ej. ruido que mantiene el bloqueo): POLITICA EXPLICITA = NO se ignora jamas mientras Dire Wolf siga declarandolo. La transmision sigue pendiente, se SENALA «actividad prolongada» con los segundos acumulados, y lo pendiente se acota solo por su vencimiento en la cola (nunca se transmite encima). Si Dire Wolf se detiene, <see cref="Reset"/> lo olvida.</item></list></summary>
public sealed class AprsActivityTracker
{
    public const int DefaultQuietSeconds = 5, DefaultProlongedSeconds = 60;
    /// <summary>Tiempo continuo sin portadora que exige una retransmision del digipeater: no sale en el hueco entre dos emisiones ni en un corte momentaneo del DCD.</summary>
    public const int DigipeatGuardMs = 200;
    private readonly IClock _clock; private readonly object _lk = new();
    private bool _dcdSeen, _dcdActive, _sourceLost; private DateTimeOffset? _activeSince, _lastEnd;

    public AprsActivityTracker(IClock? clock = null, int quietSeconds = DefaultQuietSeconds, int prolongedSeconds = DefaultProlongedSeconds)
    { _clock = clock ?? new SystemClock(); QuietSeconds = Math.Clamp(quietSeconds, 1, 60); ProlongedSeconds = Math.Max(5, prolongedSeconds); }

    public int QuietSeconds { get; }
    public int ProlongedSeconds { get; }

    /// <summary>Transicion DCD de Dire Wolf («DCD n = 1/0»).</summary>
    public void DcdChanged(bool active, DateTimeOffset? at = null)
    {
        var t = at ?? _clock.UtcNow;
        lock (_lk)
        {
            _dcdSeen = true; _sourceLost = false;
            if (active) { if (!_dcdActive) _activeSince = t; _dcdActive = true; }
            else { _dcdActive = false; _activeSince = null; _lastEnd = _lastEnd is DateTimeOffset e && e > t ? e : t; }          // fin de actividad: desde aqui se cuentan los segundos de silencio
        }
    }

    /// <summary>Un paquete decodificado: la actividad termino como muy tarde ahora (en modo aproximado es la UNICA base; con DCD solo adelanta el fin, nunca lo acorta).</summary>
    public void PacketDecoded(DateTimeOffset? at = null)
    {
        var t = at ?? _clock.UtcNow;
        lock (_lk) { if (_lastEnd is not DateTimeOffset e || t > e) _lastEnd = t; }
    }

    /// <summary>Olvida todo (el motor se detiene o cambia de fuente): sin informacion no se espera nada.</summary>
    public void Reset() { lock (_lk) { _dcdSeen = _dcdActive = _sourceLost = false; _activeSince = null; _lastEnd = null; } }

    /// <summary>La fuente del DCD dejo de ser fiable (Dire Wolf termino o se relanza, o dejo de llegarle audio): el estado inmediato del canal pasa a DESCONOCIDO hasta la proxima transicion DCD real.
    /// No cambia la politica de silencio de las emisiones propias.</summary>
    public void SourceLost() { lock (_lk) _sourceLost = true; }

    /// <summary>true solo si hay una lectura DCD vigente (observada y sin perdida posterior de su fuente).</summary>
    public bool DcdKnown { get { lock (_lk) return _dcdSeen && !_sourceLost; } }

    /// <summary>Canal para una retransmision: desconocido sin lectura DCD vigente; ocupado con portadora o hasta que lleve <see cref="DigipeatGuardMs"/> ms libre; si no, libre (sin la espera de silencio de las emisiones propias).</summary>
    public ChannelState ImmediateSense()
    {
        var now = _clock.UtcNow;
        lock (_lk)
        {
            if (!_dcdSeen || _sourceLost) return ChannelState.Unknown;
            return _dcdActive || (_lastEnd is DateTimeOffset end && now - end < TimeSpan.FromMilliseconds(DigipeatGuardMs)) ? ChannelState.Busy : ChannelState.Clear;
        }
    }

    public ActivitySnapshot Snapshot()
    {
        var now = _clock.UtcNow;
        lock (_lk)
        {
            double activeFor = _dcdActive && _activeSince is DateTimeOffset s ? Math.Max(0, (now - s).TotalSeconds) : 0;
            bool prolonged = _dcdActive && activeFor > ProlongedSeconds;
            if (_dcdSeen && _dcdActive) return new ActivitySnapshot(ActivityPhase.Active, 0, ActivityBasis.Dcd, true, prolonged, _lastEnd, activeFor);     // jamas se ignora un DCD que Dire Wolf sigue declarando
            var basis = _dcdSeen ? ActivityBasis.Dcd : _lastEnd == null ? ActivityBasis.None : ActivityBasis.DecodedPacketApprox;
            if (_lastEnd is DateTimeOffset end)
            {
                double rem = QuietSeconds - (now - end).TotalSeconds;
                if (rem > 0) return new ActivitySnapshot(ActivityPhase.Quiet, rem, basis, _dcdSeen, false, end);
            }
            return new ActivitySnapshot(ActivityPhase.Clear, 0, basis, _dcdSeen, false, _lastEnd);
        }
    }
}

/// <summary>Monitor de «canal» para el motor de TX bajo la politica del operador: «Busy» mientras haya actividad APRS o no hayan pasado los segundos de silencio; «Clear» en cualquier otro caso. NUNCA «Unknown» (la falta de
/// informacion no bloquea) y NO exige COR/squelch. <see cref="ValidatedForLiveRf"/> es true por DECISION DEL OPERADOR (la deteccion de ocupacion no es requisito), no porque se haya validado un detector de portadora.</summary>
public sealed class QuietPeriodMonitor : IChannelMonitor, IImmediateChannel
{
    private readonly AprsActivityTracker _t;
    private readonly ICarrierSense? _carrier;
    /// <param name="carrier">Segunda evidencia para las retransmisiones (portadora en el audio). El motor real SIEMPRE pasa una (aunque sea «no disponible»); null solo en simulaciones que ejercitan el DCD aislado.
    /// No interviene en la politica de las emisiones propias.</param>
    public QuietPeriodMonitor(AprsActivityTracker tracker, ICarrierSense? carrier = null) { _t = tracker; _carrier = carrier; }
    public AprsActivityTracker Tracker => _t;
    public bool IsSimulated => false;
    public bool ValidatedForLiveRf => true;
    public ChannelState State => _t.Snapshot().Phase == ActivityPhase.Clear ? ChannelState.Clear : ChannelState.Busy;
    /// <summary>Libre SOLO si el DCD y la portadora son fiables y ambos llevan la guarda sin actividad.</summary>
    public ChannelState ImmediateState => Immediate().State;
    public string ImmediateReason => Immediate().Reason;
    private (ChannelState State, string Reason) Immediate()
    {
        var dcd = _t.ImmediateSense();
        if (dcd == ChannelState.Unknown) return (dcd, "sin lectura vigente del DCD de Dire Wolf");
        if (_carrier != null)
        {
            var c = _carrier.State;
            if (c == ChannelState.Unknown) return (c, "detector de portadora no fiable: " + _carrier.Reason);
            if (dcd == ChannelState.Clear && c == ChannelState.Busy) return (c, _carrier.Reason);
        }
        return (dcd, dcd == ChannelState.Busy ? "paquete de datos en la frecuencia (DCD)" : "canal libre");
    }
    public ActivitySnapshot Snapshot => _t.Snapshot();
}

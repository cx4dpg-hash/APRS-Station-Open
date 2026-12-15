using System.Collections.Concurrent;
using System.Diagnostics;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Generation;
using AprsStation.Core.Messaging;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Core.Tx;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Engine;

/// <summary>Anfitrion MINIMO que une los modulos ya construidos y es el unico que los crea, arranca, para y reinicia (sin interfaz, sin servicios del sistema):
/// <list type="bullet">
/// <item><b>TX:</b> <see cref="TxController"/> (unica autoridad) + <see cref="AppTxTransport"/> + <see cref="TxEngine"/>, con el reloj de 20 ms de <see cref="TxPump"/>. Cada arranque crea un controlador NUEVO: nace
/// <b>Deshabilitado</b> y el anfitrion nunca llama a Prepare/Enable; parar o reiniciar lo desactiva con prioridad. Solo la persona (la futura interfaz) habilita TX.</item>
/// <item><b>APRS-IS:</b> UN solo <see cref="AprsIsClient"/> por perfil activo, compartido por balizas y mensajes a traves de una salida conmutable. Cambiar de perfil/servidor cierra el cliente anterior
/// ANTES de abrir el nuevo (nunca dos conexiones). Dire Wolf no abre su propia conexion ni genera balizas hacia APRS-IS (<see cref="GenerateDirewolfConf"/>).</item>
/// <item><b>RF:</b> Dire Wolf sigue siendo solo RX; lo que decodifique entra por <see cref="OnRfPacket"/> con origen y ruta completos. Los mensajes dirigidos a la estacion van al <see cref="MessageManager"/>; el resto se ofrece
/// al enganche <see cref="IRfToIsGate"/> (hoy desactivado): NO existe reenvio de paquetes de terceros hacia APRS-IS, que necesitara un canal y validaciones propios.</item>
/// <item><b>Eventos:</b> todo cambio relevante se encola (nunca bajo los cerrojos de los modulos) y un hilo del motor los entrega en orden a los suscriptores.</item>
/// <item><b>Temporizadores:</b> TxPump (controlador, 20 ms) y un hilo del motor (entrega de eventos cada 20 ms; balizas y mensajes cada <see cref="EngineParts.SlowTick"/>).</item>
/// </list></summary>
public sealed class EngineHost : IDisposable
{
    /// <summary>Salida de APRS-IS estable que ven el planificador y el gestor; el cliente real se puede cambiar sin reconstruirlos.</summary>
    private sealed class SwitchableSink : IAprsIsBeaconSink, IAprsIsMessageSink, IAprsIsGateSink
    {
        private AprsIsClient? _c;
        public void Set(AprsIsClient? c) => Volatile.Write(ref _c, c);
        public bool IsSimulated => Volatile.Read(ref _c)?.IsSimulated ?? true;
        public bool IsConnected => Volatile.Read(ref _c)?.IsConnected ?? false;
        public AprsIsSendResult Send(string line) => Volatile.Read(ref _c)?.Send(line) ?? new AprsIsSendResult(false, "no hay cliente de APRS-IS activo");
        public string LoginCallsign => Volatile.Read(ref _c)?.LoginCallsign ?? "";
        public AprsIsSendResult SendGated(string line) => Volatile.Read(ref _c)?.SendGated(line) ?? new AprsIsSendResult(false, "no hay cliente de APRS-IS activo");
    }

    private readonly EngineParts _parts; private readonly object _lk = new();
    private readonly ConcurrentQueue<HostEvent> _queue = new(); private readonly List<HostEvent> _recent = new(); private long _seq, _lost, _rf, _rfNot, _isPk, _handlerErrors;
    private HostState _state = HostState.Stopped; private Profile? _profile; private DateTimeOffset? _startedAt;
    private TxController? _ctl; private TxEngine? _engine; private BeaconScheduler? _beacons; private MessageManager? _messages; private AprsIsRouter? _router; private TxPump? _pump; private readonly object _dispLk = new();
    private GateTracker? _trace;
    private AprsIsClient? _is; private RfToIsGate? _gate; private IsToRfGate? _isToRf; private Digipeater? _digi; private Position.IPositionSource? _pos; private Kiss.KissTncSource? _kiss; private volatile bool _kissMode; private long _rxIgnored; private string _isKey = ""; private SwitchableSink? _sink; private CancellationTokenSource? _cts; private Thread? _loop;

    public event Action<HostEvent>? Event;

    public EngineHost(EngineParts parts) { _parts = parts; }

    public HostState State { get { lock (_lk) return _state; } }
    public TxController? Controller { get { lock (_lk) return _ctl; } }
    public TxEngine? TxEngine { get { lock (_lk) return _engine; } }
    public BeaconScheduler? Beacons { get { lock (_lk) return _beacons; } }
    public MessageManager? Messages { get { lock (_lk) return _messages; } }
    /// <summary>El unico cliente de APRS-IS del perfil activo (null si el perfil lo tiene desactivado o el motor esta parado).</summary>
    public AprsIsClient? AprsIs { get { lock (_lk) return _is; } }
    /// <summary>El reenvio RF→IS del perfil activo (null si el perfil no es un iGate con APRS-IS o el motor esta parado).</summary>
    public RfToIsGate? Gate { get { lock (_lk) return _gate; } }
    /// <summary>El reenvio IS→RF del perfil activo: null salvo perfil Igate con TX, APRS-IS e IS→RF activos. Su unica salida es <see cref="TxEngine.Submit"/> (controlador de TX).</summary>
    public IsToRfGate? IsToRf { get { lock (_lk) return _isToRf is { Enabled: true } g ? g : null; } }          // solo con el reenvio ACTIVO (la memoria de oidos existe tambien apagado)
    private IRxTap? _tap;
    /// <summary>Observador de los paquetes recibidos (almacenamiento). No puede transmitir ni alterar nada: solo recibe copias.</summary>
    public IRxTap? RxTap { get => Volatile.Read(ref _tap); set => Volatile.Write(ref _tap, value); }
    /// <summary>El digipetidor del perfil activo: null salvo perfil con TX y digipetidor activos (desactivado por defecto). Su unica salida es <see cref="TxEngine.SubmitDigipeat"/> (controlador de TX).</summary>
    public Digipeater? Digipeater { get { lock (_lk) return _digi; } }
    /// <summary>Fuente de posicion del perfil activo (fija, GPS o ninguna): posicion normalizada para el motor y las balizas. Solo es «actual» si es valida y reciente.</summary>
    /// <summary>Fuente de recepcion por TNC KISS externo (solo si el perfil lo habilita). Solo recibe.</summary>
    public Kiss.KissTncSource? KissTnc { get { lock (_lk) return _kiss; } }
    /// <summary>Paquetes de RF ignorados por venir de una fuente RX que no es la activa (con TNC KISS activo se ignora Dire Wolf y viceversa): evita contarlos dos veces.</summary>
    public long RxIgnoredOtherSource => Interlocked.Read(ref _rxIgnored);
    public Position.IPositionSource? PositionSource { get { lock (_lk) return _pos; } }
    private Reporting.PskReporterSession? _psk; private string _pskWhy = "desactivado en el perfil", _pskKey = "";
    /// <summary>Informes a PSK Reporter del motor en marcha (null si esta detenido). En esta etapa solo hay prueba local.</summary>
    public Reporting.PskStatus? Psk { get { lock (_lk) return _state != HostState.Running ? null : _psk?.Status() ?? Reporting.PskStatus.Inactive(_pskWhy); } }

    // ------------------------------------------------------------------ ciclo de vida
    public StartResult Start(Profile profile)
    {
        lock (_lk)
        {
            if (_state != HostState.Stopped) return new StartResult(false, "El motor ya esta iniciado o en transicion.", Array.Empty<string>());
            var v = ProfileValidator.Validate(profile);
            if (!v.IsValid) return new StartResult(false, "Perfil invalido: el motor no arranca.", v.Errors.Select(e => e.Path + ": " + e.Message).ToList());
            _state = HostState.Starting;
        }
        try
        {
            lock (_lk)
            {
                _profile = profile; _sink = new SwitchableSink();
                var isClock = _parts.AprsIsClock; _trace = new GateTracker(() => (isClock ?? new SystemClock()).UtcNow);       // misma hora que usa el cliente de APRS-IS para «escrito»
                _trace.Changed += ge => Enqueue(HostEventKind.GateTrace, $"RF→IS {GateText.Short(ge.Stage)}: {ge.Source}>{ge.Dest}", ge);
                var transport = new AppTxTransport(_parts.Audio, _parts.Ptt, _parts.Monitor, _parts.Clock, _parts.Rand, _parts.Csma) { Activity = new TxActivityTap(this) };      // historial de TX: cada hecho sale como evento del motor
                _ctl = new TxController(transport, _parts.Clock); transport.Bind(_ctl);                // NACE Deshabilitado; el anfitrion no lo habilita jamas
                _ctl.StateChanged += (f, t, r) => Enqueue(HostEventKind.Tx, $"TX {f} → {t}: {r}", new TxStateChange(f, t, r));
                _engine = new TxEngine(_ctl, _parts.Modulator, transport);
                _beacons = new BeaconScheduler(_engine, _sink, _parts.Clock, _parts.BeaconOptions) { Persisted = _parts.BeaconHistory };
                _beacons.IsSent += (id, line) => Enqueue(HostEventKind.IsTx, line, "baliza " + id);
                _beacons.Changed += be => Enqueue(HostEventKind.Beacon, $"baliza {be.BeaconId} ({be.Channel}): {be.State}: {be.Detail}", be);
                _messages = new MessageManager(_engine, _sink, _parts.Clock, _parts.MessagingOptions);
                try { var rest = _parts.RestoredMessages?.Invoke(); if (rest != null) _messages.RestoreInbound(rest); } catch (Exception) { }       // sin historial legible: solo se pierde la deteccion de copias de la sesion anterior
                _messages.IsAckSent += line => Enqueue(HostEventKind.IsTx, line, "ack");
                _messages.Changed += mv => Enqueue(HostEventKind.Message, $"mensaje {mv.Direction} {mv.Peer}: {(mv.State?.ToString() ?? "ACK " + mv.AckReply)}", mv);
                SwitchPosition(profile); SwitchKiss(profile); _beacons.SetProfile(profile); _messages.SetProfile(profile);
                _router = NewRouter(profile);
                SwitchIs(profile); SwitchGate(profile); SwitchIsToRf(profile); SwitchDigi(profile); SwitchPsk(profile);
                _pump = new TxPump(_ctl); _pump.Start();
                _cts = new CancellationTokenSource(); var ct = _cts.Token;
                _loop = new Thread(() => Loop(ct)) { IsBackground = true, Name = "engine-host" }; _loop.Start();
                _startedAt = _parts.Clock.UtcNow; _state = HostState.Running;
                Enqueue(HostEventKind.Lifecycle, $"motor iniciado con el perfil «{profile.Id}»; TX deshabilitado", null);
            }
            return new StartResult(true, "Motor iniciado. TX deshabilitado: solo lo habilita el operador.", ProfileValidator.Validate(profile).Issues.Where(i => i.Severity == Severity.Warning).Select(i => i.Path + ": " + i.Message).ToList());
        }
        catch (Exception e)
        {
            Enqueue(HostEventKind.Error, "el motor no pudo iniciarse: " + e.Message, null);
            Teardown("el motor no pudo iniciarse"); DispatchPending();
            return new StartResult(false, "El motor no pudo iniciarse: " + e.Message, Array.Empty<string>());
        }
    }

    public void Stop()
    {
        lock (_lk) { if (_state != HostState.Running) return; _state = HostState.Stopping; }
        Teardown("motor detenido"); DispatchPending();
    }

    /// <summary>Parar y volver a arrancar. El controlador nuevo nace Deshabilitado: reiniciar JAMAS conserva ni restablece la autorizacion de TX.</summary>
    public StartResult Restart(Profile? profile = null)
    {
        Profile? p; lock (_lk) p = profile ?? _profile;
        if (p == null) return new StartResult(false, "No hay perfil que reiniciar.", Array.Empty<string>());
        Stop();
        return Start(p);
    }

    public void Dispose() => Stop();

    /// <summary>Desmonta todo SIN tener el cerrojo (los hilos que se esperan podrian necesitarlo): primero el hilo del motor, luego la parada prioritaria de TX, el reloj de TX y el cliente de APRS-IS.</summary>
    private void Teardown(string why)
    {
        CancellationTokenSource? cts; Thread? loop; TxController? ctl; TxPump? pump; AprsIsClient? isc; Position.IPositionSource? pos; Kiss.KissTncSource? kiss;
        lock (_lk) { cts = _cts; loop = _loop; ctl = _ctl; pump = _pump; isc = _is; pos = _pos; _pos = null; kiss = _kiss; _kiss = null; _kissMode = false; _sink?.Set(null); _is = null; _isKey = ""; }
        try { cts?.Cancel(); } catch (Exception) { }
        if (loop != null && loop != Thread.CurrentThread) loop.Join(3000);
        try { ctl?.DisableTx("motor detenido"); } catch (Exception) { }             // prioridad: libera PTT/audio si hubiera una transmision en curso
        try { pump?.Dispose(); } catch (Exception) { }
        try { pos?.Dispose(); } catch (Exception) { }
        try { kiss?.Dispose(); } catch (Exception) { }
        lock (_lk) DropPsk();
        if (isc != null) { try { isc.PacketReceived -= OnIsPacket; isc.Stop(); } catch (Exception) { } }
        try { _trace?.FlushPending("motor detenido antes de escribirse"); } catch (Exception) { }
        lock (_lk)
        {
            _pump = null; _ctl = null; _engine = null; _beacons = null; _messages = null; _router = null; _gate = null; _isToRf = null; _digi = null; _cts = null; _loop = null; _profile ??= null;
            Enqueue(HostEventKind.Lifecycle, why, null);
            _state = HostState.Stopped; _startedAt = null;
        }
    }

    /// <summary>Activa otro perfil (o el mismo, modificado) sin reiniciar. Invalida SIEMPRE la autorizacion de TX (como al guardar un perfil) y, si cambia el servidor, la cuenta o el filtro de APRS-IS,
    /// cierra el cliente anterior antes de abrir el nuevo.</summary>
    public StartResult ActivateProfile(Profile profile)
    {
        lock (_lk)
        {
            if (_state != HostState.Running) return new StartResult(false, "El motor no esta en marcha.", Array.Empty<string>());
            var v = ProfileValidator.Validate(profile);
            if (!v.IsValid) return new StartResult(false, "Perfil invalido: se mantiene el anterior.", v.Errors.Select(e => e.Path + ": " + e.Message).ToList());
            _ctl!.NotifyProfileChanged();
            _profile = profile; SwitchPosition(profile); SwitchKiss(profile); _beacons!.SetProfile(profile); _messages!.SetProfile(profile);
            _router = NewRouter(profile); SwitchIs(profile); SwitchGate(profile); SwitchIsToRf(profile); SwitchDigi(profile); SwitchPsk(profile);
            Enqueue(HostEventKind.Lifecycle, $"perfil «{profile.Id}» activado; TX deshabilitado hasta nueva confirmacion del operador", null);
            return new StartResult(true, "Perfil activado.", Array.Empty<string>());
        }
    }

    // ------------------------------------------------------------------ APRS-IS: un unico responsable
    private AprsIsRouter NewRouter(Profile p)
    {
        var r = new AprsIsRouter(p.Station.FullCallsign, _messages);
        r.Unhandled += (pkt, cls) => Enqueue(HostEventKind.IsPacket, $"APRS-IS {cls}: {pkt.Source}>{pkt.Destination}", pkt);
        return r;
    }

    private static string KeyOf(Profile p, string login) => p.AprsIs.Enabled ? string.Join("|", p.AprsIs.Host, p.AprsIs.Port, p.AprsIs.Filter, p.AprsIs.SecretRef, p.Station.FullCallsign, login) : "";

    private void SwitchIs(Profile p)      // con el cerrojo tomado
    {
        var login = _parts.AprsIsLoginCallsign ?? p.Station.FullCallsign; var key = KeyOf(p, login);
        if (_is != null && key == _isKey)
        {
            _is.PacketReceived -= OnIsPacket; _is.PacketReceived += OnIsPacket;       // el enrutador se recreo: mismo cliente, misma conexion
            return;
        }
        if (_is != null)                                                              // primero cerrar el anterior, despues abrir el nuevo
        {
            var old = _is; _sink!.Set(null); _is = null; _isKey = "";
            old.PacketReceived -= OnIsPacket; old.Stop();
        }
        if (!p.AprsIs.Enabled) return;
        try
        {
            var c = AprsIsClient.FromProfile(p, _parts.Secrets, _parts.Connector, _parts.AprsIsClock, _parts.AprsIsOptions, login);
            c.StateChanged += s => Enqueue(HostEventKind.AprsIs, "APRS-IS: " + s, s);
            c.PacketReceived += OnIsPacket;
            var tr = _trace; if (tr != null) c.GateOutcome += tr.OnOutcome;
            _is = c; _isKey = key; _sink!.Set(c); c.Start();
        }
        catch (Exception e) { Enqueue(HostEventKind.Error, "APRS-IS no disponible: " + e.Message, null); }
    }

    /// <summary>El reenvio RF→IS existe solo si el perfil es un iGate (<c>RxOnlyIgate</c> o <c>Igate</c>) con APRS-IS habilitado. Usa la salida compartida (la unica conexion) por su canal propio.</summary>
    private void SwitchGate(Profile p)
    {
        if (!(p.AprsIs.Enabled && p.Role is StationRole.RxOnlyIgate or StationRole.Igate)) { _gate = null; return; }
        if (_gate != null) return;
        var g = new RfToIsGate(_sink!, () => _profile?.Station.FullCallsign ?? "", _parts.Clock);
        g.QarFor = src => Volatile.Read(ref _isToRf)?.CanDeliverTo(src) == true;           // «qAR» solo si de verdad podria entregarle un mensaje por RF; si no, «qAO»
        g.Decided += d => { _trace?.OnDecision(d); Enqueue(HostEventKind.Gate, $"RF→IS {d.Verdict}: {d.Packet.Source}>{d.Packet.Destination}: {d.Reason}", d); if (d.Verdict == GateVerdict.Forwarded && d.Line != null) Volatile.Read(ref _isToRf)?.NoteForwardedToIs(d.Line); };
        _gate = g;
    }

    /// <summary>IS→RF: existe solo en un perfil <c>Igate</c> con APRS-IS, TX e IS→RF habilitados (todo desactivado por defecto). Su UNICA salida es <see cref="TxEngine.Submit"/> con <see cref="TxKind.IgateToRf"/>:
    /// sin acceso al audio, al PTT ni al transporte. Se recrea con cada perfil (la memoria de «oidos por RF» empieza vacia).</summary>
    private void SwitchIsToRf(Profile p)
    {
        var old = _isToRf; _filtLast = ""; _filtNext = DateTimeOffset.MinValue;
        if (!(p.Role == StationRole.Igate && p.AprsIs.Enabled) || _engine == null) { _isToRf = null; return; }
        bool on = p.Tx.Enabled && p.Tx.IgateToRf.Enabled;                       // la pasarela existe en todo iGate bidireccional (recuerda lo oido por RF); solo REENVIA con el interruptor encendido
        var eng = _engine; var ctl = _ctl;
        var g = new IsToRfGate((frame, desc) => eng.Submit(frame, TxKind.IgateToRf, desc), () => _profile?.Station.FullCallsign ?? "", _parts.Clock,
                               new IsToRfOptions { Enabled = on, MaxPerMinute = p.Tx.IgateToRf.MaxPerMinute }) { TxCapable = () => ctl?.State is TxState.Enabled or TxState.Transmitting };
        if (old != null) g.CopyHeardFrom(old);
        g.Decided += OnIsToRfDecided;
        _isToRf = g;
    }

    private void OnIsToRfDecided(IsToRfDecision d)
    {
        var inf = d.Packet.Info ?? ""; bool isMsg = inf.Length >= 11 && inf[0] == ':' && inf[10] == ':';
        if (Volatile.Read(ref _isToRf)?.Enabled != true || !(d.Accepted || isMsg)) return;                    // apagado: no se registra nada; encendido: TODO mensaje evaluado (aceptado o rechazado, con su motivo)
        string to = isMsg ? inf.Substring(1, 9).Trim() : d.Packet.Destination;
        Enqueue(HostEventKind.Gate, $"IS→RF {(d.Accepted ? "ACEPTADO" : "RECHAZADO")}: {d.Packet.Source}>{to}: {d.Reason}" + (d.Accepted && d.Frame != null ? " · trama " + d.Frame : ""), d);
    }

    /// <summary>TNC KISS externo: con <c>ExternalTnc.Enabled</c> es la UNICA fuente RX (Dire Wolf se ignora); sin el, KISS no existe. Solo recibe: su enlace no tiene escritura. Cambiar de perfil cierra el enlace anterior antes de abrir el nuevo.</summary>
    private void SwitchKiss(Profile p)
    {
        var old = _kiss; _kiss = null; _kissMode = false;
        if (old != null) { try { old.Dispose(); } catch (Exception) { } }
        if (!p.ExternalTnc.Enabled) return;
        var k = Kiss.KissTncSource.For(p, _parts.KissLinks, OnRfPacket, _parts.Clock, _parts.KissOptions);
        k.StateChanged += st => Enqueue(HostEventKind.Kiss, $"TNC KISS {st.Target}: {st.State}: {st.Detail}", st);
        _kiss = k; _kissMode = true;
        try { k.Start(); } catch (Exception e) { Enqueue(HostEventKind.Error, "TNC KISS no disponible: " + e.Message, null); }
        var s0 = k.Status(); Enqueue(HostEventKind.Kiss, $"TNC KISS {s0.Target}: {s0.State}: {s0.Detail}", s0);
    }

    /// <summary>Fuente de posicion del perfil: fija, GPS NMEA (solo con fabrica de puertos inyectada y puerto sin conflicto con PTT/TNC) o ninguna. Cambiar de perfil cierra la anterior (y su puerto) antes de abrir la nueva.</summary>
    private void SwitchPosition(Profile p)
    {
        var old = _pos; _pos = null; _beacons!.Positions = null;
        if (old != null) { try { old.Dispose(); } catch (Exception) { } }
        var src = Position.PositionSources.For(p, _parts.GpsPorts, _parts.Clock, _parts.GpsOptions);
        src.Changed += r => Enqueue(HostEventKind.Position, $"posicion {src.Name}: {r.State}: {r.Reason}", r);
        _pos = src; _beacons.Positions = src;
        try { src.Start(); } catch (Exception e) { Enqueue(HostEventKind.Error, "fuente de posicion no disponible: " + e.Message, null); }
        var first = src.Current(_parts.Clock.UtcNow); Enqueue(HostEventKind.Position, $"posicion {src.Name}: {first.State}: {first.Reason}", first);
    }

    /// <summary>Digipeater: existe solo con TX y <c>Tx.Digipeater.Enabled</c> (ambos desactivados por defecto) y sin TNC KISS (sin DCD). Su UNICA salida es <see cref="TxEngine.SubmitDigipeat"/>: sin acceso al audio, al PTT ni al transporte.</summary>
    private void SwitchDigi(Profile p)
    {
        var old = _digi;
        if (!(p.Tx.Enabled && p.Tx.Digipeater.Enabled) || p.ExternalTnc.Enabled || _engine == null) { _digi = null; return; }
        var eng = _engine; var ctl = _ctl;
        var d = new Digipeater((frame, desc) => eng.SubmitDigipeat(frame, desc), () => _profile?.Station.FullCallsign ?? "", _parts.Clock, DigipeaterOptions.From(p.Tx.Digipeater))
        { TxReady = () => ctl?.State is TxState.Enabled or TxState.Transmitting };
        if (old != null && old.Options.Enabled) d.CopyMemoryFrom(old);
        d.Decided += x => { if (x.Outcome is not (DigiOutcome.NoRequest or DigiOutcome.NotActive)) Enqueue(HostEventKind.Digipeat, $"digipeater {(x.Repeated ? "retransmite" : "descarta")}: {x.Packet.Source}>{x.Packet.Destination}: {x.Reason}", x); };
        _digi = d;
    }

    /// <summary>Informes a PSK Reporter: solo si el perfil los activa (desactivados de origen), el motor tiene donde guardar los limites y el perfil identifica al receptor. Independiente de TX. Con <c>Service</c> va al servicio real; sin el, prueba local en 127.0.0.1.
    /// Si el receptor no cambia se conserva la sesion (pendientes, contadores y puerto de origen).</summary>
    private void SwitchPsk(Profile p)      // con el cerrojo tomado
    {
        if (p.PskReporter is not { Enabled: true } s) { DropPsk(); _pskWhy = "desactivado en el perfil"; return; }
        if (_parts.PskStatePath is not { } state) { DropPsk(); _pskWhy = "este motor no tiene dónde conservar los límites"; return; }
        var receiver = Reporting.PskReceiver.From(p, AppVersion.Number, out var why);
        if (receiver == null) { DropPsk(); _pskWhy = why; PskProblem(null, s.Service, "no informa: " + why); return; }
        if (s.Service && !_parts.PskLiveInput) { DropPsk(); _pskWhy = "la entrada no es radio en vivo (archivo de audio)"; return; }
        var key = receiver + "|" + (s.Service ? "servicio" : "local " + s.EffectiveLocalPort());
        if (_psk != null && key == _pskKey) return;
        DropPsk();
        try
        {
            _psk = s.Service ? Reporting.PskReporterSession.OpenService(receiver, state, _parts.Clock.UtcNow, _parts.PskService, _parts.PskRandom)
                : Reporting.PskReporterSession.Open(receiver, state, _parts.Clock.UtcNow, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, s.EffectiveLocalPort()), _parts.PskRandom);
            _pskKey = key;
            if (_parts.PskOwnPackets is { } own) _psk.Locate = (call, now) => Reporting.PskSenderLocator.Resolve(call, own(call, now - Reporting.PskSenderLocator.MaxAge), now);
            var who = $"receptor {receiver.Callsign} {receiver.Locator} {receiver.FrequencyHz} Hz «{receiver.Software}»";
            Enqueue(HostEventKind.Lifecycle, s.Service ? $"PSK Reporter ACTIVO: {who}, destino {_parts.PskService.Host}:{_parts.PskService.Port}; solo recepciones RF en vivo"
                : $"PSK Reporter en PRUEBA LOCAL: {who}, destino {_psk.Target}; nada sale de esta PC", null);
        }
        catch (Exception e) { _pskWhy = "no se pudo abrir: " + e.Message; PskProblem(receiver, s.Service, _pskWhy); }
    }

    private string _pskProblem = "";

    /// <summary>Un error de PSK Reporter queda en el Registro (clase propia) y en el registro del motor.</summary>
    private void PskProblem(Reporting.PskReceiver? receiver, bool service, string error)
    {
        var entry = Reporting.PskLogEntry.For(receiver, service) with { Error = error };
        Enqueue(HostEventKind.Psk, entry.Summary(), entry);
    }

    private static Reporting.PskLogEntry PskEntry(Reporting.PskReporterSession s, Reporting.PskSent d, bool service, string error) => Reporting.PskLogEntry.For(s.Receiver, service) with
    {
        Error = error, Destination = d.Destination.ToString(), Datagram = d.Number, Sequence = d.Sequence, Observation = d.Observation, SourcePort = d.SourcePort, Bytes = d.Bytes, Descriptors = d.Descriptors,
        Spots = d.Spots.Select(Reporting.PskLogEntry.SpotOf).ToList()
    };

    private void DropPsk() { var old = _psk; _psk = null; _pskKey = ""; _pskWhy = "motor detenido"; try { old?.Dispose(); } catch (Exception) { } }

    private void PskTick()
    {
        var s = Volatile.Read(ref _psk); if (s == null) return;
        int errors = s.Counters.SendErrors, n = s.Tick(_parts.Clock.UtcNow);
        var status = s.Status(); bool service = status.Service != null;
        if (n > 0 && s.LastDatagram is { } d)
            Enqueue(HostEventKind.Psk, $"PSK Reporter{(service ? "" : " (prueba local)")}: enviado por UDP el datagrama {d.Number} (secuencia {d.Sequence}, identificador {d.Observation:X8}, {d.Bytes} bytes, {(d.Descriptors ? "con" : "sin")} descripciones, puerto de origen {d.SourcePort}) a {d.Destination}: "
                + string.Join(", ", d.Spots.Select(x => $"{x.Callsign} oída {x.HeardAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z, {(x.Locator.Length > 0 ? "locator " + x.Locator : "sin locator")}")) + "; UDP no confirma recepción ni publicación", PskEntry(s, d, service, ""));
        else if (s.Counters.SendErrors > errors && s.LastFailure is { } f)
        {
            var entry = PskEntry(s, f, service, s.LastFailureText);
            Enqueue(HostEventKind.Psk, entry.Summary(), entry);
        }
        if (status.Problem != _pskProblem) { _pskProblem = status.Problem; if (status.Problem.Length > 0) PskProblem(s.Receiver, service, status.Problem); }          // una vez por problema, no en cada reintento
    }

    /// <summary>Cambia EN VIVO solo la opcion de PSK Reporter: no reinicia el motor ni toca la transmision.</summary>
    public StartResult SetPskReporter(PskReporterSettings? settings)
    {
        StartResult result;
        lock (_lk)
        {
            if (_state != HostState.Running || _profile == null) return new StartResult(false, "El motor no esta en marcha.", Array.Empty<string>());
            _profile.PskReporter = settings;
            int waiting = _psk?.Status().Pending ?? 0;
            SwitchPsk(_profile);          // apagado: la sesion se descarta con sus pendientes, que nunca llegan a enviarse
            if (settings is not { Enabled: true }) Enqueue(HostEventKind.Lifecycle, "PSK Reporter desactivado" + (waiting > 0 ? $": {waiting} en espera descartadas sin enviar" : ""), null);
            result = _psk != null || settings is not { Enabled: true } ? new StartResult(true, "Aplicado.", Array.Empty<string>()) : new StartResult(false, "PSK Reporter no informa: " + _pskWhy, Array.Empty<string>());
        }
        return result;
    }

    /// <summary>Cambia EN VIVO solo los ajustes del digipeater, sin detener el motor ni tocar la autorizacion de TX. Al apagarlo no entran nuevas retransmisiones y se cancelan las que aun no activaron el PTT.</summary>
    public StartResult SetDigipeater(DigipeaterSettings settings)
    {
        lock (_lk)
        {
            if (_state != HostState.Running || _profile == null) return new StartResult(false, "El motor no esta en marcha.", Array.Empty<string>());
            var next = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(_profile)).Profile!; next.Tx.Digipeater = settings.Copy();
            var v = ProfileValidator.Validate(next);
            if (!v.IsValid) return new StartResult(false, "Ajustes del digipeater no validos.", v.Errors.Select(e => e.Path + ": " + e.Message).ToList());
            _profile.Tx.Digipeater = settings.Copy();
            SwitchDigi(_profile);                                                  // primero deja de ofrecer paquetes; despues el controlador y la cola
            _ctl!.UpdateDigipeater(settings);
            if (!settings.Enabled) _engine!.CancelDigipeats("digipeater apagado");
            Enqueue(HostEventKind.Lifecycle, $"digipeater {(settings.Enabled ? "encendido (" + (settings.EffectiveMode() == DigipeaterMode.FillIn ? "relleno WIDE1-1" : "regional " + string.Join(", ", settings.EffectiveAliases())) + ")" : "apagado")}", null);
            return new StartResult(true, "Aplicado.", Array.Empty<string>());
        }
    }

    private void OnIsPacket(AprsIsPacket p)
    {
        Interlocked.Increment(ref _isPk);
        try { RxTap?.Is(p); } catch (Exception) { }
        Volatile.Read(ref _router)?.OnPacket(p);          // sin el cerrojo del anfitrion: Stop/ActivateProfile esperan al hilo del cliente
        try { Volatile.Read(ref _isToRf)?.Offer(p); } catch (Exception) { }        // IS→RF: solo decide; la salida es TxEngine → TxController
    }

    // ------------------------------------------------------------------ RF (Dire Wolf es solo RX)
    /// <summary>Entrada de los paquetes que decodifica Dire Wolf (el adaptador esta pendiente: hoy Dire Wolf no ofrece KISS/AGW por diseno). Conserva origen y ruta completos.</summary>
    public void OnRfPacket(RfPacket p)
    {
        MessageManager? m;
        lock (_lk) { if (_state != HostState.Running) return; m = _messages; }
        if (_kissMode != (p.Origin == "KISS")) { Interlocked.Increment(ref _rxIgnored); return; }          // una sola fuente RX activa: sin duplicados entre Dire Wolf y el TNC
        Interlocked.Increment(ref _rf);
        try { _parts.Activity?.PacketDecoded(_parts.Clock.UtcNow); } catch (Exception) { }          // un paquete decodificado: la actividad termino como muy tarde ahora (base de la espera de silencio)
        try { RxTap?.Rf(p); } catch (Exception) { }
        try { Volatile.Read(ref _isToRf)?.ObserveRf(p); } catch (Exception) { }
        try { Volatile.Read(ref _digi)?.Offer(p); } catch (Exception) { }          // digipetidor: solo decide; la salida es TxEngine → TxController
        try
        {
            if (Volatile.Read(ref _psk) is { } psk)                                     // PSK Reporter: solo anota; envia el reloj lento
            {
                var h = psk.Heard(p, out var queued);
                if (queued) Enqueue(HostEventKind.Lifecycle, $"PSK Reporter: en espera {h.Call} ({h.Reason}), oída {p.At.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z en {p.Source}>{p.Destination}{(p.Path.Count > 0 ? "," + string.Join(",", p.Path) : "")}", null);
            }
        }
        catch (Exception) { }
        Enqueue(HostEventKind.RfPacket, $"RF {p.Source}>{p.Destination}{(p.Path.Count > 0 ? "," + string.Join(",", p.Path) : "")}{(p.Origin == "KISS" ? " [TNC KISS]" : "")}", p);      // la fuente (audio/Dire Wolf o TNC KISS) se distingue en el diagnostico
        try { m?.Receive(p.Source, p.Info, MessageTransport.Rf); }
        catch (Exception e) { Enqueue(HostEventKind.Error, "fallo al procesar un paquete RF: " + e.Message, null); }
        RfToIsOutcome o; try { o = (Volatile.Read(ref _gate) as IRfToIsGate ?? _parts.RfToIsGate).Offer(p); } catch (Exception) { o = RfToIsOutcome.Dropped; }
        if (o != RfToIsOutcome.Forwarded) Interlocked.Increment(ref _rfNot);
    }

    /// <summary>Adaptador de la consola de Dire Wolf conectado a <see cref="OnRfPacket"/>. Alimentarlo con lineas (directamente o con <see cref="DirewolfConsoleFollower"/>).</summary>
    public DirewolfRxAdapter CreateRxAdapter(bool? exact = null) { bool ex; lock (_lk) ex = exact ?? (_gate != null || _digi != null || _psk != null); return new(OnRfPacket, _parts.Clock, ex); }

    /// <summary>Linea de comandos de Dire Wolf para este motor: solo RX; con <c>-d p</c> cuando hay reenvio RF→IS (necesita los bytes exactos). Nunca <c>-d i</c>.</summary>
    public string DirewolfCommandLine(string confPath, string logDir)
    {
        Profile? p; bool hex; lock (_lk) { p = _profile; hex = _gate != null || _digi != null || _psk != null; }
        if (p == null) throw new InvalidOperationException("El motor no tiene perfil activo.");
        return DirewolfConfigGenerator.CommandLine(p, confPath, logDir, hex);
    }

    public bool OnRfLine(string tnc2Line)
    {
        var p = RfPacket.TryParse(tnc2Line, _parts.Clock.UtcNow);
        if (p == null) return false;
        OnRfPacket(p); return true;
    }

    /// <summary>Configuracion de Dire Wolf coherente con este motor: solo RX, sin KISS/AGW, sin su propia conexion con APRS-IS ni sus balizas (los gestiona la aplicacion).</summary>
    public string GenerateDirewolfConf(ResolvedPorts ports)
    {
        Profile? p; lock (_lk) p = _profile;
        if (p == null) throw new InvalidOperationException("El motor no tiene perfil activo.");
        return DirewolfConfigGenerator.Generate(p, ports, appSendsAprsIsBeacons: true, appOwnsAprsIsConnection: true, appHandlesIsToRf: true, appHandlesDigipeater: true);
    }

    /// <summary>Lleva los hechos de TX (solicitud, PTT, audio, fin, error) a los eventos del motor, de donde los recoge el registrador. No bloquea ni lanza.</summary>
    private sealed class TxActivityTap : ITxActivitySink
    {
        private readonly EngineHost _h; public TxActivityTap(EngineHost h) { _h = h; }
        public void Record(TxActivityEvent e) { try { _h.Enqueue(HostEventKind.TxActivity, $"TX {e.Stage}: {e.Detail}", e); } catch (Exception) { } }
    }

    // ------------------------------------------------------------------ eventos y reloj lento
    private void Enqueue(HostEventKind kind, string text, object? data)
    {
        var ev = new HostEvent(Interlocked.Increment(ref _seq), _parts.Clock.UtcNow, kind, text, data);
        _queue.Enqueue(ev);
        while (_queue.Count > 5000 && _queue.TryDequeue(out _)) Interlocked.Increment(ref _lost);
    }

    private void DispatchPending()
    {
        lock (_dispLk) while (_queue.TryDequeue(out var ev))
        {
            lock (_recent) { _recent.Add(ev); if (_recent.Count > 500) _recent.RemoveRange(0, _recent.Count - 500); }
            var h = Event; if (h == null) continue;
            foreach (var d in h.GetInvocationList().Cast<Action<HostEvent>>()) { try { d(ev); } catch (Exception) { Interlocked.Increment(ref _handlerErrors); } }
        }
    }

    public IReadOnlyList<HostEvent> RecentEvents() { lock (_recent) return _recent.ToList(); }

    private void Loop(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew(); var next = TimeSpan.Zero;
        while (!ct.IsCancellationRequested)
        {
            DispatchPending();
            if (sw.Elapsed >= next) { next = sw.Elapsed + _parts.SlowTick; SlowTick(); }
            ct.WaitHandle.WaitOne(20);
        }
    }

    private DateTimeOffset _filtNext = DateTimeOffset.MinValue; private string _filtLast = "";

    /// <summary>iGate bidireccional con el filtro del PERFIL vacio: el filtro de APRS-IS sigue a las estaciones oidas por RF (mensajes dirigidos a ellas). Con el reenvio apagado vuelve al filtro basico.</summary>
    private void UpdateIsFilter()
    {
        AprsIsClient? c; IsToRfGate? g; Profile? p; lock (_lk) { c = _is; g = _isToRf; p = _profile; }
        if (c == null || p == null) return;
        var now = _parts.Clock.UtcNow; if (now < _filtNext) return;
        string baseF; int heardN = 0;
        if (!string.IsNullOrWhiteSpace(p.AprsIs.Filter)) baseF = p.AprsIs.Filter.Trim();                       // filtro explicito del perfil: manda
        else
        {
            var heard = g != null && g.Enabled ? g.HeardCallsigns(20) : (IReadOnlyList<string>)Array.Empty<string>(); heardN = heard.Count;
            baseF = AprsIsFilter.WithOwnPackets(g != null && g.Enabled ? AprsIsFilter.ForIgate(p.Station.FullCallsign, heard) : AprsIsFilter.ForMessaging(p.Station.FullCallsign.ToUpperInvariant()), p.Station.FullCallsign, p.AprsIs.TrackOwnPackets);
        }
        var area = _areaTok; var have = baseF.Split(' ', StringSplitOptions.RemoveEmptyEntries); var f = baseF; foreach (var tk in area.Split(' ', StringSplitOptions.RemoveEmptyEntries)) if (!have.Contains(tk)) f = AprsIsFilter.Combine(f, tk);      // area visible del mapa ADEMAS de mensajeria y seguimiento propios
        foreach (var tk in _followTok.Split(' ', StringSplitOptions.RemoveEmptyEntries)) if (!have.Contains(tk)) f = AprsIsFilter.Combine(f, tk);      // indicativos que el usuario sigue desde el mapa (b/…)
        if (f.Length > AprsIsFilter.MaxLength) f = baseF;
        if (f == c.CurrentFilter) return;
        _filtNext = now + TimeSpan.FromSeconds(area.Length > 0 ? 3 : 30);
        if (c.UpdateFilter(f)) Enqueue(HostEventKind.Lifecycle, $"filtro de APRS-IS actualizado ({heardN} estaciones oídas por RF{(area.Length > 0 ? ", zona visible del mapa" : "")}): {f}", null);
        _filtLast = f;
    }

    private volatile string _areaTok = "";
    /// <summary>Filtro de area vigente pedido por el mapa (<c>a/…</c>), o vacio.</summary>
    public string MapAreaFilter => _areaTok;
    /// <summary>Suscribe APRS-IS a las zonas pedidas por el mapa (la region fija alrededor de la estacion propia y la vista actual; se SUMAN a los filtros de mensajeria y seguimiento propios y se aplican sin reconectar en el proximo ciclo
    /// del reloj lento). Las zonas invalidas se ignoran; false si ninguna es valida.</summary>
    public bool SetMapAreas(IEnumerable<(double North, double West, double South, double East)> boxes)
    {
        var toks = new List<string>(); foreach (var b in boxes) { var a = AprsIsFilter.Area(b.North, b.West, b.South, b.East); if (a != null && !toks.Contains(a)) toks.Add(a); }
        if (toks.Count == 0) return false; var j = string.Join(" ", toks);
        if (j != _areaTok) { _areaTok = j; _filtNext = DateTimeOffset.MinValue; }
        return true;
    }
    private volatile string _followTok = "";
    public string FollowFilter => _followTok;
    /// <summary>Seguimiento de indicativos pedido desde el mapa («Buscar indicativo» sin posicion guardada): filtro <c>b/…</c>, se suma a los demas sin reconectar. Lista vacia lo quita.</summary>
    public void SetFollow(IEnumerable<string> calls)
    {
        var toks = calls.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^[A-Z0-9]{1,9}(-[0-9]{1,2}|\\*)?$")).Distinct().Take(5).Select(x => "b/" + x);
        var j = string.Join(" ", toks); if (j != _followTok) { _followTok = j; _filtNext = DateTimeOffset.MinValue; }
    }
    /// <summary>Quita la suscripcion por area (vuelve al filtro de mensajeria y seguimiento).</summary>
    public void ClearMapArea() { if (_areaTok.Length > 0) { _areaTok = ""; _filtNext = DateTimeOffset.MinValue; } }

    private void SlowTick()
    {
        BeaconScheduler? b; MessageManager? m; lock (_lk) { b = _beacons; m = _messages; }
        try { b?.Tick(); m?.Tick(); UpdateIsFilter(); }
        catch (Exception e) { Enqueue(HostEventKind.Error, "fallo del reloj de balizas/mensajes: " + e.Message, null); }
        try { PskTick(); }
        catch (Exception e) { PskProblem(Volatile.Read(ref _psk)?.Receiver, true, "fallo interno: " + e.Message); }
    }

    /// <summary>Ejecuta ahora el reloj lento y entrega los eventos pendientes (lo hace solo el hilo del motor; util para pruebas con reloj simulado).</summary>
    public void TickNow() { SlowTick(); DispatchPending(); }

    public HostStatus Status()
    {
        lock (_lk)
            return new HostStatus(_state, _profile?.Id, _ctl?.Status(), _is?.Status(), _beacons?.Status() ?? Array.Empty<BeaconStatus>(),
                                  _messages?.History().Count(h => h.Direction == MessageDirection.Out && h.State is MessageState.Pending or MessageState.SentToTransport) ?? 0,
                                  Interlocked.Read(ref _rf), Interlocked.Read(ref _rfNot), Interlocked.Read(ref _isPk), Interlocked.Read(ref _lost), _startedAt, _trace?.Counters());
    }
}

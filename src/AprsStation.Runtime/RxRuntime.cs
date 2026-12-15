using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Audio;
using AprsStation.Core.Engine;
using AprsStation.Core.Generation;
using AprsStation.Core.Messaging;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Core.Tx;
using AprsStation.Core.Validation;

namespace AprsStation.Runtime;

public sealed record RxOptions
{
    public string ProfileId { get; init; } = "";
    public string? Home { get; init; }
    public string? DirewolfDir { get; init; }
    /// <summary>Solo pruebas aisladas: sustituye la captura de una entrada de Windows (en aislamiento no se abre un dispositivo real).</summary>
    public WindowsCaptureSource? WindowsCapture { get; init; }
    /// <summary>Reproduce este WAV por la entrada de Dire Wolf (perfil con audio.input.api = stdin).</summary>
    public string? Wav { get; init; }
    public string? Db { get; init; }
    public int UdpPort { get; init; } = RxRuntime.StationUdpPort;
    /// <summary>Permite APRS-IS (y el servidor remoto) SI el perfil lo activa. Sin esto APRS-IS queda apagado en memoria aunque el perfil lo active.</summary>
    public bool AprsIs { get; init; }
    /// <summary>Archivo con el passcode para guardarlo en DPAPI (solo con AprsIs). No se muestra.</summary>
    public string? ImportPasscodeFile { get; init; }
    public string? BridgeExe { get; init; }
    public string? BridgeReplay { get; init; }
    public int BridgeReplayStart { get; init; }
    public bool KeepRaw { get; init; }
    /// <summary>0 = hasta que se pida parar.</summary>
    public int RunSeconds { get; init; }
    /// <summary>Inventario de audio de Windows (solo consulta, no abre dispositivos). null = el real. Las pruebas inyectan uno simulado.</summary>
    public Func<AprsStation.Core.Audio.AudioInventory>? InventoryProvider { get; init; }
    /// <summary>Fabrica de puertos GPS. null = la real (Win32) SOLO si el perfil usa GPS; las pruebas inyectan una simulada.</summary>
    public AprsStation.Core.Position.IGpsPortFactory? GpsPorts { get; init; }
    /// <summary>Fabrica de enlaces KISS (TNC externo): null = la real (TCP cliente / serie de solo lectura) SOLO si el perfil usa TNC; las pruebas inyectan una simulada.</summary>
    public AprsStation.Core.Kiss.IKissLinkFactory? KissLinks { get; init; }
    /// <summary>Tiempos y limites de la supervision del puente ASIO (null = los de uso real). Las pruebas los acortan.</summary>
    public BridgeSupervision? BridgeSupervision { get; init; }
    /// <summary>SOLO PRUEBAS (se rechaza fuera del aislamiento tecnico): puerto PTT, salida de audio e inventarios simulados para ejercitar la cadena completa de TX sin equipos.</summary>
    public TxTestHardware? TxTestHardware { get; init; }
    /// <summary>AUTORIZACION EXPLICITA del usuario para que el motor conserve la configuracion de TX del perfil (tx.enabled y balizas por RF) en lugar de forzar solo-recepcion. Por defecto FALSE.
    /// No habilita nada por si sola: el controlador de TX nace siempre Deshabilitado y exige Preparar + Habilitar con el indicativo, y TX real sigue bloqueado mientras el detector de canal no este validado.
    /// El digipetidor y IS→RF se fuerzan a apagado SIEMPRE (otra autorizacion, otra etapa).</summary>
    public bool AllowTx { get; init; }
    /// <summary>Decision del operador: con AllowTx, el perfil con tx.enabled y licencia confirmada y los requisitos cumplidos, el motor prepara y HABILITA TX solo (y renueva la autorizacion al caducar). Nunca tras un fallo (Blocked) ni tras «Desactivar TX» del operador. Por defecto NO.</summary>
    public bool AutoEnableTx { get; init; }
}

/// <summary>Equipos SIMULADOS para pruebas de la cadena de TX dentro del motor real. Las fabricas deben declararse simuladas.</summary>
public sealed record TxTestHardware(ISerialControlPortFactory Serial, IWaveOutFactory WaveOut, Func<AprsStation.Core.Audio.AudioInventory> Inventory, Func<IReadOnlyList<AprsStation.Core.Radio.ComPortInfo>> Ports);

public sealed record RuntimeLine(DateTime At, string Level, string Text);

/// <summary>Instantanea para mostrar: todo es de solo lectura y no contiene credenciales.</summary>
public sealed record RxSnapshot
{
    public bool Running { get; init; }
    public string ProfileId { get; init; } = "";
    public string Callsign { get; init; } = "";
    public string EngineState { get; init; } = "Detenido";
    public string TxState { get; init; } = "Deshabilitado";
    /// <summary>Cola unica de TX: cuantos paquetes esperan y por que («Esperando fin de actividad APRS», «Espera de 5 segundos»…). 0/null si no hay nada pendiente.</summary>
    public int TxQueued { get; init; }
    public string? TxWait { get; init; }
    public string? TxHead { get; init; }
    /// <summary>Base de la espera de silencio: DCD real de Dire Wolf o aproximacion por ultimo paquete decodificado.</summary>
    public string? TxActivityBasis { get; init; }
    /// <summary>Politica de silencio, para supervision externa: fase (Clear/Active/Quiet), si se ha visto alguna linea DCD de Dire Wolf, segundos de DCD activo y espera configurada.</summary>
    public string ActivityPhase { get; init; } = "n/d";
    /// <summary>Causa del impedimento para habilitar TX (null si no hay) y motivo del estado del controlador (p. ej. el fallo que lo bloqueo).</summary>
    public string? TxCause { get; init; }
    public string TxReason { get; init; } = "";
    public bool DcdSeen { get; init; }
    public double DcdActiveSeconds { get; init; }
    public int QuietSeconds { get; init; }
    public long RfPackets { get; init; }
    public string AudioSource { get; init; } = "";          // «Puente ASIO», «UDP», «Reproducción de WAV»…
    public bool AudioRunning { get; init; }
    public string AudioDetail { get; init; } = "";
    public string? AudioStats { get; init; }
    public bool DwRunning { get; init; }
    public int DwPid { get; init; }
    public int DwLaunches { get; init; }
    public long DwLines { get; init; }
    public long DwFrames { get; init; }
    public long DwInvalid { get; init; }
    public AprsIsStatus? Is { get; init; }
    /// <summary>Contadores del reenvio RF→APRS-IS de ESTA ejecucion (null si el motor no esta en marcha).</summary>
    public GateCounters? Gate { get; init; }
    public bool IsEnabled { get; init; }
    public RecorderStatus? Store { get; init; }
    public string DetectorState { get; init; } = "Desconocido";
    public string DetectorReason { get; init; } = "";
    public string ChannelState { get; init; } = "Desconocido";
    public bool ValidatedForLiveRf { get; init; }
    public long ObserverOffered { get; init; }
    public long ObserverDropped { get; init; }
    public int AudioOpens { get; init; }
    public int PttOpens { get; init; }
    public string DbPath { get; init; } = "";
    /// <summary>Fuente de posicion del perfil activo (null con el motor parado).</summary>
    public AprsStation.Core.Position.PositionResult? Position { get; init; }
    public string PositionSource { get; init; } = "";
    /// <summary>Estado de la entrada de audio comprensible para el usuario («Capturando», «Recuperando el puente (intento 2)…»); vacio si no aplica.</summary>
    public string AudioHealth { get; init; } = "";
    /// <summary>La fuente de recepcion es un TNC KISS (alternativa al audio con Dire Wolf).</summary>
    public bool KissMode { get; init; }
    /// <summary>Estado del enlace con el TNC KISS (conexion, tramas, reconexiones); null si la fuente es el audio.</summary>
    public AprsStation.Core.Kiss.KissStatus? Kiss { get; init; }
    /// <summary>Totales REALES de la base (no los de esta sesion): paquetes, recepciones, estaciones y eventos; null si aun no se leyeron.</summary>
    public StoreInfo? Db { get; init; }
}

/// <summary>Motor 1.0 de SOLO RECEPCION como componente: lo usan la consola (Host) y la interfaz grafica. Hace todo el ciclo: perfil → motor (EngineHost) → Dire Wolf bajo ConPTY (-d p) → entrada de audio
/// (puente ASIO propio, UDP o WAV) → detector de canal → APRS-IS/gate RF→IS → SQLite, con supervision y cierre ordenado. TX, PTT, digipeatidor, IS→RF y las balizas de RF quedan apagados en memoria (el GPS, de solo lectura, funciona si el perfil lo usa).
/// Todo se crea y se libera en un hilo propio (los cerrojos con nombre pertenecen a ese hilo).</summary>
public sealed class RxRuntime : IDisposable
{
    public event Action<RuntimeLine>? Line;
    /// <summary>Fuente UNICA del nivel de audio TX: la escribe el sumidero de la transmision real (y el banco de pruebas, si se le pasa este mismo monitor). Vive mas que cada arranque del motor.</summary>
    public TxLevelMonitor TxMeter { get; } = new TxLevelMonitor();
    /// <summary>El controlador de TX del motor en marcha (la unica autoridad), o null si esta detenido. Nace Deshabilitado.</summary>
    public TxController? TxController { get { var h = _host; return h?.Controller; } }
    /// <summary>El motor de TX del motor en marcha (el unico), o null si esta detenido.</summary>
    public TxEngine? TxEngine { get { var h = _host; return h?.TxEngine; } }
    /// <summary>Monitor de canal del motor con veto y autorizacion manual de UN uso (primera prueba supervisada). Sin autorizacion se comporta como el monitor real; null con el motor detenido.</summary>
    public SupervisedChannelMonitor? ManualChannel { get { return _manual; } }
    /// <summary>Seguidor de la actividad APRS del motor en marcha (politica de silencio comun a toda la transmision); null con el motor detenido.</summary>
    public AprsActivityTracker? Activity { get { return _activity; } }
    private volatile AprsActivityTracker? _activity;
    /// <summary>Estado de la cola unica de TX (cuantos esperan y por que: «Esperando fin de actividad APRS», «Espera de 5 segundos»…); null con el motor detenido.</summary>
    public TxQueueStatus? TxQueue { get { var e = _host?.TxEngine; return e?.QueueStatus(); } }
    private volatile SupervisedChannelMonitor? _manual;
    public event Action<RfPacket>? Packet;
    /// <summary>Paquete recibido de APRS-IS que no es un mensaje (posiciones, objetos, estados…): la interfaz lo necesita en vivo para el mapa (los mensajes van al gestor de mensajes).</summary>
    public event Action<AprsIsPacket>? IsPacket;
    public event Action<HostEvent>? HostEvent;
    /// <summary>Observacion meteorologica CWOP recibida de FireNet (lectura; ya sin duplicados de APRS-IS). Nunca pasa por el iGate.</summary>
    public event Action<AprsIsPacket>? CwopPacket;
    private CwopFeed? _cwop; private readonly PacketDedup _dedup = new();
    /// <summary>Estado de la fuente CWOP: (activa, conexion, filtro, recibidos, aceptados, duplicados descartados).</summary>
    public (bool On, string State, string Filter, long Received, long Accepted, long Dups) CwopStatus { get { var c = _cwop; return c == null ? (false, "inactiva", "", 0, 0, _dedup.Duplicates) : (true, c.State.ToString(), c.Filter, c.Received, c.Accepted, _dedup.Duplicates); } }
    private void ApplyCwopArea()
    {
        var c = _cwop; if (c == null) return;
        var ma = _mapArea; var fo = _follow; var tok = AprsIsFilter.Combine((ma ?? new()).Select(b => AprsIsFilter.Area(b.N, b.W, b.S, b.E) ?? "").Concat(fo.Where(x => System.Text.RegularExpressions.Regex.IsMatch(x ?? "", "^[A-Za-z0-9]{1,9}(-[0-9]{1,2}|\\*)?$")).Take(5).Select(x => "b/" + x.ToUpperInvariant())).ToArray());
        c.SetAreas(tok);
    }

    private List<(double N, double W, double S, double E)>? _mapArea;
    /// <summary>Zonas del mapa a las que suscribir APRS-IS (filtros de area; se suman a mensajeria y seguimiento propios). Se recuerdan entre reinicios del motor. false si ninguna es valida.</summary>
    public bool SetMapAreas(IReadOnlyList<(double North, double West, double South, double East)> boxes)
    {
        if (!boxes.Any(b => AprsIsFilter.Area(b.North, b.West, b.South, b.East) != null)) return false;
        _mapArea = boxes.Select(b => (b.North, b.West, b.South, b.East)).ToList(); _host?.SetMapAreas(boxes); ApplyCwopArea(); return true;
    }
    private List<string> _follow = new();
    /// <summary>Indicativos seguidos desde el mapa (filtro b/…): se recuerdan entre reinicios del motor y tambien se piden a la fuente CWOP.</summary>
    public void SetFollow(IEnumerable<string> calls) { _follow = calls.ToList(); _host?.SetFollow(_follow); ApplyCwopArea(); }
    public string FollowFilter => _host?.FollowFilter ?? "";
    public void ClearMapArea() { _mapArea = null; _host?.ClearMapArea(); ApplyCwopArea(); }
    /// <summary>Filtro de area vigente en el motor en marcha (<c>a/…</c>) o vacio.</summary>
    public string MapAreaFilter => _host?.MapAreaFilter ?? "";
    /// <summary>Filtro de APRS-IS efectivo del cliente en marcha (sin credenciales), o vacio.</summary>
    public string IsFilter => _host?.AprsIs?.CurrentFilter ?? "";
    /// <summary>El hilo termino (por parada, fin de la reproduccion o fallo); ExitCode ya es valido.</summary>
    public event Action<int>? Ended;

    private readonly object _lk = new();
    private Thread? _worker; private CancellationTokenSource? _cts; private volatile bool _running;
    private EngineHost? _host; private StoreRecorder? _rec; private IAudioFeeder? _feeder; private ChannelActivityDetector? _det; private RxAudioObserver? _obs; private RxAudioUdpListener? _lis; private TxAssembly? _tx;
    private volatile string _profileId = "", _callsign = "", _audioSource = "", _dbPath = ""; private volatile bool _isEnabled;
    /// <summary>Puerto UDP de audio que usa por omision la estacion instalada.</summary>
    public const int StationUdpPort = 17355;
    private static int FreeUdpPort() { using var s = new UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)); return ((System.Net.IPEndPoint)s.Client.LocalEndPoint!).Port; }
    private volatile TxTestHardware? _testHw;
    /// <summary>Estado del canal que ve el digipeater ahora mismo: «Clear», «Busy» o «Unknown».</summary>
    public string ChannelSense => !_running || _quiet == null ? "Unknown" : _quiet.ImmediateState.ToString();
    /// <summary>Motivo del estado anterior, legible.</summary>
    public string ChannelReason => !_running || _quiet == null ? "motor detenido" : _quiet.ImmediateReason;
    private volatile QuietPeriodMonitor? _quiet;
    private long _dwLines, _dwFrames, _dwInvalid; private int _dwLaunches, _dwPid; private volatile bool _dwRunning; private DirewolfRxAdapter? _adapter;
    private volatile bool _kissMode;
    /// <summary>Destino del TNC del perfil para mostrar: «tcp:host:puerto» o «serial:COMn@baudios».</summary>
    /// <summary>Linea de registro/alerta de un cambio de estado del TNC: la causa primero (la tarjeta de alertas es estrecha) y el destino al final; el arranque normal («conectando») no es un aviso.</summary>
    internal static (string Level, string Text) KissLine(AprsStation.Core.Kiss.KissStatus k)
    {
        string d = (k.Detail ?? "").Replace(k.Target + " ", "").Replace(k.Target, "").Trim();
        switch (k.State)
        {
            case AprsStation.Core.Kiss.KissState.Connected: return ("info", $"Kiss: TNC conectado ({k.Target})");
            case AprsStation.Core.Kiss.KissState.Disconnected when d == "conectando": return ("info", $"Kiss: TNC conectando ({k.Target})");
            case AprsStation.Core.Kiss.KissState.Disconnected: return ("warn", $"Kiss: TNC desconectado: {d} ({k.Target})");
            case AprsStation.Core.Kiss.KissState.Conflict: return ("warn", $"Kiss: TNC bloqueado: {d} ({k.Target})");
            default: return ("info", $"Kiss: TNC {k.State.ToString().ToLowerInvariant()} ({k.Target})");
        }
    }
    internal static string KissTarget(Profile p) { var t = p.ExternalTnc; return t.Transport == TncTransport.Tcp ? $"tcp:{t.Host}:{t.Port}" : $"serial:{(t.SerialPort ?? "").ToUpperInvariant()}@{t.BaudRate}"; }
    public int ExitCode { get; private set; }
    public bool Running => _running;
    public string Summary { get; private set; } = "";

    private void Say(string level, string text) { AppendLog(level, text); try { Line?.Invoke(new RuntimeLine(DateTime.Now, level, text)); } catch (Exception) { } }

    // Registro de texto PERSISTENTE del motor (logs\motor-AAAAMMDD.log, un archivo por dia, los de mas de 14 dias se borran al arrancar): lo que la interfaz muestra en «Alertas» se pierde al cerrarla,
    // esto no. Incluye el ciclo de vida, Dire Wolf, APRS-IS y la supervision del puente (causa, intento, espera, resultado).
    private volatile string _logDir = ""; private readonly object _logLk = new();
    private void AppendLog(string level, string text)
    {
        var d = _logDir; if (d.Length == 0) return;
        try { lock (_logLk) File.AppendAllText(Path.Combine(d, $"motor-{DateTime.Now:yyyyMMdd}.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {text}{Environment.NewLine}", new UTF8Encoding(false)); } catch (Exception) { }
    }
    private void PruneLogs(string dir)
    {
        try { foreach (var f in Directory.GetFiles(dir, "motor-*.log")) if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f); } catch (Exception) { }
    }

    /// <summary>Valida, arranca y devuelve null si todo esta en marcha, o el motivo del rechazo (no queda nada abierto). Bloquea hasta ~25 s.</summary>
    public string? Start(RxOptions o)
    {
        lock (_lk)
        {
            if (_running) return "El motor ya esta en marcha.";
            _running = true; ExitCode = 0; Summary = "";
        }
        string? error = null; var ready = new ManualResetEventSlim(false);
        _cts = new CancellationTokenSource();
        _worker = new Thread(() => Work(o, ready, e => error = e)) { Name = "rx-runtime", IsBackground = true };
        _worker.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(25))) { error ??= "El motor no termino de arrancar a tiempo."; Stop(); }
        if (error != null) { _worker.Join(5000); _running = false; }
        return error;
    }

    /// <summary>Parada ordenada (bloquea hasta terminar, ~15 s como maximo).</summary>
    public void Stop()
    {
        var w = _worker; try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (w != null && w.IsAlive && Thread.CurrentThread != w) w.Join(TimeSpan.FromSeconds(40));
    }

    public void Dispose() { Stop(); _cts?.Dispose(); }

    private int Fail(Action<string> setError, ManualResetEventSlim ready, string msg, int code) { setError(msg); ExitCode = code; ready.Set(); return code; }

    private void Work(RxOptions o, ManualResetEventSlim ready, Action<string> setError)
    {
        int code = 0; bool signalled = false;
        try { code = Run(o, ready, setError, ref signalled); }
        catch (Exception e) { Say("error", "Fallo inesperado del motor: " + e.GetType().Name + ": " + e.Message); code = 7; if (!signalled) { setError("Fallo inesperado: " + e.Message); ready.Set(); } }
        finally { _cwop = null; ExitCode = code; _running = false; _dwRunning = false; _host = null; _manual = null; _activity = null; try { Ended?.Invoke(code); } catch (Exception) { } }
    }

    private int Run(RxOptions o, ManualResetEventSlim ready, Action<string> setError, ref bool signalled)
    {
        var cts = _cts!;
        // El mismo RxRuntime sirve a todos los arranques de la aplicacion (cambio de perfil sin cerrarla): nada de la sesion anterior pasa a esta
        _dwLines = _dwFrames = _dwInvalid = 0; _dwLaunches = 0; _dwPid = 0; _adapter = null; _feeder = null; _obs = null; _lis = null; _txCause = null; _autoNext = DateTime.MinValue;
        AppPaths paths;
        try { paths = o.Home != null ? new AppPaths(o.Home) : AppPaths.Default(); } catch (Exception e) { signalled = true; return Fail(setError, ready, "Carpeta de datos no valida: " + e.Message, 2); }
        try { Directory.CreateDirectory(paths.LogsDir); PruneLogs(paths.LogsDir); _logDir = paths.LogsDir; } catch (Exception) { _logDir = ""; }
        var load = new ProfileStore(paths).Load(o.ProfileId);
        if (!load.IsUsable) { signalled = true; return Fail(setError, ready, "Perfil no utilizable: " + string.Join("; ", load.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Path + ": " + i.Message)), 3); }
        var prof = load.Profile!; var forced = ForceRxOnly(prof, o.AprsIs, o.AllowTx); bool kiss = prof.ExternalTnc.Enabled; _kissMode = kiss;      // fuente RX ALTERNATIVA: TNC KISS en lugar de audio + Dire Wolf
        string winAudio = "";
        Func<int?>? winIndex = null; RxInputPlan? winPlan = null;
        if (!kiss && prof.Audio.Input.Api is AudioApi.WinMM or AudioApi.Wasapi)         // entrada de Windows: Dire Wolf captura directamente el dispositivo WinMM (WASAPI se traduce a su equivalente WinMM)
        {
            var chosen = prof; winIndex = () => WindowsRxInput.Plan(chosen, (o.InventoryProvider ?? WindowsAudio.Capture)()) is { Error: null } now ? now.WinMmIndex : null;     // se resuelve por id en cada apertura
            RxInputPlan plan; try { plan = WindowsRxInput.Plan(prof, (o.InventoryProvider ?? WindowsAudio.Capture)()); } catch (Exception e) { signalled = true; return Fail(setError, ready, "No se pudo consultar el audio de Windows: " + e.Message, 3); }
            if (plan.Error != null) { signalled = true; return Fail(setError, ready, plan.Error, 3); }
            prof = plan.Profile; winAudio = plan.Description; winPlan = plan;
        }
        if (Conflict.Check(prof, o, kiss) is { } clash) { signalled = true; return Fail(setError, ready, clash, 3); }
        _profileId = prof.Id; _callsign = prof.Station.FullCallsign; _isEnabled = prof.AprsIs.Enabled;

        var api = prof.Audio.Input.Api; string? wav = o.Wav;
        if (!kiss && api is not (AudioApi.Stdin or AudioApi.Udp or AudioApi.Asio or AudioApi.WinMM)) { signalled = true; return Fail(setError, ready, $"audio.input.api = {api}: aun no integrado (soportado: stdin con WAV, udp, asio, winmm y wasapi).", 3); }
        if (!kiss && wav != null && api != AudioApi.Stdin) { signalled = true; return Fail(setError, ready, "El WAV exige audio.input.api = stdin.", 3); }
        if (!kiss && wav == null && api == AudioApi.Stdin) { signalled = true; return Fail(setError, ready, "audio.input.api = stdin exige un WAV.", 3); }
        _audioSource = kiss ? "TNC KISS " + KissTarget(prof) : api switch { AudioApi.Asio => o.BridgeReplay != null ? "Puente ASIO (reproducción de prueba)" : "Puente ASIO", AudioApi.Udp => "Audio UDP", AudioApi.WinMM => "Captura de Windows", _ => "Reproducción de WAV" };
        var dwDir = o.DirewolfDir ?? FindDirewolfDir();
        if (!kiss && (dwDir == null || !File.Exists(Path.Combine(dwDir, "direwolf.exe")))) { signalled = true; return Fail(setError, ready, "No se encuentra direwolf.exe.", 3); }
        dwDir ??= "";                                                                                       // con TNC KISS no se usa Dire Wolf
        byte[]? pcm = null;
        if (wav != null) { try { pcm = ReadPcm(wav, prof.Audio.Input.SampleRate, 2); } catch (Exception e) when (e is IOException or InvalidDataException) { signalled = true; return Fail(setError, ready, "WAV no utilizable: " + e.Message, 3); } }
        int udpPort = o.UdpPort; if (AprsStation.Core.Safety.Isolation.Active && udpPort == StationUdpPort) udpPort = FreeUdpPort();          // una prueba jamas ocupa el puerto de audio de la estacion operativa
        var runLimit = o.RunSeconds > 0 ? DateTime.UtcNow.AddSeconds(o.RunSeconds) : DateTime.MaxValue;

        using var single = new Mutex(true, "Local\\AprsStationHostRx." + prof.Id, out var firstHost);       // una sola instancia por perfil
        if (!firstHost) { signalled = true; return Fail(setError, ready, $"Ya hay un motor en ejecucion con el perfil '{prof.Id}'.", 3); }
        bool firstIs = true; using var isLock = prof.AprsIs.Enabled ? new Mutex(true, "Local\\AprsStationHostIs." + prof.Station.FullCallsign, out firstIs) : null;
        if (isLock != null && !firstIs) { signalled = true; return Fail(setError, ready, $"Ya hay un motor con sesion APRS-IS para {prof.Station.FullCallsign}: no se abre una segunda.", 3); }
        var work = paths.GeneratedDir(prof.Id); Directory.CreateDirectory(Path.Combine(work, "log"));

        CarrierDetector? carrier = null;
        var detector = new ChannelActivityDetector(); _det = detector; RxAudioObserver? observer = null; RxAudioUdpListener? obsListener = null; int obsPort = 0;
        if (!kiss && winPlan != null)
        { observer = new RxAudioObserver(detector) { Carrier = carrier = new CarrierDetector() }; _obs = observer; observer.Start(); }      // la alimenta la propia captura (mismas muestras que Dire Wolf)
        if (!kiss && api == AudioApi.Asio)
        {
            try { observer = new RxAudioObserver(detector) { Carrier = carrier = new CarrierDetector() }; obsListener = new RxAudioUdpListener(observer, 0); obsPort = obsListener.Port; observer.Start(); obsListener.Start(); _obs = observer; _lis = obsListener; Say("info", $"Observación de audio RX para el detector de canal: udp://127.0.0.1:{obsPort} (solo bucle local, sin almacenar audio)."); }
            catch (Exception e) when (e is SocketException or IOException) { Say("warn", "Observador de audio no iniciado (" + e.Message + "): el detector queda Desconocido; la recepción sigue."); obsListener?.Dispose(); observer?.Dispose(); obsListener = null; observer = null; obsPort = 0; carrier = null; _obs = null; _lis = null; }
        }
        IAudioFeeder? feeder;
        try { feeder = kiss ? null : winPlan != null ? new WinMmFeeder(udpPort, winPlan.DeviceChannels, winPlan.Channel, winIndex!, observer!, o.WindowsCapture) : AudioFeeders.For(prof, udpPort, work, o.BridgeExe, obsPort, o.BridgeReplay, o.BridgeReplayStart, o.BridgeSupervision); }
        catch (InvalidOperationException e) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, e.Message, 3); }
        if (feeder != null) feeder.Log = (l, t) => Say(l, t);
        if (feeder != null && obsListener != null) { var ol = obsListener; feeder.AudioProgress = () => ol.Datagrams; }      // datagramas que de verdad llegan: distingue «sin audio» de «silencio de RF»
        if (feeder?.Preflight() is { } refuse) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, "Audio en vivo rechazado: " + refuse, 3); }
        _feeder = feeder;
        string db = o.Db ?? Path.Combine(paths.DataDir, "station.db"); _dbPath = db;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(db))!);

        var bh = new FileBeaconHistory(Path.Combine(paths.DataDir, "beacon-state.json")); SeedBeaconHistory(bh, prof, db);
        var activity = new AprsActivityTracker(null, prof.Tx.QuietSeconds); _activity = activity; ICarrierSense carrierSense = (ICarrierSense?)carrier ?? new UnavailableCarrierSense("esta entrada de audio no entrega la copia necesaria (solo ASIO, WinMM y WASAPI)");
        var quiet = new QuietPeriodMonitor(activity, carrierSense); _quiet = quiet;          // POLITICA COMUN: DCD de Dire Wolf + silencio; no se exige COR/squelch ni deteccion de ocupacion
        var hw = o.TxTestHardware;
        if (hw != null && !(AprsStation.Core.Safety.Isolation.Active && hw.Serial.IsSimulated && hw.WaveOut.IsSimulated)) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, "Los equipos de TX de prueba solo se admiten simulados y en aislamiento.", 3); }
        _testHw = hw;
        var tx = TxComponents.ForProfile(prof, new TxComponentOptions { GenPacketsExe = Path.Combine(dwDir ?? "", "gen_packets.exe"), Activity = detector, LevelMonitor = TxMeter, Monitor = quiet, Serial = hw?.Serial, WaveOut = hw?.WaveOut, Inventory = hw?.Inventory }); _tx = tx;
        var parts = EngineParts.ForDevelopment(paths, tx.Modulator, tx.Audio, tx.Ptt, _manual = new SupervisedChannelMonitor(tx.Monitor)) with { Activity = activity, Csma = new CsmaParams(0, 255, 60), BeaconHistory = bh, PskStatePath = Path.Combine(paths.DataDir, "psk-reporter-state.json"), PskLiveInput = wav == null && o.BridgeReplay == null, PskOwnPackets = (call, since) => PskStationPackets.Read(db, call, since), RestoredMessages = () => RestoreMessages(db),
            GpsPorts = o.GpsPorts ?? (prof.Station.Location.Mode == LocationMode.Gps && prof.Gps.Enabled ? new AprsStation.Core.Position.Win32GpsPortFactory() : null),
            KissLinks = kiss ? (o.KissLinks ?? new AprsStation.Core.Kiss.SystemKissLinkFactory()) : null, KissOptions = kiss ? new AprsStation.Core.Kiss.KissTncOptions { AllowRemoteHosts = true } : null };      // la baliza no se repite tras reiniciar
        if (o.AprsIs && prof.AprsIs.Enabled)
        {
            if (string.IsNullOrEmpty(prof.AprsIs.SecretRef)) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, "APRS-IS activo sin referencia al passcode (aprsIs.secretRef).", 3); }
            if (o.ImportPasscodeFile is { } pf)
            {
                string? pc = null; try { pc = File.ReadAllText(pf).Trim(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (pc == null || !Regex.IsMatch(pc, "^-?[0-9]{1,6}$")) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, "Passcode no disponible o con formato invalido en el archivo indicado.", 3); }
                if (parts.Secrets is not DpapiSecretStore ds) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, "DPAPI no disponible; no se importa el passcode.", 3); }
                ds.Set(prof.AprsIs.SecretRef, pc); pc = null; Say("info", "Passcode importado al almacén DPAPI (valor no mostrado).");
            }
            parts = parts with { AprsIsOptions = new AprsIsOptions { AllowRemoteHosts = true } };
        }

        using var rec = new StoreRecorder(db, onOpen: s => s.ImportLegacyTxLogs(paths.LogsDir)) { Own = prof.Station.FullCallsign.ToUpperInvariant() }; _rec = rec;          // al abrir: incorpora (una vez) las emisiones manuales del registro de texto anterior
        using var host = new EngineHost(parts); _host = host;
        rec.Attach(host);
        host.Event += e =>
        {
            if (e.Kind == HostEventKind.Kiss && e.Data is AprsStation.Core.Kiss.KissStatus kz) { var (lvl, txt) = KissLine(kz); Say(lvl, txt); }
            else if (e.Kind is HostEventKind.Lifecycle or HostEventKind.Error or HostEventKind.AprsIs) Say(e.Kind == HostEventKind.Error ? "error" : "info", $"{e.Kind}: {e.Text}");
            else if (e.Kind == HostEventKind.Psk) Say(e.Data is AprsStation.Core.Reporting.PskLogEntry { Failed: true } ? "error" : "info", $"{e.Kind}: {e.Text}");
            if (e.Kind == HostEventKind.Tx && e.Data is TxStateChange tsc && tsc.To == TxState.Blocked) { _txCause = tsc.Reason; try { TxBlocked?.Invoke(tsc.Reason); } catch (Exception) { } }
            if (e.Kind == HostEventKind.RfPacket && e.Data is RfPacket rp) try { Packet?.Invoke(rp); } catch (Exception) { }
            if (e.Kind == HostEventKind.IsPacket && e.Data is AprsIsPacket ip) if (!_dedup.IsDuplicate(ip, "IS")) try { IsPacket?.Invoke(ip); } catch (Exception) { }
            try { HostEvent?.Invoke(e); } catch (Exception) { }
        };
        if (winAudio.Length > 0) Say("info", winAudio + "; no hay medidor de nivel (el audio no pasa por el puente ASIO).");
        var start = host.Start(prof);
        if (_mapArea is { } ma) host.SetMapAreas(ma.Select(x => (x.N, x.W, x.S, x.E)));                // la zona del mapa sobrevive a un reinicio del motor
        host.SetFollow(_follow);
        using var cwop = new CwopFeed(prof.Station.FullCallsign); _cwop = cwop;                          // FireNet (CWOP), solo lectura, conexion APARTE del iGate: no pasa por el enrutador ni por ninguna pasarela
        cwop.Observation += wp => { if (_dedup.IsDuplicate(wp, "CWOP")) return; try { rec.Wx(wp); } catch (Exception) { } try { CwopPacket?.Invoke(wp); } catch (Exception) { } };
        ApplyCwopArea();
        _runProfile = prof; _keepIs = o.AprsIs;
        if (o.AutoEnableTx && o.AllowTx && host.Controller is { } actl) actl.Ticked += () => AutoEnableTick(actl);
        if (!start.Ok) { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, "El motor no arrancó: " + start.Message + " " + string.Join("; ", start.Problems), 4); }
        var confPath = Path.Combine(work, "dw.conf"); string dwArgs = "";
        if (!kiss)
        {
            if (confPath.Length > 90) Say("warn", "La ruta de la configuración supera 90 caracteres; Dire Wolf limita a 99. Use una carpeta de datos más corta.");
            File.WriteAllBytes(confPath, DirewolfConfEncoding.Bytes(host.GenerateDirewolfConf(new ResolvedPorts(udpPort, 0))));         // ASCII/ANSI (un nombre de dispositivo con acentos en UTF-8 no coincidiria en Dire Wolf)
            dwArgs = DirewolfConfigGenerator.CommandLine(prof, confPath, Path.Combine(work, "log"), hexDump: true);       // -d p siempre: bytes AX.25 exactos
        }
        if (feeder != null && !Regex.IsMatch(File.ReadAllText(confPath, System.Text.Encoding.Latin1), $@"(?m)^ADEVICE UDP:{udpPort}\s"))      // puente y Dire Wolf usan el MISMO puerto, comprobado antes de declarar la estacion en marcha
        { obsListener?.Dispose(); observer?.Dispose(); signalled = true; return Fail(setError, ready, $"Configuracion incompatible: Dire Wolf no quedo escuchando en el puerto UDP {udpPort} al que envia el puente de audio.", 3); }
        Say("info", $"Motor RX iniciado · perfil {prof.Id} · fuente RX: {(kiss ? "TNC KISS " + KissTarget(prof) + " (solo recepción)" : "audio con Dire Wolf")} · base de datos {db}" + (forced.Count > 0 ? " · desactivado en memoria: " + string.Join(", ", forced) : ""));
        signalled = true; ready.Set();                                                                    // arrancado: el resto es supervision

        string? rawPcm = null; int lastExit = 0; var sw = Stopwatch.StartNew();
        int quick = 0; bool feederFailed = false, dwFailed = false, feederStarted = false; var sampler = new DetectorSampler(detector);

        try
        {
            if (kiss) while (!cts.IsCancellationRequested && DateTime.UtcNow < runLimit) cts.Token.WaitHandle.WaitOne(250);      // fuente TNC KISS: el enlace lo gestiona el motor (hilo propio con reconexion); aqui solo se espera la parada
            while (!kiss && !cts.IsCancellationRequested && DateTime.UtcNow < runLimit)
            {
                string cmd;
                if (pcm != null) { rawPcm = Path.Combine(work, "audio.raw"); File.WriteAllBytes(rawPcm, pcm); cmd = $"cmd.exe /c \"\"{Path.Combine(dwDir!, "direwolf.exe")}\" {dwArgs} < \"{rawPcm}\"\""; }
                else cmd = $"\"{Path.Combine(dwDir!, "direwolf.exe")}\" {dwArgs}";
                var adapter = host.CreateRxAdapter(exact: true); _adapter = adapter; adapter.Dcd += (ch, on) => activity.DcdChanged(on); adapter.Rejected += (line, why) => _rec?.Invalid(why, line);      // lo que Dire Wolf imprimio y no llego a ser recepcion queda contado y registrado          // DCD real de Dire Wolf (-d o)
                using var raw = o.KeepRaw ? File.Create(Path.Combine(Directory.CreateDirectory(paths.LogsDir).FullName, "dw-console.raw")) : null;
                var t0 = DateTime.UtcNow; Interlocked.Increment(ref _dwLaunches);
                using (var proc = ConPtyProcess.Start(cmd, dwDir!, receiveOnlyVerified: AprsStation.Core.Safety.Isolation.Active && AprsStation.Core.Safety.Isolation.IsReceiveOnlyDirewolfConf(File.ReadAllText(confPath, System.Text.Encoding.Latin1))))
                {
                    _dwPid = proc.ProcessId; _dwRunning = true; activity.SourceLost();          // proceso nuevo: el canal es desconocido hasta que declare su primer DCD
                    long heard = -1; var heardAt = DateTime.UtcNow; string carrierNote = "?"; var carrierAt = DateTime.UtcNow; bool carrierSaid = false, carrierWarned = false;
                    Say("info", $"Dire Wolf lanzado (pid {proc.ProcessId}, intento {_dwLaunches}).");
                    if (feeder != null && !feederStarted) { Thread.Sleep(1000); feeder.Start(); feederStarted = true; }   // primero Dire Wolf (puerto UDP abierto), despues el puente. Una vez por ARRANQUE del motor (no por proceso: _dwLaunches se acumula entre reinicios y Start() escribe bridge.json)
                    var reader = new VtLineReader(proc.Output, raw);
                    using var fol = DirewolfConsoleFollower.FromReader(reader, adapter); fol.Start();
                    while (!proc.WaitForExit(200))
                    {
                        if (cts.IsCancellationRequested || DateTime.UtcNow >= runLimit) break;
                        sampler.Sample();
                        if (carrier != null)
                        {   // el registro explica cuando y por que la medida de portadora deja de ser fiable (mientras tanto no se retransmite)
                            var cs = carrier.State == ChannelState.Unknown ? carrier.Reason : "";
                            if (cs != carrierNote) { carrierNote = cs; carrierAt = DateTime.UtcNow; carrierSaid = false; }
                            if (!carrierSaid && (DateTime.UtcNow - carrierAt).TotalSeconds >= 8) { carrierSaid = true; if (cs.Length > 0) { Say(cs.StartsWith("esperando", StringComparison.Ordinal) ? "info" : "warn", "Detector de portadora no fiable: " + cs + "."); carrierWarned = true; } else if (carrierWarned) { carrierWarned = false; Say("info", $"Detector de portadora operativo (ruido de reposo {carrier.ReferenceDb:0.0} dBFS)."); } }
                        }
                        if (obsListener != null || feeder is WinMmFeeder)
                        {   // sin audio que llegue (puente o captura detenidos o recuperandose) el DCD de Dire Wolf ya no describe el canal
                            long now = obsListener?.Datagrams ?? ((WinMmFeeder)feeder!).Chunks; if (now != heard) { heard = now; heardAt = DateTime.UtcNow; } else if ((DateTime.UtcNow - heardAt).TotalSeconds >= 1) activity.SourceLost();
                        }
                        if (feeder != null && !feeder.Poll()) { Say("error", "Fallo de la entrada de audio: " + feeder.Problem); feederFailed = true; break; }
                    }
                    if (cts.IsCancellationRequested || DateTime.UtcNow >= runLimit || feederFailed) feeder?.Stop();      // se libera el dispositivo antes de cerrar Dire Wolf
                    bool ended = proc.HasExited;
                    if (!ended) { proc.Kill(); proc.WaitForExit(3000); }                                                  // solo el proceso propio
                    lastExit = proc.ExitCode; _dwRunning = false; activity.SourceLost();
                    proc.Dispose(); fol.Stop();
                    if (!ended) Say("info", "Dire Wolf detenido por el motor.");
                }
                var st = adapter.Stats(); Interlocked.Add(ref _dwLines, st.Lines); Interlocked.Add(ref _dwFrames, st.Frames); Interlocked.Add(ref _dwInvalid, st.Invalid); _adapter = null;
                if (rawPcm != null) { try { File.Delete(rawPcm); } catch (IOException) { } }
                if (pcm != null || feederFailed) break;                                                                  // reproduccion: una pasada
                if (cts.IsCancellationRequested || DateTime.UtcNow >= runLimit) break;
                quick = (DateTime.UtcNow - t0).TotalSeconds < 10 ? quick + 1 : 0;                                         // supervision: reinicio con espera creciente; se rinde tras 5 fallos rapidos
                Say("warn", $"Dire Wolf terminó solo (código {lastExit}).");
                if (quick >= 5) { Say("error", "Demasiados fallos seguidos de Dire Wolf: se detiene el motor."); dwFailed = true; break; }
                cts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(30, 2 << quick)));
            }
        }
        finally
        {
            _dwRunning = false;
            if (rawPcm != null) { try { File.Delete(rawPcm); } catch (IOException) { } }
            feeder?.Dispose();                                                                                   // primero el puente (deja de enviar copias), luego el oyente y el observador
            obsListener?.Dispose(); observer?.Dispose();
        }

        // parada ordenada: motor → registrador → liberacion
        Thread.Sleep(300); host.TickNow();
        var isStat = host.AprsIs?.Status(); var hs = host.Status(); var kst = host.KissTnc?.Status(); bool txOff = host.Controller?.State == TxState.Disabled;
        host.Stop(); host.TickNow();
        bool flushed = rec.Flush(TimeSpan.FromSeconds(10)); var rst = rec.Status();
        var sb = new StringBuilder();
        sb.AppendLine($"Dire Wolf: lanzamientos={_dwLaunches} ultimo codigo={lastExit} lineas={_dwLines} tramas={_dwFrames} invalidas={_dwInvalid}");
        if (feeder != null) sb.AppendLine(feeder.Summary());
        sb.AppendLine($"Motor: paquetes RF recibidos={hs.RfPackets} TX={(txOff ? "Disabled" : host.Controller?.State.ToString() ?? "-")} aperturas de salida de audio={tx.Opens.AudioOutputOpens} de puerto PTT={tx.Opens.SerialPortOpens}");
        if (observer != null && obsListener != null) sb.AppendLine($"Observador de audio: datagramas={obsListener.Datagrams} ofrecidos={observer.Offered} descartados={observer.Dropped} invalidos={observer.Invalid} muestras al detector={observer.FedSamples}; {sampler.Summary()}; monitor de canal={tx.Monitor.State} ValidatedForLiveRf={tx.Monitor.ValidatedForLiveRf}");
        if (kiss) sb.AppendLine(kst == null ? "TNC KISS: sin estado" : $"TNC KISS {kst.Target}: estado={kst.State} tramas={kst.Frames} entregadas={kst.Delivered} invalidas={kst.Invalid} comandos ignorados={kst.IgnoredCommands} otros puertos={kst.IgnoredPorts} no APRS={kst.IgnoredNonAprs} reconexiones={kst.Reconnects} (solo recepcion: no se envio nada al TNC)");
        sb.AppendLine("Transporte TX: " + string.Join("; ", tx.Choices));
        sb.AppendLine($"SQLite: disponible={rst.Available} escritos={rst.Written} errores={rst.Errors} perdidos={rst.Lost + rst.Dropped} volcado={(flushed ? "ok" : "incompleto")}");
        if (hs.Gate is { } gc) sb.AppendLine($"Trazabilidad RF→IS: evaluados={gc.Evaluated} unicos={gc.Unique} duplicados={gc.Duplicates} rechazados={gc.Rejected} en cola={gc.Pending} escritos en conexion={gc.Written} no escritos={gc.NotWritten} no determinados={gc.Undetermined} (sin confirmacion externa)");
        if (o.AprsIs && isStat != null) sb.AppendLine($"APRS-IS: estado={isStat.State} login={isStat.Login} servidor={isStat.Server} nombre={isStat.ServerName} conexiones={isStat.Connections} recibidas={isStat.Received} enviadas propias={isStat.Sent} reenviadas RF→IS={isStat.GatedSent} rechazadas={isStat.GateRefused} error={isStat.LastError ?? "-"}");
        sb.Append($"Duracion {sw.Elapsed.TotalSeconds:0.0} s");
        Summary = sb.ToString();
        return feederFailed ? 5 : dwFailed ? 6 : 0;
    }

    // ------------------------------------------------------------------ mensajeria: SOLO por APRS-IS, con el gestor y el unico cliente del motor (nunca RF: TX y PTT siguen bloqueados)
    /// <summary>¿Se puede enviar un mensaje por APRS-IS ahora? Exige motor en marcha, APRS-IS activo en el perfil y sesion VERIFICADA. Si no, el motivo para mostrarlo.</summary>
    public (bool CanSend, string Reason) MessagingAvailability()
    {
        var host = _host; if (!_running || host == null) return (false, "El motor está detenido: no hay conexión APRS-IS.");
        var m = host.Messages; var c = host.AprsIs;
        if (m == null) return (false, "El gestor de mensajes no está activo.");
        if (!_isEnabled || c == null) return (false, "APRS-IS está desactivado en el perfil.");
        if (c.State == AprsIsState.ReadOnly) return (false, "La sesión APRS-IS no está verificada (solo lectura): no se envía.");
        if (!c.IsConnected) return (false, "APRS-IS no está conectado (" + c.State + "): no se envía.");
        return (true, "");
    }

    /// <summary>Registra un mensaje saliente por APRS-IS. Lo escribe el gestor por la conexion unica; «aceptado» NO significa entregado: solo el ACK del destinatario lo confirma.</summary>
    public SendResult SendAprsIsMessage(string? to, string? text)
    {
        var host = _host; var a = MessagingAvailability(); var m = host?.Messages;
        if (!a.CanSend || m == null) return new SendResult(false, null, a.CanSend ? "El gestor de mensajes no está activo." : a.Reason);
        return m.Send(to, text, MessageTransport.AprsIs);
    }

    /// <summary>Disponibilidad del envio de mensajes por RF: motor activo, gestor y cola unica presentes y TX GENERAL habilitado por el operador (el perfil por si solo no basta).</summary>
    public (bool CanSend, string Reason) RfMessagingAvailability()
    {
        var host = _host; if (!_running || host == null) return (false, "El motor está detenido.");
        if (host.Messages == null || host.TxEngine == null || host.Controller == null) return (false, "El gestor de mensajes o la cola de TX no están activos.");
        var st = host.Controller.State;
        if (st == TxState.Blocked) return (false, "TX bloqueada tras un fallo: requiere intervención del operador.");
        if (st == TxState.Disabled) return (false, "La transmisión está apagada: enciéndala en «Transmisión APRS».");
        return (true, "");
    }

    /// <summary>Mensaje APRS por RF: lo registra el gestor existente (ACK, reintentos limitados, historial) y cada intento entra en la COLA UNICA de TX (espera de silencio, limites, PTT unico). «Aceptado» no significa transmitido ni entregado: solo el ACK del destinatario lo confirma.</summary>
    public SendResult SendRfMessage(string? to, string? text)
    {
        var a = RfMessagingAvailability(); var m = _host?.Messages;
        if (!a.CanSend || m == null) return new SendResult(false, null, a.CanSend ? "El gestor de mensajes no está activo." : a.Reason);
        return m.Send(to, text, MessageTransport.Rf);
    }

    /// <summary>Boletin APRS (BLNn): sin identificador ni ACK. Por RF exige la misma disponibilidad que un mensaje RF (TX habilitada por el operador); por APRS-IS, sesion verificada. Lo registra el gestor existente y entra en la MISMA cola de TX.</summary>
    public SendResult SendBulletin(string? name, string? text, bool rf, int repeats, int gapMinutes)
    {
        var a = rf ? RfMessagingAvailability() : MessagingAvailability(); var m = _host?.Messages;
        if (!a.CanSend || m == null) return new SendResult(false, null, a.CanSend ? "El gestor de mensajes no está activo." : a.Reason);
        return m.SendBulletin(name, text, rf ? MessageTransport.Rf : MessageTransport.AprsIs, repeats, gapMinutes);
    }

    private volatile string? _txCause;
    private Profile? _runProfile; private DateTime _autoNext = DateTime.MinValue; private bool _keepIs = true;
    /// <summary>El controlador quedo BLOQUEADO por un fallo (PTT/audio): la aplicacion apaga la llave maestra del perfil y lo informa. Nunca se vuelve a habilitar solo.</summary>
    public event Action<string>? TxBlocked;

    private readonly object _enableLk = new();
    private string? TryEnable(TxController ctl, Profile p)
    {
        lock (_enableLk)                                                       // la habilitacion automatica y la del operador no se pisan
        {
            if (ctl.State is TxState.Enabled or TxState.Transmitting) return null;
            return TryEnableCore(ctl, p);
        }
    }

    private string? TryEnableCore(TxController ctl, Profile p)
    {
        var hw = _testHw;
        var env = hw != null ? new TxEnvironment(hw.Inventory(), hw.Ports()) : new TxEnvironment(WindowsAudio.Capture(), new AprsStation.Core.Radio.RegistryComPortEnumerator().List());
        if (ctl.State == TxState.Disabled) { var pr = ctl.Prepare(p, env); if (!pr.Ok) return string.Join("; ", pr.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Message)); }
        var en = ctl.Enable(p.Station.FullCallsign, env);
        return en.Enabled ? null : en.Message;
    }

    /// <summary>Aplica en vivo el perfil guardado (sin reiniciar Dire Wolf ni el audio): balizas, IS→RF y llave maestra. Invalida la autorizacion del controlador; con la llave encendida se vuelve a habilitar con <see cref="EnableTxNow"/>.</summary>
    public (bool Ok, string Message) ApplyTxProfile(Profile saved)
    {
        var host = _host; if (!_running || host == null) return (true, "El motor está detenido: se aplicará al iniciarlo.");
        if (host.Controller?.State == TxState.Transmitting) return (false, "Hay una transmisión en curso: espere a que termine.");
        var p = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(saved)).Profile!;
        ForceRxOnly(p, _keepIs, true);
        var r = host.ActivateProfile(p);
        if (!r.Ok) return (false, r.Message + " " + string.Join("; ", r.Problems));
        _runProfile = p; _autoNext = DateTime.MinValue;
        return (true, "Aplicado.");
    }

    /// <summary>Interruptor y ajustes del digipeater EN VIVO (perfil ya guardado): no reinicia el motor ni cambia la autorizacion de TX.</summary>
    public (bool Ok, string Message) ApplyDigipeater(Profile saved)
    {
        var host = _host; var run = _runProfile; if (!_running || host == null || run == null) return (true, "El motor está detenido: se aplicará al iniciarlo.");
        var s = saved.Tx.Digipeater.Copy(); s.Enabled = s.Enabled && run.Tx.Enabled;          // con la transmisión apagada no existe en memoria
        var r = host.SetDigipeater(s);
        if (!r.Ok) return (false, r.Message + " " + string.Join("; ", r.Problems));
        run.Tx.Digipeater = s;
        return (true, "Aplicado.");
    }

    /// <summary>Estado operativo del digipeater del motor en marcha (null si no existe): ajustes vigentes, contadores desde el arranque y retransmisiones de la ultima hora.</summary>
    public (Core.Engine.DigipeaterOptions Options, Core.Engine.DigiStats Stats, int LastHour)? DigipeaterStatus
    { get { var h = _host; var d = h?.Digipeater; return _running && d != null ? (d.Options, d.Stats(), h!.Controller?.DigipeatsLastHour() ?? 0) : null; } }

    /// <summary>Opcion de PSK Reporter EN VIVO (perfil ya guardado): no reinicia el motor ni cambia la autorizacion de TX.</summary>
    public (bool Ok, string Message) ApplyPskReporter(Profile saved)
    {
        var host = _host; var run = _runProfile; if (!_running || host == null || run == null) return (true, "El motor está detenido: se aplicará al iniciarlo.");
        if (run.Id != saved.Id) return (true, "El motor opera otro perfil.");
        var s = saved.PskReporter;
        var r = host.SetPskReporter(s);
        run.PskReporter = s;
        return (r.Ok, r.Message);
    }

    /// <summary>Informes a PSK Reporter del motor en marcha (null si esta detenido).</summary>
    public Core.Reporting.PskStatus? PskStatus { get { var h = _host; return _running ? h?.Psk : null; } }

    /// <summary>Con la llave maestra encendida: comprueba los requisitos y habilita el controlador. Devuelve null si quedo habilitado, o la CAUSA.</summary>
    public string? EnableTxNow()
    {
        var host = _host; var p = _runProfile; var ctl = host?.Controller;
        if (!_running || host == null || ctl == null || p == null) return "El motor está detenido.";
        if (!p.Tx.Enabled) return "La transmisión está apagada en el perfil.";
        try
        {
            if (ctl.State == TxState.Blocked) { var rb = ctl.ResetBlock("el operador volvió a encender la transmisión"); if (!rb.Enabled) return rb.Message; }
            if (ctl.State is TxState.Enabled or TxState.Transmitting) return null;
            var why = TryEnable(ctl, p); _txCause = why; return why;
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Apaga la transmision YA (orden del operador): libera el PTT si hacia falta y evita que la habilitacion automatica la reactive.</summary>
    public void DisableTxNow() { try { _host?.Controller?.DisableTx("apagada desde Transmisión APRS"); } catch (Exception) { } }


    /// <summary>Habilitacion automatica de TX (opcion del operador). Intenta como maximo cada 30 s; respeta Blocked y la orden del operador.</summary>
    private void AutoEnableTick(TxController ctl)
    {
        var prof = _runProfile; if (prof == null) return;
        try
        {
            var st = ctl.State;
            if (st is TxState.Enabled or TxState.Transmitting or TxState.Blocked || ctl.OperatorDisabled) return;
            if (DateTime.UtcNow < _autoNext) return;
            _autoNext = DateTime.UtcNow.AddSeconds(30);
            if (!prof.Tx.Enabled || !prof.Tx.LicenseAcknowledged) return;
            var why = TryEnable(ctl, prof); _txCause = why;
            Say(why == null ? "info" : "warn", "TX automático: " + (why == null ? "habilitado (llave maestra encendida)" : "no se pudo habilitar: " + why));
        }
        catch (Exception e) { Say("warn", "TX automático: " + e.Message); }
    }

    /// <summary>Envia YA la posicion de la baliza por RF del perfil por la cola unica de TX (mismo formato y misma politica de silencio que la baliza automatica). Requiere TX habilitado.</summary>
    public (bool Ok, string Message) SendRfPosition()
    {
        var host = _host; var p = _runProfile; var eng = host?.TxEngine;
        if (!_running || host == null || p == null || eng == null) return (false, "El motor está detenido.");
        var st = host.Controller?.State;
        if (st != TxState.Enabled && st != TxState.Transmitting) return (false, "La transmisión está apagada: enciéndala en «Transmisión APRS».");
        var b = p.Station.Beacons.FirstOrDefault(x => x.SendTo == BeaconDestination.Rf) ?? p.Station.Beacons.FirstOrDefault(x => x.SendTo == BeaconDestination.Both);
        if (b == null) return (false, "El perfil no tiene baliza por RF: créela primero.");
        var now = DateTimeOffset.UtcNow;
        var built = BeaconFormat.Build(p, b, BeaconChannel.Rf, now, p.Station.Location.Mode == LocationMode.Gps ? host.PositionSource?.Current(now) : null);
        if (built.Text == null) return (false, "No se pudo construir la posición: " + built.Error);
        var r = eng.Submit(built.Text, TxKind.Manual, "posición manual");
        return r.Accepted ? (true, r.Queued ? "Posición en la cola única de TX; saldrá tras el silencio." : "Posición enviada al controlador.") : (false, "Rechazada: " + r.Message);
    }

    private static AprsStation.Core.Kiss.KissStatus? SafeKiss(EngineHost? h) { try { return h?.KissTnc?.Status(); } catch (Exception) { return null; } }

    private static AprsStation.Core.Position.PositionResult? SafePosition(EngineHost? h) { try { return h?.PositionSource?.Current(DateTimeOffset.UtcNow); } catch (Exception) { return null; } }

    public RxSnapshot Snapshot()
    {
        var host = _host; var tx = _tx; var det = _det; var obs = _obs; var f = _feeder; var rec = _rec; var ad = _adapter; var ast = ad?.Stats();
        HostStatus? hs = null; try { hs = host?.Status(); } catch (Exception) { }
        var qs = host?.TxEngine?.QueueStatus(); var tst = host?.Controller?.State; string txState = tst == null || tst == TxState.Disabled ? "Deshabilitado" : tst.Value.ToString();
        return new RxSnapshot
        {
            Running = _running, ProfileId = _profileId, Callsign = _callsign, EngineState = hs?.State.ToString() ?? (_running ? "Iniciando" : "Detenido"), TxState = txState, TxCause = txState is "Enabled" or "Transmitting" ? null : _txCause, TxReason = host?.Controller?.Status().Reason ?? "", ActivityPhase = qs?.Activity?.Phase.ToString() ?? _activity?.Snapshot().Phase.ToString() ?? "n/d", DcdSeen = _activity?.Snapshot().DcdSeen ?? false, DcdActiveSeconds = _activity?.Snapshot().ActiveSeconds ?? 0, QuietSeconds = _activity?.QuietSeconds ?? 0, TxQueued = qs?.Count ?? 0, TxWait = qs?.WaitText, TxHead = qs?.Head, TxActivityBasis = qs?.Activity?.BasisText, RfPackets = hs?.RfPackets ?? 0,
            AudioSource = _audioSource, AudioRunning = f?.Running ?? _dwRunning, AudioDetail = f != null ? f.Name : "", AudioStats = f?.LastStats, AudioHealth = f?.Health ?? "", KissMode = _kissMode, Kiss = _kissMode ? SafeKiss(host) : null,
            DwRunning = _dwRunning, DwPid = _dwPid, DwLaunches = _dwLaunches, DwLines = Interlocked.Read(ref _dwLines) + (ast?.Lines ?? 0), DwFrames = Interlocked.Read(ref _dwFrames) + (ast?.Frames ?? 0), DwInvalid = Interlocked.Read(ref _dwInvalid) + (ast?.Invalid ?? 0),
            Is = hs?.AprsIs, Gate = hs?.Gate, IsEnabled = _isEnabled, Store = rec?.Status(),
            DetectorState = det?.State.ToString() ?? "Unknown", DetectorReason = det?.Reason ?? "", ChannelState = tx?.Monitor.State.ToString() ?? "Unknown", ValidatedForLiveRf = tx?.Monitor.ValidatedForLiveRf ?? false,
            ObserverOffered = obs?.Offered ?? 0, ObserverDropped = obs?.Dropped ?? 0, Db = _running ? DbInfo(rec) : null, AudioOpens = tx?.Opens.AudioOutputOpens ?? 0, PttOpens = tx?.Opens.SerialPortOpens ?? 0, DbPath = _dbPath,
            Position = SafePosition(host), PositionSource = host?.PositionSource?.Name ?? "",
        };
    }

    private static IReadOnlyList<RestoredMessage> RestoreMessages(string db)
    {
        var l = new List<RestoredMessage>();
        foreach (var r in HistoryReader.Messages(db, 200) ?? new List<MessageRow>())
            if (r.Direction == "IN" && Guid.TryParse(r.Id, out var id)) l.Add(new RestoredMessage(id, r.Peer, r.Text, r.MsgNo, r.Transport == "RF" ? MessageTransport.Rf : MessageTransport.AprsIs, DateTimeOffset.FromUnixTimeMilliseconds(r.CreatedMs)));
        return l;
    }

    /// <summary>Si la memoria de balizas no tiene una baliza (archivo ausente o instalacion anterior sin ella), la ultima publicacion se recupera de los eventos de SQLite («baliza X (APRS-IS): Sent»).</summary>
    private static void SeedBeaconHistory(FileBeaconHistory h, Profile p, string db)
    {
        try
        {
            if (!File.Exists(db)) return;
            using var d = SqliteDb.Open(db, readOnly: true);
            foreach (var b in p.Station.Beacons.Where(x => x.Enabled && x.SendTo == BeaconDestination.AprsIs))
            {
                var key = FileBeaconHistory.KeyOf(p.Station.FullCallsign, b.Id, BeaconChannel.AprsIs); if (h.LastSent(key) != null) continue;
                var ms = d.ScalarLong("SELECT MAX(at_ms) FROM events WHERE kind='Beacon' AND detail LIKE ?", "baliza " + b.Id + " (AprsIs): Sent%");
                if (ms is long m && m > 0) h.Record(key, DateTimeOffset.FromUnixTimeMilliseconds(m));
            }
        }
        catch (Exception) { }
    }

    private StoreInfo? _dbInfo; private DateTime _dbAt;
    private StoreInfo? DbInfo(StoreRecorder? rec)
    {
        if (rec?.Store == null) return _dbInfo;
        if (DateTime.UtcNow - _dbAt < TimeSpan.FromSeconds(2)) return _dbInfo;
        try { _dbInfo = rec.Store.Info(); _dbAt = DateTime.UtcNow; } catch (Exception) { }
        return _dbInfo;
    }

    /// <summary>Totales de una base existente SIN abrirla para escribir (el motor parado): null si no existe o no es legible.</summary>
    public static (long Packets, long Receptions, long Stations, long Events)? PeekStore(string dbPath)
    {
        try
        {
            if (!File.Exists(dbPath)) return null;
            using var db = SqliteDb.Open(dbPath, readOnly: true);
            long F(string t) => db.ScalarLong("SELECT COUNT(*) FROM " + t) ?? 0;
            return (F("packets"), F("receptions"), F("stations"), F("events"));
        }
        catch (Exception) { return null; }
    }

    /// <summary>Solo recepcion: TX, digipetidor, IS→RF, APRS-IS (salvo si se pide), TNC y balizas (las de RF) se apagan EN MEMORIA (el GPS de solo lectura se conserva si el perfil lo usa) (el archivo del perfil no se toca).</summary>
    /// <param name="allowTx">Autorizacion explicita (<see cref="RxOptions.AllowTx"/>): conserva tx.enabled y las balizas por RF del perfil. El digipeater e IS→RF se conservan solo con esta autorizacion.</param>
    internal static List<string> ForceRxOnly(Profile p, bool keepAprsIs, bool allowTx = false)
    {
        var f = new List<string>();
        if (p.Tx.Enabled && !allowTx) { p.Tx.Enabled = false; f.Add("tx"); }
        bool txOn = allowTx && p.Tx.Enabled;                                  // llave maestra: con la transmision apagada, nada de RF (balizas, IS→RF, digipeater) llega a existir en memoria
        if (p.Tx.Digipeater.Enabled && !txOn) { p.Tx.Digipeater.Enabled = false; f.Add("digipeater"); }
        if (p.Tx.IgateToRf.Enabled && !txOn) { p.Tx.IgateToRf.Enabled = false; f.Add("igate→rf"); }          // con AllowTx (autorizacion explicita) el reenvio APRS-IS → RF del perfil se conserva; sigue gobernado por el controlador de TX (Deshabilitado de inicio)
        if (p.AprsIs.Enabled && !keepAprsIs) { p.AprsIs.Enabled = false; f.Add("aprs-is"); }
        // TNC KISS: es una fuente de SOLO RECEPCION (el enlace no tiene escritura): se conserva. Un TNC externo puede transmitir por su cuenta, pero APRS Station no le envia nada.
        // GPS: es de SOLO LECTURA (puerto serie abierto en exclusiva, sin escritura) y no transmite nada. Con ubicacion por GPS NO se apaga: el validador exige Gps.Enabled con ese modo (el perfil se rechazaba) y la fuente
        // de posicion se decide despues con este mismo perfil (apagarlo la dejaba en «GPS desactivado»). Sin ubicacion por GPS el ajuste no tiene efecto y si se apaga.
        if (p.Gps.Enabled && p.Station.Location.Mode != LocationMode.Gps) { p.Gps.Enabled = false; f.Add("gps"); }
        // Balizas: SOLO las dirigidas a APRS-IS (con APRS-IS activo y permitido); las de RF se apagan y las «ambas» pasan a solo APRS-IS. Nunca se transmite por RF.
        bool isOk = keepAprsIs && p.AprsIs.Enabled;
        foreach (var b in p.Station.Beacons.Where(b => b.Enabled))
        {
            if (txOn && b.SendTo != BeaconDestination.AprsIs) continue;          // con TX autorizado, las balizas por RF siguen configuradas (cada una pasa por el controlador; Deshabilitado las rechaza)
            if (isOk && b.SendTo == BeaconDestination.AprsIs) continue;
            if (isOk && b.SendTo == BeaconDestination.Both) { b.SendTo = BeaconDestination.AprsIs; f.Add("baliza " + b.Id + ": solo APRS-IS"); continue; }
            b.Enabled = false; f.Add("baliza " + b.Id + " (RF)");
        }
        return f;
    }

    public static string? FindDirewolfDir()
    {
        foreach (var c in new[] { Path.Combine(AppContext.BaseDirectory, "direwolf"), Path.Combine(AppContext.BaseDirectory, "..", "direwolf") })      // instalacion: Dire Wolf junto a la aplicacion
            if (File.Exists(Path.Combine(c, "direwolf.exe"))) return Path.GetFullPath(c);
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                var b = Path.Combine(d.FullName, "piloto", "bin");
                if (File.Exists(Path.Combine(b, "direwolf.exe"))) return b;
            }
        return null;
    }

    /// <summary>PCM crudo del WAV (16 bits, mono, a la tasa del perfil) mas silencio final para que Dire Wolf termine de decodificar.</summary>
    private static byte[] ReadPcm(string wavPath, int rate, int tailSeconds)
    {
        var b = File.ReadAllBytes(wavPath); int p = 12; bool fmt = false;
        if (b.Length < 12 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF") throw new InvalidDataException("no es un WAV");
        while (p + 8 <= b.Length)
        {
            var id = Encoding.ASCII.GetString(b, p, 4); int n = BitConverter.ToInt32(b, p + 4);
            if (id == "fmt ") { fmt = true; if (BitConverter.ToInt16(b, p + 8) != 1 || BitConverter.ToInt16(b, p + 10) != 1 || BitConverter.ToInt32(b, p + 12) != rate || BitConverter.ToInt16(b, p + 22) != 16) throw new InvalidDataException($"se esperaba PCM mono de 16 bits a {rate} Hz"); }
            if (id == "data") { if (!fmt) throw new InvalidDataException("WAV sin bloque fmt"); int len = Math.Min(n, b.Length - p - 8); var o = new byte[len + tailSeconds * rate * 2]; Buffer.BlockCopy(b, p + 8, o, 0, len); return o; }
            p += 8 + n + (n & 1);
        }
        throw new InvalidDataException("WAV sin bloque data");
    }
}

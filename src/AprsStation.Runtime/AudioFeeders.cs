using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AprsStation.Core.Model;

namespace AprsStation.Runtime;

/// <summary>Tiempos y limites de la supervision del puente ASIO (valores de uso real por defecto; las pruebas los acortan).</summary>
public sealed record BridgeSupervision
{
    /// <summary>Segundos sin NINGUNA señal de audio (datagramas entregados ni estadisticas del puente con callbacks) tras los que se declara «sin audio». El silencio de RF no cuenta: el puente sigue entregando datagramas (de silencio).</summary>
    public int StallSeconds { get; init; } = 20;
    /// <summary>Margen tras cada lanzamiento para que aparezca el primer audio (inicializar ASIO tarda).</summary>
    public int FirstAudioSeconds { get; init; } = 30;
    /// <summary>Espera antes del reintento n-esimo: Base·2^(n-1) segundos, con tope.</summary>
    public int BackoffBaseSeconds { get; init; } = 2;
    public int BackoffMaxSeconds { get; init; } = 60;
    /// <summary>Fallos CONSECUTIVOS (sin un periodo sano entre ellos) tras los que termina la fase rapida de reintentos. El motor NO se detiene: Audio pasa a «Fallo» y se hacen reintentos lentos.</summary>
    public int MaxConsecutiveFailures { get; init; } = 20;
    /// <summary>Fase lenta (tras agotar la rapida): un solo intento cada tantos segundos (10 min), hasta <see cref="SlowMaxAttempts"/> intentos; despues no hay mas intentos automaticos (el usuario reinicia el motor).</summary>
    public int SlowRetrySeconds { get; init; } = 600;
    public int SlowMaxAttempts { get; init; } = 6;
    /// <summary>Segundos entregando audio tras los que un lanzamiento se considera sano y el contador de fallos vuelve a cero.</summary>
    public int HealthySeconds { get; init; } = 60;
}

/// <summary>Origen de audio RX en vivo que alimenta a Dire Wolf por UDP loopback (el flujo existente). El motor no captura audio por si mismo: lo hace un proceso auxiliar que este objeto inicia,
/// supervisa y cierra. Implementaciones: el puente ASIO y <see cref="WinMmFeeder"/> (entradas de Windows, en el propio proceso).</summary>
internal interface IAudioFeeder : IDisposable
{
    string Name { get; }
    /// <summary>Comprobaciones previas SIN abrir ningun dispositivo. Devuelve el motivo del rechazo o null.</summary>
    string? Preflight();
    void Start();
    /// <summary>Supervision periodica. Devuelve false si hay un fallo irrecuperable (el motor debe detenerse); el motivo queda en <see cref="Problem"/>.</summary>
    bool Poll();
    string? Problem { get; }
    /// <summary>Mensajes legibles para la consola o la interfaz: (nivel «info»/«warn»/«error», texto).</summary>
    Action<string, string>? Log { get; set; }
    bool Running { get; }
    /// <summary>Estado comprensible de la entrada para la interfaz («Capturando», «Recuperando…», etc.); vacio si no aplica.</summary>
    string Health { get; }
    /// <summary>Contador de datagramas de audio que de verdad llegan al motor (la copia de observacion); null si no hay. Sirve para distinguir «puente vivo pero sin audio» de «canal en silencio».</summary>
    Func<long>? AudioProgress { get; set; }
    /// <summary>Ultima linea de estadisticas del puente (cada 5 s) o null.</summary>
    string? LastStats { get; }
    /// <summary>Parada ordenada: libera el dispositivo antes de que el motor cierre Dire Wolf.</summary>
    void Stop();
    string Summary();
}

internal static class AudioFeeders
{
    /// <summary>null = la entrada no necesita proceso auxiliar (stdin / udp: alimenta otro). Lanza InvalidOperationException si la API no puede usarse como RX en vivo todavia.</summary>
    public static IAudioFeeder? For(Profile p, int udpPort, string workDir, string? bridgeExe, int observerPort = 0, string? replayWav = null, int replayStart = 0, BridgeSupervision? supervision = null)
    {
        switch (p.Audio.Input.Api)
        {
            case AudioApi.Asio: return new AsioBridgeFeeder(p, udpPort, workDir, bridgeExe, observerPort, replayWav, replayStart, supervision);
            case AudioApi.WinMM: case AudioApi.Wasapi: return null;          // las entradas de Windows usan WinMmFeeder, que el motor crea con el plan de WindowsRxInput
            default: return null;
        }
    }
}

/// <summary>Usa el puente ASIO PROPIO del proyecto (AprsStation.Bridge, derivado de asio8-bridge: un canal ASIO → UDP s16le mono), copiado junto al host (carpeta «bridge»); no hay otro capturador ni rutas a produccion: el host genera su bridge.json desde el perfil (driver, canal, frecuencia, bufer),
/// lo lanza bajo ConPTY, vigila su salida y lo detiene con Ctrl+C (el puente libera ASIO en su propio cierre). NUNCA usa «--stop»: ese evento es comun a toda la sesion de Windows y pararia tambien al puente del iGate.</summary>
internal sealed class AsioBridgeFeeder : IAudioFeeder
{
    internal const string StopEventName = "Local\\AprsStation10BridgeStop";    // evento de parada PROPIO de 1.0 (el del puente de produccion es otro)
    internal const string StandInStopEventName = "Local\\AprsStationStandInStop";   // el sustituto de pruebas NUNCA usa el evento del puente real (compartido con el iGate)
    internal const string RunMutexName = "Local\\AprsStationAsio8BridgeRun";   // el mismo que usa el puente: si existe, otro puente (p. ej. el de produccion) tiene el driver
    public string Name => "puente ASIO";
    public string? Problem { get; private set; }
    public Action<string, string>? Log { get; set; }
    public bool Running { get { var p = _proc; return p != null && !p.HasExited; } }
    public string? LastStats => _lastStats;
    private volatile string? _lastStats;
    private void Say(string level, string text) { try { Log?.Invoke(level, text); } catch (Exception) { } }

    private readonly string _driver, _exe, _work, _cfgPath; private readonly int _channel, _rate, _buffer, _port, _obsPort, _replayStart; private readonly string? _replay; private readonly string? _planError;
    private ConPtyProcess? _proc; private Thread? _reader; private DateTime _t0, _nextStart = DateTime.MinValue; private int _launches; private bool _stopping;
    private volatile string _stopReason = ""; private volatile string _summary = ""; private volatile string _wrongTarget = ""; private int _lastExit = -1;

    // ---- supervision: estado, causa, intentos y esperas (todo lo toca el hilo del motor que llama a Poll/Stop; Health lo lee la interfaz)
    private enum St { Starting, Capturing, Recovering, Failed }
    private volatile St _st = St.Starting;
    private int _fails, _recoveries; private string _lastCause = ""; private DateTime _launchAt = DateTime.UtcNow, _healthyFrom = DateTime.MaxValue, _lastSignalAt = DateTime.UtcNow; private bool _gotAudio, _episode;
    private long _lastProg = -1; private long _statsAtTicks; private volatile string _abortLine = "";
    private bool _everCaptured, _fatal; private int _slowScheduled;
    public Func<long>? AudioProgress { get; set; }
    private readonly BridgeSupervision _sup;

    /// <summary>Estado de la entrada para el usuario: «Capturando», «Recuperando el puente: intento 2 de 19 (en 4 s) · causa», «Fallo: …».</summary>
    public string Health
    {
        get
        {
            int max = Math.Max(1, _sup.MaxConsecutiveFailures - 1);
            switch (_st)
            {
                case St.Capturing: return "Capturando" + (_recoveries > 0 ? $" (recuperado {_recoveries} {(_recoveries == 1 ? "vez" : "veces")})" : "");
                case St.Failed:
                    {
                        if (_fatal) return "Fallo: " + (Problem ?? _lastCause);
                        string next = _nextStart == DateTime.MaxValue ? "sin mas intentos automaticos: reinicie el motor cuando el mezclador este disponible" : $"nuevo intento automatico en {Math.Max(1, (int)Math.Ceiling((_nextStart - DateTime.UtcNow).TotalMinutes))} min";
                        return $"Fallo: {_lastCause}. El motor sigue en marcha; {next}";
                    }
                case St.Recovering:
                    {
                        var wait = _proc == null ? Math.Max(0, (int)Math.Ceiling((_nextStart - DateTime.UtcNow).TotalSeconds)) : -1;
                        return $"Recuperando el puente: intento {_fails} de {max}" + (wait > 0 ? $" (en {wait} s)" : " (iniciando)") + " · " + _lastCause;
                    }
                default: return "Iniciando el puente ASIO…";
            }
        }
    }

    public AsioBridgeFeeder(Profile p, int udpPort, string workDir, string? bridgeExe, int observerPort = 0, string? replayWav = null, int replayStart = 0, BridgeSupervision? supervision = null)
    {
        _sup = supervision ?? new BridgeSupervision();
        _replay = replayWav; _replayStart = replayStart;
        var i = p.Audio.Input; _port = udpPort; _obsPort = observerPort; _work = workDir; _cfgPath = Path.Combine(workDir, "bridge.json");
        _driver = !string.IsNullOrWhiteSpace(i.DeviceName) ? i.DeviceName : i.DeviceId ?? "";
        _exe = bridgeExe ?? DefaultExe() ?? "";
        _rate = i.SampleRate; _channel = i.Channels.Count == 1 ? i.Channels[0] : -1;
        int buf = i.BufferSize;
        if (buf <= 0) buf = (p.Audio.AsioDrivers ?? new()).FirstOrDefault(s => s.BufferSize > 0 && (string.Equals(s.DriverId, i.DeviceId, StringComparison.OrdinalIgnoreCase) || string.Equals(s.DriverName, _driver, StringComparison.OrdinalIgnoreCase)))?.BufferSize ?? 0;
        _buffer = buf;
        _planError = _driver.Length == 0 ? "audio.input: falta el driver ASIO."
            : _channel < 0 ? "audio.input.channels: el RX ASIO usa exactamente un canal."
            : _buffer <= 0 ? "audio.input.bufferSize = 0 y sin deteccion guardada del driver: indique el bufer (el puente exige el valor exacto)."
            : null;
    }

    /// <summary>El puente de 1.0 se copia junto al host al compilar (bridge/AprsStation.Bridge.dll). Se puede sustituir con --bridge-exe (p. ej. el sustituto de pruebas).</summary>
    internal static string? DefaultExe()
    {
        var b = AppContext.BaseDirectory;
        foreach (var root in new[] { b, Path.GetFullPath(Path.Combine(b, "..")) })                    // la aplicacion o, para la consola de diagnostico, su carpeta hermana
        {
            var dir = Path.Combine(root, "bridge"); var exe = Path.Combine(dir, "AprsStation.Bridge.exe"); var dll = Path.Combine(dir, "AprsStation.Bridge.dll");
            bool portable = Directory.Exists(Path.Combine(root, "runtime"));                          // instalacion con .NET propio: el ejecutable del puente encuentra su runtime solo
            if (portable && File.Exists(exe)) return exe;
            if (root == b && File.Exists(dll)) return dll;                                           // desarrollo: se ejecuta con el mismo «dotnet» que el host
        }
        return null;
    }

    /// <summary>Para ejecutar un .dll con el mismo «dotnet» con el que corre el host (el SDK aislado de 1.0 es el unico con el runtime .NET 10).</summary>
    private static string DotnetHost() { var pp = Environment.ProcessPath ?? ""; return Path.GetFileNameWithoutExtension(pp).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? pp : "dotnet.exe"; }

    private bool NoAsio => IsStandIn || _replay != null;   // ni el sustituto ni la reproduccion offline abren ASIO
    private bool IsStandIn => Path.GetExtension(_exe).Equals(".py", StringComparison.OrdinalIgnoreCase);   // sustituto de pruebas: no toca ningun driver

    public string? Preflight()
    {
        if (_planError != null) return _planError;
        if (_exe.Length == 0 || !File.Exists(_exe)) return "No se encuentra el puente ASIO de 1.0 (bridge\\AprsStation.Bridge.dll junto al host): compile el host o use --bridge-exe.";
        if (Path.GetFileName(_exe).Equals("asio8-bridge.exe", StringComparison.OrdinalIgnoreCase)) return "El puente de produccion (asio8-bridge) no se usa desde 1.0: use el puente propio.";
        if (!NoAsio && OtherBridgeRunning()) return "Ya hay un puente ASIO en ejecucion (p. ej. el del iGate): no se abre el mismo driver dos veces. Detenga ese programa de forma ordenada o use otra interfaz.";
        try { using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, _port)); } catch (SocketException) { return $"El puerto UDP {_port} ya esta en uso (¿Dire Wolf del iGate?): use --udp-port con otro."; }
        return null;
    }

    private static bool OtherBridgeRunning()
    {
        try { if (Mutex.TryOpenExisting(RunMutexName, out var m)) { m.Dispose(); return true; } } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return true; }
        foreach (var pr in Process.GetProcessesByName("asio8-bridge")) { pr.Dispose(); return true; }
        return false;
    }

    /// <summary>bridge.json generado desde el perfil; el tope de ejecucion es el maximo admitido por el puente y el host lo relanza al cumplirse.</summary>
    internal string BuildConfigJson() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["driverName"] = _driver, ["inputChannelIndex"] = _channel, ["expectedSampleRate"] = _rate, ["expectedBufferSize"] = _buffer,
        ["udpHost"] = "127.0.0.1", ["udpPort"] = _port, ["maxSeconds"] = 86400, ["statsIntervalSeconds"] = 5, ["queueLimit"] = 200, ["callbackTolerance"] = 0.10, ["dropLimit"] = 0.01,
        ["logDir"] = Path.Combine(_work, "bridge-logs"), ["wavPath"] = null, ["replayWav"] = _replay, ["replayStartSeconds"] = _replayStart, ["observerPort"] = _obsPort,   // copia de observacion continua (opcional): el puente la envia DESPUES de Dire Wolf, sin tope de tiempo

    }, new JsonSerializerOptions { WriteIndented = true });

    public void Start()
    {
        Launch();
    }

    private void Launch()
    {
        // CADA lanzamiento regenera bridge.json desde el perfil en uso: un puente nunca arranca con un archivo ausente o de una sesion anterior (otro perfil, otro puerto de observacion)
        Directory.CreateDirectory(Path.Combine(_work, "bridge-logs"));
        File.WriteAllText(_cfgPath, BuildConfigJson(), new UTF8Encoding(false));
        _wrongTarget = "";
        var l = IsStandIn ? $"python.exe -I \"{_exe}\"" : _exe.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? $"\"{DotnetHost()}\" \"{_exe}\"" : $"\"{_exe}\"";     // .py: sustituto de pruebas con el mismo contrato de linea de comandos
        var cmd = $"{l} --run --config \"{_cfgPath}\" --log-dir \"{Path.Combine(_work, "bridge-logs")}\"";
        _stopReason = ""; _abortLine = ""; _t0 = DateTime.UtcNow; _launches++;
        _launchAt = _t0; _lastSignalAt = _t0; _gotAudio = false; _healthyFrom = DateTime.MaxValue; _statsAtTicks = 0; try { _lastProg = AudioProgress?.Invoke() ?? -1; } catch (Exception) { _lastProg = -1; }
        // En aislamiento de pruebas solo se admite el sustituto del repositorio (WAV → UDP local, sin dispositivos); el puente real sigue bloqueado
        _proc = ConPtyProcess.Start(cmd, _work, receiveOnlyVerified: AprsStation.Core.Safety.Isolation.Active && Path.GetFileName(_exe).Equals("bridge_standin.py", StringComparison.OrdinalIgnoreCase));
        var rd = new VtLineReader(_proc.Output); var log = new StreamWriter(Path.Combine(_work, "bridge-console.log"), true, new UTF8Encoding(false)) { AutoFlush = true };
        _reader = new Thread(() => Pump(rd, log)) { IsBackground = true, Name = "bridge-reader" }; _reader.Start();
        Say("info", $"Puente ASIO lanzado (pid {_proc.ProcessId}, intento {_launches}): driver '{_driver}', canal {_channel}, {_rate} Hz, bufer {_buffer} -> udp://127.0.0.1:{_port}");
    }

    private void Pump(VtLineReader rd, StreamWriter log)
    {
        try
        {
            string? s;
            while ((s = rd.ReadLine()) != null)
            {
                log.WriteLine(s);
                var dst = System.Text.RegularExpressions.Regex.Match(s, @"destino udp://(\S+?):(\d+)");
                if (dst.Success && (dst.Groups[1].Value != "127.0.0.1" || dst.Groups[2].Value != _port.ToString()))
                    _wrongTarget = $"el puente envia a udp://{dst.Groups[1].Value}:{dst.Groups[2].Value} y Dire Wolf escucha en el puerto {_port}";
                if (s.Contains("callbacks("))
                {
                    _lastStats = s;
                    var m = System.Text.RegularExpressions.Regex.Match(s, @"callbacks\(\d+s\)=(\d+)");
                    if (m.Success && long.TryParse(m.Groups[1].Value, out var cb) && cb > 0) Interlocked.Exchange(ref _statsAtTicks, DateTime.UtcNow.Ticks);          // el puente cuenta callbacks de audio: señal de vida
                }
                if (s.Contains("ABORTA")) _abortLine = s;
                if (s.Contains("DETENIENDO:")) _stopReason = s;
                if (s.Contains("RESUMEN:")) _summary = s[(s.IndexOf("RESUMEN:", StringComparison.Ordinal) + 9)..];
                if (s.Contains("ABORTA") || s.Contains("EXCEPCION") || s.Contains("ERROR") || s.Contains("AVISO") || s.Contains("EVENTO") || s.Contains("CAPTURA INICIADA") || s.Contains("Driver:")) Say("info", "[puente] " + s);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally { log.Dispose(); }
    }

    /// <summary>Supervision periodica (la llama el hilo del motor cada ~200 ms). Devuelve false SOLO ante un fallo irrecuperable (configuracion que no sirve, otro puente con el driver, limite de fallos seguidos).
    /// Cubre: (1) el proceso termino; (2) el proceso sigue vivo pero no entrega audio; (3) el driver/mezclador no esta (fallos de inicio); con espera progresiva y limite, sin duplicar procesos.</summary>
    public bool Poll()
    {
        if (_stopping) return true;
        var now = DateTime.UtcNow;
        if (_fatal) return false;
        if (_proc == null)
        {
            if (now < _nextStart) return true;                                                                       // esperando entre intentos (el estado dice «Recuperando… en N s» o «Fallo… nuevo intento en N min»)
            if (_exe.Length == 0 || !File.Exists(_exe)) { return Fatal("no se encuentra el puente ASIO de 1.0"); }
            if (!NoAsio && OtherBridgeRunning()) return Failure("otro puente ASIO tiene ahora el driver (p. ej. el del iGate): no se disputa", now);   // en el relanzamiento NO se repite la prueba del puerto UDP: lo tiene Dire Wolf
            if (_st == St.Failed) { _st = St.Recovering; Say("info", "Puente ASIO: nuevo intento automatico tras el fallo."); }
            try { Launch(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failure("no se pudo escribir bridge.json: " + e.Message, now); }
            return true;
        }
        if (_proc.HasExited) return OnExit(now);
        if (_wrongTarget.Length > 0)                                                                                // nunca se declara «Capturando» con el audio yendo a otra parte
        {
            string wrong = _wrongTarget; Say("error", "Puente ASIO: configuracion incompatible: " + wrong + "; se detiene.");
            if (!Terminate()) return Fatal($"no se pudo terminar el puente mal configurado (pid {_hungPid})");
            return Failure(wrong, now);
        }

        // vivo: ¿entrega audio? Senales: datagramas que de verdad llegan al motor (aunque sean de silencio) y callbacks > 0 en las estadisticas del puente.
        try { var pr = AudioProgress?.Invoke(); if (pr is long cur && cur != _lastProg) { _lastProg = cur; Signal(now); } } catch (Exception) { }
        long st = Interlocked.Read(ref _statsAtTicks); if (st != 0 && st > _lastSignalAt.Ticks) Signal(new DateTime(st, DateTimeKind.Utc));
        if (_gotAudio && _st != St.Capturing) { _st = St.Capturing; _healthyFrom = now; _everCaptured = true; if (_episode) { _recoveries++; Say("info", $"Puente ASIO recuperado tras {_fails} {(_fails == 1 ? "intento" : "intentos")}: capturando de nuevo."); _episode = false; } }
        if (_st == St.Capturing && _fails > 0 && (now - _healthyFrom).TotalSeconds >= _sup.HealthySeconds) { _fails = 0; _slowScheduled = 0; }      // un periodo sano seguido borra la cuenta de fallos consecutivos
        double idle = (now - (_gotAudio ? _lastSignalAt : _launchAt)).TotalSeconds, limit = _gotAudio ? _sup.StallSeconds : _sup.FirstAudioSeconds;
        if (idle > limit)
        {
            string why = _gotAudio ? $"sin audio durante {(int)idle} s (el proceso sigue vivo)" : $"sin audio tras {(int)idle} s desde el lanzamiento (el proceso sigue vivo)";
            Say("warn", $"Puente ASIO: {why}; se detiene para reiniciarlo.");
            if (!Terminate()) return Fatal($"no se pudo terminar el puente bloqueado (pid {_hungPid}); no se lanza otro para no duplicarlo");
            return Failure(why, now);
        }
        return true;
    }

    private int _hungPid;
    private void Signal(DateTime t) { _lastSignalAt = t; _gotAudio = true; }

    private bool Fatal(string why) { Problem = why; _lastCause = why; _fatal = true; _st = St.Failed; return false; }

    /// <summary>El proceso ya termino: decide si es recuperable (codigo de interrupcion/driver ausente/tope de tiempo) o no (configuracion o puente ajeno).</summary>
    private bool OnExit(DateTime now)
    {
        _lastExit = _proc!.ExitCode; Close();
        string reason = _stopReason.Length > 0 ? ": " + _stopReason.Trim() : _abortLine.Length > 0 ? ": " + _abortLine.Trim() : "";
        if (_lastExit == 0)
        {
            if (!_stopReason.Contains("tiempo cumplido")) return Fatal("el puente fue detenido desde fuera (--stop de otro programa): no se reinicia para no quitarle el driver");
            _nextStart = now; _st = St.Starting; Say("info", "El puente ASIO alcanzo su tope de ejecucion; se relanza."); return true;                  // tope de 24 h: relanzamiento normal, no es un fallo
        }
        // Al ARRANCAR, una configuracion que no sirve o un puente ajeno detienen el motor con la explicacion (el usuario esta delante). Con el motor ya capturando antes, el motor sigue y se reintenta despacio:
        // el mezclador puede volver con otros ajustes o el otro programa cerrarse.
        if (_lastExit == 6) { const string m6 = "otro puente ASIO ya tiene el driver (codigo 6)"; return _everCaptured ? Failure(m6, now) : Fatal(m6); }
        if (_lastExit == 2) { const string m2 = "el puente rechazo la configuracion (codigo 2; ver bridge-console.log)"; return _everCaptured ? Failure(m2, now) : Fatal(m2); }
        if (_lastExit == 3 && !_abortLine.Contains("Init fallo"))
        {
            string m3 = "la configuracion no coincide con el driver ASIO (" + _abortLine.Trim() + "); reintentar no lo arregla: corrija el perfil en Configuración › Radio y audio";
            return _everCaptured ? Failure(m3, now) : Fatal(m3);
        }
        string cause = _lastExit == 3 ? "el driver ASIO no se pudo inicializar (¿mezclador apagado o desconectado?, codigo 3)" : $"el puente termino (codigo {_lastExit}{reason})";
        return Failure(cause, now);
    }

    /// <summary>Registra un fallo recuperable: cuenta, espera progresiva (Base·2^(n-1) con tope) y limite de fallos seguidos. Deja causa, intento y espera en el registro.</summary>
    private bool Failure(string cause, DateTime now)
    {
        _fails++; _lastCause = cause; _episode = true; _healthyFrom = DateTime.MaxValue;
        if (_fails >= _sup.MaxConsecutiveFailures)
        {
            // fase rapida agotada: el motor SIGUE en marcha (APRS-IS, mensajes, Dire Wolf) con Audio en «Fallo»; un solo intento lento cada SlowRetrySeconds y, tras SlowMaxAttempts, ninguno mas
            _st = St.Failed;
            if (_slowScheduled >= _sup.SlowMaxAttempts)
            {
                _nextStart = DateTime.MaxValue;
                Say("error", $"Puente ASIO: no se recupera tras {_fails} fallos seguidos y {_slowScheduled} intentos lentos (ultimo: {cause}). El motor sigue en marcha sin audio; sin mas intentos automaticos: reinicie el motor.");
            }
            else
            {
                _slowScheduled++; _nextStart = now.AddSeconds(_sup.SlowRetrySeconds);
                Say("error", $"Puente ASIO: no se recupera tras {_fails} fallos seguidos (ultimo: {cause}). El motor sigue en marcha sin audio; intento lento {_slowScheduled} de {_sup.SlowMaxAttempts} en {_sup.SlowRetrySeconds / 60.0:0.#} min.");
            }
            return true;
        }
        int delay = (int)Math.Min(_sup.BackoffMaxSeconds, (double)_sup.BackoffBaseSeconds * Math.Pow(2, Math.Min(_fails - 1, 20)));
        _nextStart = now.AddSeconds(delay); _st = St.Recovering;
        Say("warn", $"Puente ASIO: {cause}. Recuperando: intento {_fails} de {_sup.MaxConsecutiveFailures - 1} en {delay} s.");
        return true;
    }

    /// <summary>Termina un puente vivo que no responde: parada ordenada (evento), Ctrl+C y, si nada funciona, su proceso. true solo si ya NO esta vivo (nunca se lanza un segundo puente con el primero vivo).</summary>
    private bool Terminate()
    {
        var p = _proc; if (p == null) return true; _hungPid = p.ProcessId;
        try { if (!p.HasExited && EventWaitHandle.TryOpenExisting(IsStandIn ? StandInStopEventName : StopEventName, out var ev)) using (ev) ev.Set(); } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        if (!p.WaitForExit(3000)) { p.SendCtrlC(); if (!p.WaitForExit(2000)) { Say("warn", $"Puente ASIO (pid {_hungPid}) no responde a la parada ordenada; se termina su proceso."); p.Kill(); p.WaitForExit(3000); } }
        bool dead = p.HasExited; if (dead) { _lastExit = p.ExitCode; Close(); }
        return dead;
    }

    public void Stop()
    {
        _stopping = true;
        if (_proc == null) return;
        // Parada ordenada del puente: su evento de parada (el de «--stop»; es seguro porque el control previo garantiza que el unico puente de la sesion es este) y, si no responde, Ctrl+C.
        try { if (!_proc.HasExited && EventWaitHandle.TryOpenExisting(IsStandIn ? StandInStopEventName : StopEventName, out var ev)) using (ev) ev.Set(); } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        if (!_proc.WaitForExit(10000)) { _proc.SendCtrlC(); if (!_proc.WaitForExit(5000)) { Say("warn", "AVISO: el puente no se detuvo de forma ordenada en 15 s; se termino su proceso (ASIO puede no haberse liberado)."); _proc.Kill(); _proc.WaitForExit(3000); } }
        _lastExit = _proc.ExitCode; Close();
        Say("info", $"Puente ASIO detenido (codigo {_lastExit}){(_stopReason.Length > 0 ? ": " + _stopReason.Trim() : "")}.");
    }

    private void Close() { var p = _proc; _proc = null; p?.Dispose(); _reader?.Join(3000); _reader = null; }

    public string Summary() => $"{Name}: lanzamientos={_launches} ultimo codigo={_lastExit} {(_summary.Length > 0 ? _summary.Trim() : "(sin resumen)")}";
    public void Dispose() { try { Stop(); } catch (Exception) { } }
}

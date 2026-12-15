using System.Diagnostics;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

public enum BenchOp { Generate, AudioTest, PttRest, PttTest, Transmit }

/// <summary>Estado de la linea PTT segun la ultima operacion del banco (lectura del CONTROLADOR de Windows, nunca una medicion electrica).</summary>
public enum BenchPttState { Unknown, Idle, Active, ReleaseUnconfirmed }

public sealed record BenchEntry(DateTimeOffset At, BenchOp Op, bool Ok, string Text);

public sealed record BenchResult(bool Ok, string Message);

/// <summary>Desenlace de la ultima prueba de PTT, con la combinacion probada (metodo + puerto + polaridad). «Completed» solo significa que la operacion serie termino bien (activo, mantenido y liberado
/// segun el controlador de Windows): NO que el transmisor emitiera.</summary>
public enum PttOutcomeKind { Completed, Cancelled, NotActivated, Interrupted, ReleaseUnconfirmed }
public sealed record PttOutcome(PttOutcomeKind Kind, PttMethod Method, string Port, bool Invert, DateTimeOffset At, string Message, double HeldSeconds);

/// <summary>Trama de prueba ya validada y modulada. Se obtiene SIN abrir ningun dispositivo.</summary>
public sealed record BenchFrame(string Text, ValidatedFrame Frame, AfskAudio Audio, int LevelPercent, double PeakPercent, int LeadMs, int TailMs)
{
    public double KeyedSeconds => LeadMs / 1000.0 + Audio.DurationSeconds + TailMs / 1000.0;
}

/// <summary>Registro de las operaciones del banco y sus resultados (en memoria, acotado; opcionalmente tambien en un archivo de texto).</summary>
public sealed class TxBenchLog
{
    private const int Max = 300;
    private readonly object _lk = new(); private readonly List<BenchEntry> _e = new(); private readonly Func<string?>? _file; private readonly Func<DateTimeOffset> _now;
    public event Action? Changed;

    public TxBenchLog(Func<string?>? filePath = null, Func<DateTimeOffset>? now = null) { _file = filePath; _now = now ?? (() => DateTimeOffset.Now); }

    public IReadOnlyList<BenchEntry> Entries { get { lock (_lk) return _e.ToList(); } }

    public void Add(BenchOp op, bool ok, string text)
    {
        var en = new BenchEntry(_now(), op, ok, text);
        lock (_lk) { _e.Add(en); if (_e.Count > Max) _e.RemoveRange(0, _e.Count - Max); }
        try
        {
            var path = _file?.Invoke();
            if (!string.IsNullOrEmpty(path)) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.AppendAllText(path, $"{en.At:yyyy-MM-dd HH:mm:ss} [{(ok ? "ok" : "error")}] {op}: {text}{Environment.NewLine}"); }
        }
        catch (Exception) { /* el registro en disco es accesorio: nunca debe afectar a la operacion */ }
        try { Changed?.Invoke(); } catch (Exception) { }
    }
}

/// <summary>BANCO DE PRUEBAS de transmision: cuatro operaciones SEPARADAS, ninguna de las cuales es una transmision por radio.
/// <list type="number">
/// <item><see cref="Generate"/>: trama TNC2 → validacion → audio AFSK. No abre ningun dispositivo ni puerto.</item>
/// <item><see cref="PlayAudio"/>: reproduce ese audio en la salida elegida SIN accionar el PTT (se rechaza con PTT por VOX: el audio bastaria para transmitir).</item>
/// <item><see cref="PttRest"/> / <see cref="PttPulse"/>: comprueba el reposo de RTS/DTR y acciona el PTT un tiempo acotado SIN audio. Siempre suelta la linea (cancelacion, error o fin).</item>
/// <item><see cref="Transmit"/>: BLOQUEADA. No hay camino aqui hacia la radio: la transmision real solo existe a traves de <see cref="TxController"/> / <see cref="TxEngine"/>.</item>
/// </list>
/// No es otro motor de TX: reutiliza el modulador, <see cref="WinMmAudioSink"/> y la fabrica de puertos del transporte real, y no tiene hilos propios
/// (las operaciones largas bloquean al llamador, que las lanza en su propio hilo y puede llamar a <see cref="Cancel"/>). Una sola operacion a la vez.</summary>
public sealed class TxBench
{
    public const double MaxPttTestSeconds = 5, MinPttTestSeconds = 0.2, MaxAudioTestSeconds = 10;
    public const string TestFrameInfo = ">Prueba de TX APRS Station";

    /// <summary>Condicion EXACTA que impide la transmision real (ver docs/ARQUITECTURA.md, Transmision).</summary>
    public const string TransmitBlockedReason =
        "Transmisión por radio BLOQUEADA. El monitor de canal real no está validado con RF en vivo (ValidatedForLiveRf = false) y no existe confirmación de canal libre " +
        "(falta una señal de portadora COS/COR del receptor); sin ella el monitor nunca devuelve «Libre». TxController y AppTxTransport rechazan preparar TX real hasta entonces.";

    private readonly IAfskModulator _mod; private readonly ISerialControlPortFactory _serial; private readonly IWaveOutFactory _wave; private readonly Func<AudioInventory> _inv;
    private readonly Func<TxController?> _ctl; private readonly Action<int> _sleep; private readonly int _settleMs;
    private readonly object _lk = new(); private CancellationTokenSource? _cts; private BenchPttState _ptt = BenchPttState.Unknown; private string _pttText = "sin comprobar";
    public TxBenchLog Log { get; }
    /// <summary>Desenlace de la ultima prueba de PTT (null si no hubo ninguna).</summary>
    public PttOutcome? LastPtt { get { lock (_lk) return _lastPtt; } }
    private PttOutcome? _lastPtt;
    public event Action? Changed;
    /// <summary>Cambio del vumetro TX (se emite como mucho cada ~40 ms durante la reproduccion, desde el hilo de la prueba).</summary>
    public event Action? MeterChanged;
    private DateTime _lastMeterEvt = DateTime.MinValue;
    /// <summary>Fuente UNICA del nivel de audio TX, compartida con el motor: el mismo sumidero WinMM la escribe en la transmision real y en las pruebas.</summary>
    public TxLevelMonitor Monitor { get; }

    public AudioMeterSnapshot AudioMeter => Monitor.Snapshot();

    private void SetAudio(TxAudioState st, string text, PcmLevel? live, PcmLevel? delivered, bool force = true)
    {
        if (st != TxAudioState.Playing) Monitor.Set(st, text, delivered);          // «Reproduciendo» (con el nivel en vivo) lo registra el propio sumidero al empezar a sonar
        var now = DateTime.UtcNow; if (!force && (now - _lastMeterEvt).TotalMilliseconds < 40) return; _lastMeterEvt = now;
        try { MeterChanged?.Invoke(); } catch (Exception) { }
    }

    public TxBench(IAfskModulator modulator, ISerialControlPortFactory serial, IWaveOutFactory wave, Func<AudioInventory> inventory, TxBenchLog log,
                   Func<TxController?>? controller = null, Action<int>? sleep = null, int settleMs = 100, TxLevelMonitor? levelMonitor = null)
    { Monitor = levelMonitor ?? new TxLevelMonitor(); _mod = modulator; _serial = serial; _wave = wave; _inv = inventory; Log = log; _ctl = controller ?? (() => null); _sleep = sleep ?? (ms => Thread.Sleep(ms)); _settleMs = settleMs; }

    public bool Busy { get { lock (_lk) return _cts != null; } }
    public BenchPttState PttState { get { lock (_lk) return _ptt; } }
    public string PttText { get { lock (_lk) return _pttText; } }
    public bool RealDevices => !_serial.IsSimulated || !_wave.IsSimulated;

    /// <summary>Orden de cancelar la operacion en curso (audio o PTT). Idempotente; el PTT se suelta y el audio se corta antes de volver.</summary>
    public void Cancel() { CancellationTokenSource? c; lock (_lk) c = _cts; try { c?.Cancel(); } catch (ObjectDisposedException) { } }

    private void SetPtt(BenchPttState s, string text) { lock (_lk) { _ptt = s; _pttText = text; } try { Changed?.Invoke(); } catch (Exception) { } }

    private CancellationTokenSource? Begin(BenchOp op, out string? refused, bool needsPttFree)
    {
        refused = null;
        var st = _ctl()?.State ?? TxState.Disabled;
        if (st == TxState.Transmitting) { refused = "Hay una transmisión en curso del controlador: no se hacen pruebas."; }
        else if (needsPttFree && st is TxState.Ready or TxState.Enabled) { refused = $"TX está {st}: el controlador tiene el puerto del PTT; desactive TX antes de probar el PTT."; }
        if (refused != null) { Log.Add(op, false, refused); return null; }
        lock (_lk)
        {
            if (_cts != null) { refused = "Hay otra prueba en curso."; }
            else _cts = new CancellationTokenSource();
        }
        if (refused != null) { Log.Add(op, false, refused); return null; }
        try { Changed?.Invoke(); } catch (Exception) { }
        return _cts;
    }

    private void End() { CancellationTokenSource? c; lock (_lk) { c = _cts; _cts = null; } c?.Dispose(); try { Changed?.Invoke(); } catch (Exception) { } }

    // ------------------------------------------------------------------ 1. generar trama y audio (sin dispositivos)
    public (BenchFrame? Frame, BenchResult Result) Generate(Profile p, string? info = null)
    {
        try
        {
            string text = $"{p.Station.FullCallsign}>APZAS1:{(string.IsNullOrWhiteSpace(info) ? TestFrameInfo : info)}";
            var (frame, issues) = TncFrameValidator.Validate(text, p.Station.FullCallsign);
            if (frame == null) return Fail(BenchOp.Generate, "Trama de prueba rechazada: " + string.Join(" ", issues.Select(i => i.Message)));
            int level = p.Tx.AudioLevelPercent;
            if (level < 5 || level > 100) return Fail(BenchOp.Generate, "Nivel de audio TX fuera de 5-100 %.");
            AfskAudio audio;
            try { audio = _mod.Modulate(frame, level); }
            catch (ModulationException e) { return Fail(BenchOp.Generate, "Modulación rechazada: " + e.Message); }
            catch (Exception e) { return Fail(BenchOp.Generate, "Fallo del modulador: " + e.Message); }
            int peak = 0; foreach (var s in audio.Samples) { int a = Math.Abs((int)s); if (a > peak) peak = a; }
            var bf = new BenchFrame(frame.Text, frame, audio, level, peak / 32767.0 * 100, p.Tx.TxDelayMs, p.Tx.TxTailMs);
            string limit = bf.KeyedSeconds > p.Tx.Safety.MaxTransmitSeconds ? $" ATENCIÓN: con PTT duraría {bf.KeyedSeconds:0.00} s, más que el máximo de {p.Tx.Safety.MaxTransmitSeconds} s." : "";
            var msg = $"Trama «{frame.Text}» ({frame.Ax25Bytes} bytes AX.25) → audio AFSK 1200 Bd de {audio.DurationSeconds:0.00} s a {audio.SampleRate} Hz, nivel pedido {level} %, pico {bf.PeakPercent:0.#} % de fondo de escala; con PTT: retardo {bf.LeadMs} ms + audio + liberación {bf.TailMs} ms = {bf.KeyedSeconds:0.00} s. No se abrió ningún dispositivo.{limit}";
            Log.Add(BenchOp.Generate, true, msg);
            return (bf, new BenchResult(true, msg));
        }
        catch (Exception e) { return Fail(BenchOp.Generate, "Error inesperado: " + e.Message); }

        (BenchFrame?, BenchResult) Fail(BenchOp op, string m) { Log.Add(op, false, m); return (null, new BenchResult(false, m)); }
    }

    // ------------------------------------------------------------------ 2. audio por la salida elegida, SIN PTT
    public BenchResult PlayAudio(Profile p, BenchFrame f)
    {
        var cts = Begin(BenchOp.AudioTest, out var refused, needsPttFree: false);
        if (cts == null) return new BenchResult(false, refused!);
        var sink = new WinMmAudioSink(_wave, _inv, Monitor);
        SetAudio(TxAudioState.Idle, "preparando…", null, null);
        try
        {
            if (p.Ptt.Method == PttMethod.Vox) return Fail("El PTT del perfil es VOX: el audio de prueba haría transmitir al equipo. Elija otro método o desconecte la radio.");
            var o = p.Audio.Output;
            if (o.Api != AudioApi.WinMM) return Fail("La salida de audio TX debe ser un dispositivo WinMM elegido en «Salida de audio TX».");
            var r = AudioDeviceResolver.Resolve(o, AudioDirection.Output, _inv());
            if (r.Status != ResolveStatus.Found) return Fail("Salida de audio no utilizable (se exige el id estable del dispositivo): " + r.Message);
            double max = Math.Min(MaxAudioTestSeconds, p.Tx.Safety.MaxTransmitSeconds);
            if (f.Audio.DurationSeconds > max) return Fail($"El audio dura {f.Audio.DurationSeconds:0.00} s, más que el máximo de prueba ({max:0.#} s).");
            var sw = Stopwatch.StartNew();
            sink.Begin(f.Audio, o, DateTimeOffset.UtcNow);
            var delivered = sink.DeliveredLevel ?? PcmLevel.Silent;
            SetAudio(TxAudioState.Playing, "reproduciendo", sink.LiveLevel(), delivered);
            while (!sink.IsFinished(DateTimeOffset.UtcNow))
            {
                if (cts.IsCancellationRequested) { sink.Abort(); return Cancel($"Prueba de audio CANCELADA a los {sw.Elapsed.TotalSeconds:0.00} s (reproducción cortada; el PTT no se tocó).", delivered); }
                if (sw.Elapsed.TotalSeconds > f.Audio.DurationSeconds + 3) { sink.Abort(); return Fail("La reproducción no terminó a tiempo: se cortó."); }
                SetAudio(TxAudioState.Playing, "reproduciendo", sink.LiveLevel(), delivered, force: false);
                _sleep(20);
            }
            string ch = o.Channels.Count > 0 ? (o.Channels[0] == 0 ? "izquierdo" : "derecho") : "izquierdo";
            string warn = delivered.Clipped ? " ¡SATURACIÓN DIGITAL: muestras en escala completa!" : delivered.NearClip ? " Aviso: pico a menos de 1 dBFS de la saturación." : "";
            var ok = $"Audio AFSK ENVIADO al dispositivo «{r.Device!.Name}» (canal {ch}): {sink.DeliveredFrames} muestras PCM, {f.Audio.DurationSeconds:0.00} s, nivel pedido {f.LevelPercent} %, pico entregado {delivered.PeakDb:0.0} dBFS ({delivered.PeakPercent:0.#} % de la escala), RMS {delivered.RmsDb:0.0} dBFS; WinMM confirmó el fin de la reproducción, SIN PTT. NO verificado externamente: compruebe la señal con el medidor o el osciloscopio de la interfaz.{warn}";
            SetAudio(TxAudioState.Finished, "finalizado", null, delivered);
            Log.Add(BenchOp.AudioTest, true, ok); return new BenchResult(true, ok);
        }
        catch (Exception e) { return Fail("Fallo en la salida de audio: " + e.Message + (e is WaveOutException { DeviceLost: true } ? " (dispositivo perdido)" : "")); }
        finally { try { sink.Abort(); } catch (Exception) { } End(); }

        BenchResult Fail(string m) { SetAudio(TxAudioState.Error, "error", null, null); Log.Add(BenchOp.AudioTest, false, m); return new BenchResult(false, m); }
        BenchResult Cancel(string m, PcmLevel d) { SetAudio(TxAudioState.Cancelled, "cancelado", null, d); Log.Add(BenchOp.AudioTest, false, m); return new BenchResult(false, m); }
    }

    // ------------------------------------------------------------------ 3. reposo de RTS/DTR
    public BenchResult PttRest(Profile p)
    {
        var cts = Begin(BenchOp.PttRest, out var refused, needsPttFree: true);
        if (cts == null) return new BenchResult(false, refused!);
        ISerialControlPort? port = null;
        try
        {
            if (!TryLine(p, out var line, out var name, out var why)) return Fail(why!);
            try { port = _serial.OpenExclusive(name!); } catch (Exception e) { SetPtt(BenchPttState.Unknown, "sin comprobar"); return Fail($"No se pudo abrir {name} en exclusiva: {e.Message}"); }
            bool idle = p.Ptt.Invert;                                  // reposo = inactivo; con polaridad invertida «inactivo» es nivel alto
            port.SetLine(PttLineKind.Rts, idle); port.SetLine(PttLineKind.Dtr, idle);
            if (_settleMs > 0) _sleep(_settleMs);
            bool? rts = port.DriverLevel(PttLineKind.Rts), dtr = port.DriverLevel(PttLineKind.Dtr);
            string L(bool? v) => v == null ? "no legible" : (v == idle ? "inactiva" : "ACTIVA");
            string s = $"{name}: RTS {L(rts)}, DTR {L(dtr)} (lectura del controlador de Windows, no es una medición eléctrica; el controlador pudo pulsar las líneas al abrir el puerto).";
            bool ok = rts == idle && dtr == idle;
            SetPtt(ok ? BenchPttState.Idle : BenchPttState.Unknown, ok ? "reposo (según el controlador)" : "reposo NO verificado");
            Log.Add(BenchOp.PttRest, ok, ok ? s : "Reposo NO verificado. " + s); return new BenchResult(ok, ok ? s : "Reposo NO verificado. " + s);
        }
        catch (Exception e) { SetPtt(BenchPttState.Unknown, "sin comprobar"); return Fail("Fallo al comprobar el reposo: " + e.Message); }
        finally { try { port?.Dispose(); } catch (Exception) { } End(); }

        BenchResult Fail(string m) { Log.Add(BenchOp.PttRest, false, m); return new BenchResult(false, m); }
    }

    // ------------------------------------------------------------------ 4. PTT sin audio, acotado
    /// <param name="seconds">Duracion pedida: entre <see cref="MinPttTestSeconds"/> y <see cref="MaxPttTestSeconds"/> (y no mas que el maximo de transmision del perfil). Fuera de rango se RECHAZA, no se recorta.</param>
    public BenchResult PttPulse(Profile p, double seconds)
    {
        var cts = Begin(BenchOp.PttTest, out var refused, needsPttFree: true);
        if (cts == null) return new BenchResult(false, refused!);
        SetPtt(BenchPttState.Unknown, "preparando…");                       // el resultado de la prueba anterior no debe verse como si fuera de esta
        ISerialControlPort? port = null; var line = PttLineKind.Rts; bool invert = p.Ptt.Invert, activated = false, cancelled = false, released = true;
        string? failure = null, refusal = null; double held = 0;
        try
        {
            double max = Math.Min(MaxPttTestSeconds, p.Tx.Safety.MaxTransmitSeconds);
            if (double.IsNaN(seconds) || seconds < MinPttTestSeconds || seconds > max) refusal = $"Duración de la prueba de PTT fuera de rango ({MinPttTestSeconds:0.#}–{max:0.#} s).";
            else if (!TryLine(p, out line, out var name, out var why)) refusal = why;
            else
            {
                try { port = _serial.OpenExclusive(name!); } catch (Exception e) { refusal = $"No se pudo abrir {name} en exclusiva: {e.Message}"; }
                if (port != null)
                {
                    port.SetLine(PttLineKind.Rts, invert); port.SetLine(PttLineKind.Dtr, invert);
                    if (_settleMs > 0) _sleep(_settleMs);
                    if (port.DriverLevel(PttLineKind.Rts) != invert || port.DriverLevel(PttLineKind.Dtr) != invert)
                        refusal = "No se pudo comprobar con el controlador que RTS y DTR estén inactivos antes de activar: no se acciona el PTT.";
                    else if (cts.IsCancellationRequested) { cancelled = true; refusal = "Prueba de PTT cancelada antes de activar (la línea no se tocó)."; }
                    else
                    {
                        activated = true;                                   // desde aqui la linea puede estar activa: la liberacion es obligatoria
                        port.SetLine(line, !invert);
                        SetPtt(BenchPttState.Active, $"ACTIVO ({line.ToString().ToUpperInvariant()} en {name})");
                        if (port.DriverLevel(line) != !invert) failure = "el controlador no confirma la línea activa";
                        var sw = Stopwatch.StartNew();
                        while (failure == null && sw.Elapsed.TotalSeconds < seconds)
                        {
                            if (cts.IsCancellationRequested) { cancelled = true; break; }
                            if (!port.IsAlive()) { failure = "el puerto serie dejó de responder"; break; }
                            _sleep(20);
                        }
                        held = sw.Elapsed.TotalSeconds;
                    }
                }
            }
        }
        catch (Exception e) { failure = e.Message; }
        finally
        {
            // LIBERACION: siempre, con cualquier desenlace. Se suelta la linea, se lee de vuelta y se cierra el puerto (el cierre tambien la libera).
            if (port != null)
            {
                if (activated) { try { port.SetLine(line, invert); released = port.DriverLevel(line) == invert; } catch (Exception e) { failure ??= "no se pudo soltar la línea: " + e.Message; released = false; } }
                try { port.Dispose(); } catch (Exception) { }
            }
            if (activated) SetPtt(released ? BenchPttState.Idle : BenchPttState.ReleaseUnconfirmed, released ? "liberado (según el controlador)" : "LIBERACIÓN NO CONFIRMADA");
            End();
        }
        string portTxt = (p.Ptt.SerialPort ?? "").Trim().ToUpperInvariant();
        void Remember(PttOutcomeKind k, string m) { lock (_lk) _lastPtt = new PttOutcome(k, p.Ptt.Method, portTxt, p.Ptt.Invert, DateTimeOffset.UtcNow, m, held); }
        if (!activated)
        {
            var m = refusal ?? ("Fallo antes de activar el PTT: " + failure);
            Remember(cancelled ? PttOutcomeKind.Cancelled : PttOutcomeKind.NotActivated, m);
            Log.Add(BenchOp.PttTest, false, m); return new BenchResult(false, m);
        }
        bool ok = failure == null && released && !cancelled && held >= seconds - 0.05;
        string msg = !released ? $"LIBERACIÓN NO CONFIRMADA tras {held:0.00} s{(failure != null ? " (" + failure + ")" : "")}: se cerró el puerto, que libera las líneas; compruebe el transmisor y desconéctelo si hace falta."
                   : cancelled ? $"Prueba de PTT CANCELADA a los {held:0.00} s: línea liberada y verificada por el controlador."
                   : failure != null ? $"Prueba de PTT interrumpida a los {held:0.00} s ({failure}): línea liberada y verificada por el controlador."
                   : $"PTT activado {held:0.00} s (de {seconds:0.#} s pedidos) y liberado; liberación verificada por el controlador (no es una medición eléctrica). Sin audio.";
        Remember(!released ? PttOutcomeKind.ReleaseUnconfirmed : cancelled ? PttOutcomeKind.Cancelled : failure != null ? PttOutcomeKind.Interrupted : ok ? PttOutcomeKind.Completed : PttOutcomeKind.Interrupted, msg);
        Log.Add(BenchOp.PttTest, ok, msg); return new BenchResult(ok, msg);
    }

    // ------------------------------------------------------------------ 5. transmitir por radio: BLOQUEADO
    public BenchResult Transmit()
    {
        Log.Add(BenchOp.Transmit, false, TransmitBlockedReason);
        return new BenchResult(false, TransmitBlockedReason);
    }

    private static bool TryLine(Profile p, out PttLineKind line, out string? port, out string? why)
    {
        line = PttLineKind.Rts; port = null; why = null;
        if (p.Ptt.Method is not (PttMethod.SerialRts or PttMethod.SerialDtr)) { why = "El método de PTT no es RTS ni DTR: elija uno y un puerto COM."; return false; }
        line = p.Ptt.Method == PttMethod.SerialRts ? PttLineKind.Rts : PttLineKind.Dtr;
        var n = (p.Ptt.SerialPort ?? "").Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(n, "^COM[1-9][0-9]{0,2}$")) { why = "Puerto COM del PTT inválido o sin elegir."; return false; }
        port = n; return true;
    }
}

using System.Text.RegularExpressions;
using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

public enum BeaconState { Scheduled, Pending, Sent, Rejected }

public sealed record BeaconEvent(DateTimeOffset At, string BeaconId, BeaconChannel Channel, BeaconState State, string Detail);

/// <summary>Estado de una baliza y canal. <see cref="State"/> es el de la PROXIMA emision (Scheduled o Pending); <see cref="LastOutcome"/> (Sent o Rejected) es el desenlace
/// de la ultima emision. Nunca se mezclan.</summary>
public sealed record BeaconStatus(string BeaconId, BeaconChannel Channel, BeaconState State, DateTimeOffset NextDue, BeaconState? LastOutcome, DateTimeOffset? LastOutcomeAt,
                                  string Detail, int Sent, int Rejected, int Skipped);

public sealed record BeaconSchedulerOptions
{
    /// <summary>Tiempo maximo que una emision vencida espera (canal no verificable, separacion minima, APRS-IS desconectado...) antes de descartarse. No se acumulan atrasadas.</summary>
    public int PendingWindowSeconds { get; init; } = 60;
    /// <summary>Separacion minima entre reintentos de una emision pendiente (cada reintento RF puede modular audio).</summary>
    public int RetryEverySeconds { get; init; } = 5;
    /// <summary>Intervalo minimo absoluto entre dos emisiones de la misma baliza y canal (suelo del validador de perfiles).</summary>
    public int MinGapSeconds { get; init; } = 60;
    public int HistoryLimit { get; init; } = 100;
}

/// <summary><see cref="Ticket"/>: identificador de una linea de reenvio RF→IS aceptada en cola (0 = la salida no lo informa); sirve para seguirla hasta su escritura.</summary>
public sealed record AprsIsSendResult(bool Ok, string Detail, long Ticket = 0);

/// <summary>Memoria de la ULTIMA publicacion aceptada de cada baliza (clave = indicativo|baliza|canal) que sobrevive a los reinicios: sin ella, cada arranque programa la primera emision a los
/// <c>DelaySeconds</c> y el intervalo configurado no se respeta entre reinicios. Los fallos de la memoria nunca impiden planificar ni emitir.</summary>
public interface IBeaconHistory
{
    DateTimeOffset? LastSent(string key);
    void Record(string key, DateTimeOffset at);
}

/// <summary>Memoria en un archivo JSON (escritura atomica, sin secretos): <c>{ "CLAVE": "2026-11-09T05:16:21.0000000+00:00" }</c>. Un archivo ausente o danado equivale a «nunca se publico».</summary>
public sealed class FileBeaconHistory : IBeaconHistory
{
    private readonly string _path; private readonly object _lk = new(); private readonly Dictionary<string, DateTimeOffset> _d = new(StringComparer.Ordinal);
    public FileBeaconHistory(string path)
    {
        _path = path;
        try { if (File.Exists(path)) foreach (var kv in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new()) if (DateTimeOffset.TryParse(kv.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) _d[kv.Key] = t; }
        catch (Exception) { _d.Clear(); }
    }
    public DateTimeOffset? LastSent(string key) { lock (_lk) return _d.TryGetValue(key, out var t) ? t : null; }
    /// <summary>Clave de una baliza: INDICATIVO|id|canal (la misma que usa el planificador).</summary>
    public static string KeyOf(string callsign, string beaconId, BeaconChannel channel) => callsign.ToUpperInvariant() + "|" + beaconId + "|" + channel;
    public void Record(string key, DateTimeOffset at)
    {
        lock (_lk)
        {
            _d[key] = at;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!); var tmp = _path + ".tmp";
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(_d.ToDictionary(kv => kv.Key, kv => kv.Value.ToString("o")), new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, _path, true);
            }
            catch (Exception) { }
        }
    }
}

/// <summary>Salida de balizas hacia APRS-IS. La implementacion real usara el mecanismo de conexion, inicio de sesion y validacion de APRS-IS; el planificador
/// nunca abre conexiones ni conoce el passcode. Hoy solo existe la simulada.</summary>
public interface IAprsIsBeaconSink
{
    bool IsSimulated { get; }
    bool IsConnected { get; }
    AprsIsSendResult Send(string line);
}

public sealed class SimulatedAprsIsSink : IAprsIsBeaconSink
{
    private readonly List<string> _lines = new();
    public bool IsSimulated => true;
    public bool IsConnected { get; set; } = true;
    public bool FailOnSend { get; set; }
    public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToList(); } }
    public AprsIsSendResult Send(string line)
    {
        if (!IsConnected) return new AprsIsSendResult(false, "sin conexion (simulada)");
        if (FailOnSend) return new AprsIsSendResult(false, "fallo simulado");
        lock (_lines) _lines.Add(line);
        return new AprsIsSendResult(true, "escrita en la conexion simulada");
    }
}

/// <summary>Validacion previa de una linea que se escribira en la conexion de APRS-IS (la validacion del servidor sigue siendo la definitiva).</summary>
public static class AprsIsLineValidator
{
    private static readonly Regex Addr = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    public static string? Validate(string? line, string ownCallsign)
    {
        if (string.IsNullOrEmpty(line)) return "linea vacia";
        if (line.Length > 500) return "linea de mas de 500 caracteres";
        if (line.Any(c => c < 0x20 || c > 0x7E)) return "solo ASCII imprimible (sin CR/LF)";
        int gt = line.IndexOf('>'), colon = line.IndexOf(':');
        if (gt <= 0 || colon < gt) return "formato ORIGEN>DESTINO,RUTA:informacion";
        if (colon == line.Length - 1) return "sin informacion";
        if (!string.Equals(line.Substring(0, gt), ownCallsign, StringComparison.OrdinalIgnoreCase)) return "el origen debe ser la propia estacion";
        var path = line.Substring(gt + 1, colon - gt - 1).Split(',');
        if (!Addr.IsMatch(path[0])) return "destino invalido";
        foreach (var h in path.Skip(1))
            if (h != "TCPIP*" && h != "TCPXX*") return "ruta no permitida para un cliente de APRS-IS (solo TCPIP* / TCPXX*; sin construcciones q)";
        return null;
    }
}

/// <summary>Planificador de balizas. Solo decide CUANDO y QUE emitir; no tiene hilos ni temporizadores (alguien llama a <see cref="Tick"/>).
/// Las balizas RF solo pueden salir por <see cref="TxEngine.Submit"/> (autorizacion vigente, validacion de la trama, canal, limites y controlador); no hay otra via.
/// Las de APRS-IS solo salen por <see cref="IAprsIsBeaconSink"/> (su propia conexion). Reglas:
/// <list type="bullet">
/// <item>Primera emision = retardo configurado tras planificar (un reinicio no dispara todas a la vez; los vencimientos simultaneos se escalonan por la separacion minima del controlador).</item>
/// <item>Siguiente emision = momento del desenlace + intervalo: nunca se «recuperan» emisiones perdidas.</item>
/// <item>Sin autorizacion o ante un error, la emision se rechaza y NO queda en cola; solo las esperas transitorias (canal, separacion minima, APRS-IS desconectado) quedan «pendientes» y solo hasta <see cref="BeaconSchedulerOptions.PendingWindowSeconds"/>.</item>
/// <item>Suspension del equipo o cambio brusco de reloj (vencida por mas que la ventana, o reloj hacia atras): la emision se omite y se reprograma con el retardo, como un reinicio.</item>
/// </list></summary>
public sealed class BeaconScheduler
{
    private sealed class Job
    {
        public string Id = ""; public BeaconChannel Channel; public Beacon Beacon = new();
        public DateTimeOffset NextDue; public BeaconState State = BeaconState.Scheduled;
        public DateTimeOffset? PendingSince, NextRetry, LastAttempt, LastSent, LastOutcomeAt;
        public BeaconState? LastOutcome; public string Detail = "";
        public int Sent, Rejected, Skipped;
        public int Interval => Math.Max(60, Beacon.IntervalSeconds);
    }

    private readonly TxEngine _engine; private readonly IAprsIsBeaconSink? _is; private readonly IClock _clock; private readonly BeaconSchedulerOptions _o;
    private readonly object _lk = new();
    private readonly Dictionary<(string, BeaconChannel), Job> _jobs = new();
    private readonly List<BeaconEvent> _history = new();
    private Profile _profile = new();
    private readonly List<BeaconEvent> _outbox = new();
    /// <summary>Cada cambio de estado de una baliza (programada, pendiente, enviada, rechazada). Se emite FUERA del cerrojo, desde SetProfile/Tick.</summary>
    public event Action<BeaconEvent>? Changed;
    /// <summary>Una baliza propia fue aceptada por el cliente de APRS-IS (id de la baliza, linea enviada). Es el unico registro de la TRAMA que sale por APRS-IS; se dispara fuera de la planificacion y no puede romperla.</summary>
    public event Action<string, string>? IsSent;

    /// <param name="isSink">null = el planificador NO gestiona las balizas hacia APRS-IS (las seguiria enviando Dire Wolf con PBEACON, sin duplicarlas).</param>
    /// <summary>Fuente de posicion (GPS) para las balizas con ubicacion GPS; la pone el anfitrion. Sin ella, o con una posicion no actual, esas balizas se rechazan.</summary>
    public Position.IPositionSource? Positions { get; set; }
    /// <summary>Ultima publicacion de cada baliza, persistida por el anfitrion: tras un reinicio la primera emision espera hasta «ultima + intervalo» (nunca menos que el retardo). null = sin memoria (como antes).</summary>
    public IBeaconHistory? Persisted { get; set; }
    private string HKey(string id, BeaconChannel ch) => FileBeaconHistory.KeyOf(_profile.Station.FullCallsign, id, ch);

    public BeaconScheduler(TxEngine engine, IAprsIsBeaconSink? isSink, IClock? clock = null, BeaconSchedulerOptions? options = null)
    { _engine = engine; _is = isSink; _clock = clock ?? new SystemClock(); _o = options ?? new BeaconSchedulerOptions(); }

    /// <summary>(Re)planifica con el perfil dado. Las balizas sin cambios de horario conservan su estado (sin reenvios); las nuevas esperan su retardo.</summary>
    public void SetProfile(Profile profile) { try { SetProfileCore(profile); } finally { Flush(); } }

    private void SetProfileCore(Profile profile)
    {
        lock (_lk)
        {
            _profile = TxReadiness.Clone(profile); var now = _clock.UtcNow;
            var wanted = new Dictionary<(string, BeaconChannel), Beacon>();
            foreach (var b in _profile.Station.Beacons.Where(b => b.Enabled))
            {
                if (b.SendTo != BeaconDestination.AprsIs) wanted[(b.Id, BeaconChannel.Rf)] = b;
                if (b.SendTo != BeaconDestination.Rf && _is != null) wanted[(b.Id, BeaconChannel.AprsIs)] = b;
            }
            foreach (var k in _jobs.Keys.Where(k => !wanted.ContainsKey(k)).ToList()) { _jobs.Remove(k); Log(now, k.Item1, k.Item2, BeaconState.Scheduled, "baliza retirada de la planificacion"); }
            foreach (var (k, b) in wanted)
            {
                if (_jobs.TryGetValue(k, out var old) && old.Beacon.IntervalSeconds == b.IntervalSeconds && old.Beacon.DelaySeconds == b.DelaySeconds) { old.Beacon = b; continue; }
                var j = new Job { Id = k.Item1, Channel = k.Item2, Beacon = b, NextDue = now + TimeSpan.FromSeconds(Math.Max(0, b.DelaySeconds)), Detail = "programada" };
                if (old != null) { j.LastSent = old.LastSent; j.Sent = old.Sent; j.Rejected = old.Rejected; j.Skipped = old.Skipped; j.LastOutcome = old.LastOutcome; j.LastOutcomeAt = old.LastOutcomeAt; }
                if (old == null && Persisted != null)
                {
                    DateTimeOffset? p = null; try { p = Persisted.LastSent(HKey(j.Id, j.Channel)); } catch (Exception) { }
                    if (p is DateTimeOffset last && last <= now + TimeSpan.FromMinutes(1))                       // una fecha futura (reloj mal puesto) se ignora
                    {
                        j.LastSent = last; var due = last + TimeSpan.FromSeconds(j.Interval);
                        if (due > j.NextDue) { j.NextDue = due; j.Detail = "reinicio: se respeta el intervalo desde la ultima publicacion"; }
                    }
                }
                if (j.LastSent is DateTimeOffset ls && j.NextDue < ls + TimeSpan.FromSeconds(_o.MinGapSeconds)) j.NextDue = ls + TimeSpan.FromSeconds(_o.MinGapSeconds);
                _jobs[k] = j; Log(now, j.Id, j.Channel, BeaconState.Scheduled, $"programada para {j.NextDue:HH:mm:ss}Z");
            }
        }
    }

    public IReadOnlyList<BeaconStatus> Status()
    {
        lock (_lk)
            return _jobs.Values.OrderBy(j => j.Id, StringComparer.Ordinal).ThenBy(j => j.Channel)
                .Select(j => new BeaconStatus(j.Id, j.Channel, j.State, j.NextDue, j.LastOutcome, j.LastOutcomeAt, j.Detail, j.Sent, j.Rejected, j.Skipped)).ToList();
    }

    public IReadOnlyList<BeaconEvent> History() { lock (_lk) return _history.ToList(); }

    public void Tick() { try { TickCore(); } finally { Flush(); } }

    private void TickCore()
    {
        lock (_lk)
        {
            var now = _clock.UtcNow;
            foreach (var j in _jobs.Values.OrderBy(j => j.NextDue).ThenBy(j => j.Id, StringComparer.Ordinal).ThenBy(j => j.Channel).ToList()) Evaluate(j, now);
        }
    }

    private void Evaluate(Job j, DateTimeOffset now)
    {
        var window = TimeSpan.FromSeconds(_o.PendingWindowSeconds);
        // reloj hacia atras respecto del ultimo intento: no se emite; se trata como un reinicio
        if (j.LastAttempt is DateTimeOffset la && now < la - TimeSpan.FromSeconds(1))
        { Skip(j, now, "el reloj retrocedio; se reprograma"); return; }
        if (j.State == BeaconState.Scheduled)
        {
            if (now < j.NextDue) return;
            if (now - j.NextDue > window) { Skip(j, now, $"emision atrasada {(now - j.NextDue).TotalSeconds:0} s (suspension o salto de reloj); se omite y se reprograma"); return; }
            if (j.LastSent is DateTimeOffset ls && now - ls < TimeSpan.FromSeconds(_o.MinGapSeconds)) { j.NextDue = ls + TimeSpan.FromSeconds(_o.MinGapSeconds); return; }   // nunca dos veces dentro del suelo
            j.State = BeaconState.Pending; j.PendingSince = now; j.NextRetry = now; Log(now, j.Id, j.Channel, BeaconState.Pending, "vencida: se intenta emitir");
        }
        // Pending
        if (now - j.PendingSince! > window) { Final(j, BeaconState.Rejected, now, "tiempo de espera agotado: " + j.Detail); return; }
        if (now < j.NextRetry) return;
        j.LastAttempt = now; j.NextRetry = now + TimeSpan.FromSeconds(_o.RetryEverySeconds);

        var built = BeaconFormat.Build(_profile, j.Beacon, j.Channel, now, _profile.Station.Location.Mode == LocationMode.Gps ? Positions?.Current(now) : null);
        if (built.Text == null) { Final(j, BeaconState.Rejected, now, "baliza invalida: " + built.Error); return; }
        if (j.Channel == BeaconChannel.Rf) AttemptRf(j, now, built.Text); else AttemptIs(j, now, built.Text);
    }

    private void AttemptRf(Job j, DateTimeOffset now, string text)
    {
        var r = _engine.Submit(text, TxKind.Beacon, $"baliza {j.Id}");
        if (r.Accepted) { Final(j, BeaconState.Sent, now, "aceptada por TxEngine/TxController (transmision en curso)"); return; }
        switch (r.Stage)
        {
            case TxStage.Channel: Wait(j, now, "canal no verificable: " + r.Message); return;
            case TxStage.Controller when r.Decision?.Code == TxRejectCode.Busy: Wait(j, now, "hay otra transmision en curso"); return;
            case TxStage.Controller when r.Decision?.Code == TxRejectCode.TooSoon:
                {
                    var retry = r.Decision.RetryAfter ?? TimeSpan.FromSeconds(_o.RetryEverySeconds);
                    var left = TimeSpan.FromSeconds(_o.PendingWindowSeconds) - (now - j.PendingSince!.Value);
                    if (retry > left) { Final(j, BeaconState.Rejected, now, $"separacion minima: tardaria {retry.TotalSeconds:0} s (fuera de la ventana de espera)"); return; }
                    j.NextRetry = now + retry; Wait(j, now, "separacion minima entre transmisiones", keepRetry: true); return;
                }
            default: Final(j, BeaconState.Rejected, now, $"rechazada en {r.Stage}: {r.Message}"); return;       // autorizacion, validacion, limites, modulacion, controlador...
        }
    }

    private void AttemptIs(Job j, DateTimeOffset now, string line)
    {
        if (!_profile.AprsIs.Enabled) { Final(j, BeaconState.Rejected, now, "APRS-IS desactivado en el perfil"); return; }
        var err = AprsIsLineValidator.Validate(line, _profile.Station.FullCallsign);
        if (err != null) { Final(j, BeaconState.Rejected, now, "linea no valida para APRS-IS: " + err); return; }
        if (!_is!.IsConnected) { Wait(j, now, "APRS-IS sin conexion"); return; }
        var res = _is.Send(line);
        if (res.Ok) { try { IsSent?.Invoke(j.Id, line); } catch (Exception) { } Final(j, BeaconState.Sent, now, res.Detail); } else Final(j, BeaconState.Rejected, now, "APRS-IS no la acepto: " + res.Detail);
    }

    private void Wait(Job j, DateTimeOffset now, string why, bool keepRetry = false)
    {
        if (!keepRetry) j.NextRetry = now + TimeSpan.FromSeconds(_o.RetryEverySeconds);
        if (j.Detail != why) Log(now, j.Id, j.Channel, BeaconState.Pending, why);
        j.Detail = why;
    }

    private void Final(Job j, BeaconState outcome, DateTimeOffset now, string detail)
    {
        j.LastOutcome = outcome; j.LastOutcomeAt = now; j.Detail = detail; j.State = BeaconState.Scheduled; j.PendingSince = null; j.NextRetry = null;
        if (outcome == BeaconState.Sent) { j.Sent++; j.LastSent = now; try { Persisted?.Record(HKey(j.Id, j.Channel), now); } catch (Exception) { } } else j.Rejected++;
        j.NextDue = now + TimeSpan.FromSeconds(j.Interval);               // nunca se recuperan las emisiones perdidas
        Log(now, j.Id, j.Channel, outcome, detail);
    }

    private void Skip(Job j, DateTimeOffset now, string why)
    {
        j.Skipped++; j.State = BeaconState.Scheduled; j.PendingSince = null; j.NextRetry = null; j.LastAttempt = null;
        j.NextDue = now + TimeSpan.FromSeconds(Math.Max(0, j.Beacon.DelaySeconds)); j.Detail = why;
        if (j.LastSent is DateTimeOffset ls && j.NextDue < ls + TimeSpan.FromSeconds(_o.MinGapSeconds)) j.NextDue = ls + TimeSpan.FromSeconds(_o.MinGapSeconds);
        Log(now, j.Id, j.Channel, BeaconState.Scheduled, why);
    }

    private void Flush() { List<BeaconEvent> items; lock (_lk) { items = _outbox.ToList(); _outbox.Clear(); } foreach (var e in items) { try { Changed?.Invoke(e); } catch (Exception) { /* un suscriptor no puede romper la planificacion */ } } }

    private void Log(DateTimeOffset at, string id, BeaconChannel ch, BeaconState s, string d)
    {
        var ev = new BeaconEvent(at, id, ch, s, d); _history.Add(ev); _outbox.Add(ev);
        if (_history.Count > _o.HistoryLimit) _history.RemoveRange(0, _history.Count - _o.HistoryLimit);
    }
}

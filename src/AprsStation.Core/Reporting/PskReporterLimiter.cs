using System.Text.Json;

namespace AprsStation.Core.Reporting;

/// <summary>Una estacion escuchada que espera o entra en un datagrama. <see cref="HeardAt"/> es la primera recepcion conservada.</summary>
public sealed record PskSpot(string Callsign, uint FrequencyHz, DateTimeOffset HeardAt)
{
    /// <summary>La trama oida (no viaja en el datagrama): permite vincular el envio con esa recepcion del Registro.</summary>
    public string Source { get; init; } = "";
    public string Destination { get; init; } = "";
    public string Path { get; init; } = "";
    public bool ViaDigipeater { get; init; }
    /// <summary>Locator de la estacion escuchada segun sus propias posiciones; vacio si no hay una valida.</summary>
    public string Locator { get; init; } = "";
}

/// <summary>Los dos limites aprobados. Entre datagramas, al menos 300 s mas un desfase aleatorio, sin excepciones (ni datagrama lleno ni cierre). Por estacion escuchada (indicativo con SSID + banda), como maximo
/// una inclusion cada 20 minutos, sea cual sea el contenido, la ruta o la cantidad de paquetes. La hora del ultimo envio y de cada inclusion se guarda ANTES de entregar los registros; los pendientes no se guardan.
/// Si el estado existe y no se puede leer, no se envia nada durante 20 minutos; si no se puede guardar, no se entrega nada.</summary>
public sealed class PskReporterLimiter
{
    public static readonly TimeSpan DatagramInterval = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan StationInterval = TimeSpan.FromMinutes(20);
    public const int FirstJitterSeconds = 60, JitterSeconds = 30, MaxRecords = 50;

    private sealed class State { public DateTimeOffset? LastDatagram { get; set; } public DateTimeOffset? Blocked { get; set; } public Dictionary<string, DateTimeOffset> Sent { get; set; } = new(); }

    private readonly string _path; private readonly Func<int, int> _random; private readonly State _s; private readonly object _lk = new();
    private readonly List<(string Key, PskSpot Spot)> _pending = new();
    private DateTimeOffset _due;

    /// <param name="random">Entero aleatorio entre 0 y el maximo dado, inclusive; solo las pruebas lo fijan.</param>
    public PskReporterLimiter(string statePath, DateTimeOffset now, Func<int, int>? random = null)
    {
        _path = statePath; _random = random ?? (max => Random.Shared.Next(max + 1));
        _s = Load(statePath, now);
        // un reloj que retrocedio no puede adelantar envios: lo «futuro» cuenta como recien hecho
        if (_s.LastDatagram > now) _s.LastDatagram = now;
        if (_s.Blocked > now + StationInterval) _s.Blocked = now + StationInterval;
        foreach (var k in _s.Sent.Keys.ToList()) if (_s.Sent[k] > now) _s.Sent[k] = now;
        var earliest = now + DatagramInterval;
        if (_s.LastDatagram is DateTimeOffset sentBefore && sentBefore + DatagramInterval > earliest) earliest = sentBefore + DatagramInterval;
        if (_s.Blocked > earliest) earliest = _s.Blocked.Value;
        _due = earliest + TimeSpan.FromSeconds(_random(FirstJitterSeconds));
    }

    public DateTimeOffset NextDatagram { get { lock (_lk) return _due; } }
    public int Pending { get { lock (_lk) return _pending.Count; } }

    /// <summary>Anota una escucha. false si ya habia una pendiente de la misma estacion y banda, o si se la incluyo hace menos de 20 minutos y esta cae dentro de esa ventana.</summary>
    public bool Offer(PskSpot spot)
    {
        var key = spot.Callsign.ToUpperInvariant() + "|" + PskReceiver.Band(spot.FrequencyHz);
        lock (_lk)
        {
            if (_pending.Any(x => x.Key == key)) return false;
            if (_s.Sent.TryGetValue(key, out var last) && spot.HeardAt < last + StationInterval) return false;
            _pending.Add((key, spot)); return true;
        }
    }

    /// <summary>Los registros del datagrama que toca ahora, o vacio. Al devolver registros ya quedaron anotados como enviados: no se reintentan.</summary>
    public IReadOnlyList<PskSpot> TakeDue(DateTimeOffset now)
    {
        lock (_lk)
        {
            if (now < _due) return Array.Empty<PskSpot>();
            var take = _pending.Where(x => !_s.Sent.TryGetValue(x.Key, out var last) || now >= last + StationInterval).Take(MaxRecords).ToList();
            if (take.Count == 0) return Array.Empty<PskSpot>();
            var next = new State { LastDatagram = now, Sent = _s.Sent.Where(x => now < x.Value + StationInterval).ToDictionary(x => x.Key, x => x.Value) };
            foreach (var x in take) next.Sent[x.Key] = now;
            _due = now + DatagramInterval + TimeSpan.FromSeconds(_random(JitterSeconds));
            if (!Save(next)) return Array.Empty<PskSpot>();
            _s.LastDatagram = next.LastDatagram; _s.Blocked = null; _s.Sent = next.Sent;
            foreach (var x in take) _pending.Remove(x);
            return take.Select(x => x.Spot).ToList();
        }
    }

    private State Load(string path, DateTimeOffset now)
    {
        if (!File.Exists(path)) return new State();
        try { var s = JsonSerializer.Deserialize<State>(File.ReadAllText(path)); if (s?.Sent != null) return s; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        var blocked = new State { LastDatagram = now, Blocked = now + StationInterval }; Save(blocked); return blocked;
    }

    private bool Save(State s)
    {
        try { var tmp = _path + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(s)); File.Move(tmp, _path, true); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

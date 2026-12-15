using System.Globalization;
using System.Text.Json;

namespace AprsStation.Core.Storage;

/// <summary>Region de interes del operador: una zona rectangular (grados) que se SUMA a la suscripcion de APRS-IS (filtro de area <c>a/…</c>) mientras esta activa. <see cref="CreatedMs"/> es desde cuando se recibe: no hay historial anterior de esa region.</summary>
public sealed record CoverageRegion(string Id, string Name, double North, double West, double South, double East, bool Enabled, long CreatedMs);

/// <summary>Zona explorada: celda de 1° × 1° que estuvo en la vista del mapa con suscripcion activa; se conserva con su ultima visita y la cantidad de visitas segun la politica. No guarda trafico: solo dice DONDE se estuvo recibiendo y desde cuando.</summary>
public sealed record ExploredCell(int Lat, int Lon, long FirstMs, long LastMs, int Visits);

/// <summary>Cobertura geografica (Encargo 05): regiones de interes y zonas exploradas, en <c>coverage.json</c> de la carpeta de datos. Distingue cinco cosas que NO se confunden: el area visible del mapa, el filtro de visualizacion, la suscripcion APRS-IS
/// (la region de la estacion + la vista + las regiones activas, con tope), los datos conservados localmente y el historial disponible (solo desde que se recibe). Nunca amplia la suscripcion a trafico mundial: cada region se recorta a los topes de
/// <c>AprsIsFilter</c> y hay un maximo de regiones activas y de largo del filtro. No descarga nada.</summary>
public sealed class CoverageStore
{
    public const int MaxEnabledRegions = 3, MaxRegions = 12, DefaultExploredDays = 30;
    private readonly string _path; private readonly object _lk = new();
    private readonly List<CoverageRegion> _regions = new(); private readonly Dictionary<(int, int), ExploredCell> _cells = new();
    public int ExploredDays { get; set; } = DefaultExploredDays;

    public CoverageStore(string dataDir) { _path = Path.Combine(dataDir, "coverage.json"); Load(); }

    public IReadOnlyList<CoverageRegion> Regions { get { lock (_lk) return _regions.ToList(); } }
    public IReadOnlyList<ExploredCell> Explored { get { lock (_lk) return _cells.Values.OrderByDescending(c => c.LastMs).ToList(); } }

    /// <summary>Valida y normaliza una zona: orden de esquinas, limites validos y recorte al tope de AprsIsFilter. null + motivo si no sirve.</summary>
    public static (double N, double W, double S, double E)? Normalize(double n, double w, double s, double e, out string? error)
    {
        error = null; if (double.IsNaN(n + w + s + e) || double.IsInfinity(n + w + s + e)) { error = "Coordenadas no válidas."; return null; }
        if (n < s) (n, s) = (s, n); if (e < w) (e, w) = (w, e);
        n = Math.Min(n, 90); s = Math.Max(s, -90); w = Math.Max(w, -180); e = Math.Min(e, 180);
        if (n <= s || e <= w) { error = "La zona está vacía."; return null; }
        if (n - s < 0.05 || e - w < 0.05) { error = "La zona es demasiado pequeña (menos de 0,05°)."; return null; }
        double lat = AprsIs.AprsIsFilter.MaxAreaLatSpan, lon = AprsIs.AprsIsFilter.MaxAreaLonSpan;
        if (n - s > lat) { var c = (n + s) / 2; n = c + lat / 2; s = c - lat / 2; }
        if (e - w > lon) { var c = (e + w) / 2; e = c + lon / 2; w = c - lon / 2; }
        return (Math.Round(n, 2), Math.Round(w, 2), Math.Round(s, 2), Math.Round(e, 2));
    }

    public (bool Ok, string Message, CoverageRegion? Region) AddRegion(string name, double n, double w, double s, double e, DateTimeOffset now)
    {
        var z = Normalize(n, w, s, e, out var err); if (z == null) return (false, err!, null); name = (name ?? "").Trim(); if (name.Length == 0) name = "Región " + (_regions.Count + 1); if (name.Length > 40) name = name.Substring(0, 40);
        lock (_lk)
        {
            if (_regions.Count >= MaxRegions) return (false, "Hay " + MaxRegions + " regiones: elimine alguna antes de agregar otra.", null);
            if (_regions.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))) return (false, "Ya existe una región con ese nombre.", null);
            bool enable = _regions.Count(r => r.Enabled) < MaxEnabledRegions; var reg = new CoverageRegion(Guid.NewGuid().ToString("N").Substring(0, 8), name, z.Value.N, z.Value.W, z.Value.S, z.Value.E, enable, now.ToUnixTimeMilliseconds());
            _regions.Add(reg); Save();
            return (true, enable ? "Región agregada y suscrita." : "Región agregada pero en pausa: ya hay " + MaxEnabledRegions + " regiones activas (límite para no ampliar la suscripción).", reg);
        }
    }

    public (bool Ok, string Message) SetEnabled(string id, bool on)
    {
        lock (_lk)
        {
            int i = _regions.FindIndex(r => r.Id == id); if (i < 0) return (false, "No existe esa región.");
            if (on && !_regions[i].Enabled && _regions.Count(r => r.Enabled) >= MaxEnabledRegions) return (false, "Ya hay " + MaxEnabledRegions + " regiones activas: pause otra primero.");
            _regions[i] = _regions[i] with { Enabled = on }; Save(); return (true, on ? "Región suscrita." : "Región en pausa: deja de pedirse a APRS-IS (lo ya conservado no se borra).");
        }
    }

    public bool Remove(string id) { lock (_lk) { int n = _regions.RemoveAll(r => r.Id == id); if (n > 0) Save(); return n > 0; } }

    /// <summary>Zonas que se SUMAN a la suscripcion: las regiones activas (ya recortadas a los topes).</summary>
    public IReadOnlyList<(double North, double West, double South, double East)> ActiveBoxes() { lock (_lk) return _regions.Where(r => r.Enabled).Select(r => (r.North, r.West, r.South, r.East)).ToList(); }

    /// <summary>Marca como exploradas las celdas de 1° que cubre la zona (maximo 48 por llamada: una vista muy amplia no marca medio mundo). Solo cuenta si hubo suscripcion activa.</summary>
    public int MarkExplored(double n, double w, double s, double e, DateTimeOffset now)
    {
        var z = Normalize(n, w, s, e, out _); if (z == null) return 0; long t = now.ToUnixTimeMilliseconds(); int marked = 0;
        lock (_lk)
        {
            for (int la = (int)Math.Floor(z.Value.S); la <= (int)Math.Floor(z.Value.N) && marked < 48; la++)
                for (int lo = (int)Math.Floor(z.Value.W); lo <= (int)Math.Floor(z.Value.E) && marked < 48; lo++)
                { _cells[(la, lo)] = _cells.TryGetValue((la, lo), out var c) ? c with { LastMs = t, Visits = c.Visits + 1 } : new ExploredCell(la, lo, t, t, 1); marked++; }
            if (marked > 0) Save();
        }
        return marked;
    }

    /// <summary>Elimina las zonas exploradas cuya ultima visita supera <see cref="ExploredDays"/> (politica de conservacion; no toca regiones, historial ni recorridos). Devuelve cuantas.</summary>
    public int PruneExplored(DateTimeOffset now)
    {
        long cut = now.AddDays(-Math.Max(1, ExploredDays)).ToUnixTimeMilliseconds();
        lock (_lk) { var old = _cells.Where(kv => kv.Value.LastMs < cut).Select(kv => kv.Key).ToList(); foreach (var k in old) _cells.Remove(k); if (old.Count > 0) Save(); return old.Count; }
    }

    /// <summary>Explicacion de lo que hay para una region: desde cuando se recibe (no se promete historial anterior).</summary>
    public static string HistoryNote(CoverageRegion r) => "Se conserva lo recibido desde el " + DateTimeOffset.FromUnixTimeMilliseconds(r.CreatedMs).ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + (r.Enabled ? "" : " (en pausa: no se recibe ahora)") + "; no hay historial anterior de esta región.";

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return; using var d = JsonDocument.Parse(File.ReadAllText(_path)); var root = d.RootElement;
            if (root.TryGetProperty("exploredDays", out var ed) && ed.TryGetInt32(out int days) && days >= 1 && days <= 3650) ExploredDays = days;
            if (root.TryGetProperty("regions", out var rs)) foreach (var r in rs.EnumerateArray()) { var z = Normalize(r.GetProperty("north").GetDouble(), r.GetProperty("west").GetDouble(), r.GetProperty("south").GetDouble(), r.GetProperty("east").GetDouble(), out _); if (z != null && _regions.Count < MaxRegions) _regions.Add(new CoverageRegion(r.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N").Substring(0, 8), r.GetProperty("name").GetString() ?? "Región", z.Value.N, z.Value.W, z.Value.S, z.Value.E, r.GetProperty("enabled").GetBoolean(), r.GetProperty("createdMs").GetInt64())); }
            if (root.TryGetProperty("explored", out var xs)) foreach (var c in xs.EnumerateArray()) { var cell = new ExploredCell(c.GetProperty("lat").GetInt32(), c.GetProperty("lon").GetInt32(), c.GetProperty("first").GetInt64(), c.GetProperty("last").GetInt64(), c.GetProperty("visits").GetInt32()); _cells[(cell.Lat, cell.Lon)] = cell; }
        }
        catch (Exception) { _regions.Clear(); _cells.Clear(); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var doc = new { exploredDays = ExploredDays, regions = _regions.Select(r => new { id = r.Id, name = r.Name, north = r.North, west = r.West, south = r.South, east = r.East, enabled = r.Enabled, createdMs = r.CreatedMs }), explored = _cells.Values.Select(c => new { lat = c.Lat, lon = c.Lon, first = c.FirstMs, last = c.LastMs, visits = c.Visits }) };
            string tmp = _path + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(doc)); File.Move(tmp, _path, true);
        }
        catch (Exception) { /* sin escritura: la cobertura queda en memoria */ }
    }
}

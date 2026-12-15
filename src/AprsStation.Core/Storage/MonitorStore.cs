namespace AprsStation.Core.Storage;

/// <summary>Posicion de un receptor obtenida por el monitor de seguimiento, con su FUENTE (servidor APRS-IS) y su fecha.</summary>
public sealed record MonitorPosition(string Call, double Lat, double Lon, long AtMs, string Source);

/// <summary>Almacen propio y minimo del monitor de seguimiento TX (<c>monitor.db</c>, junto a la base operativa): copias de nuestros paquetes reenviadas por iGates externos y posiciones de receptores. Es una base APARTE:
/// el historial operativo (<c>station.db</c>) queda como registro de lo capturado por la conexion del iGate y no se modifica ni se migra.</summary>
public sealed class MonitorStore : IDisposable
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS own_reports(id INTEGER PRIMARY KEY, at_ms INTEGER NOT NULL, source TEXT NOT NULL, dest TEXT NOT NULL, path TEXT NOT NULL, info BLOB NOT NULL, server TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_own_reports_at ON own_reports(at_ms);
CREATE TABLE IF NOT EXISTS positions(call TEXT PRIMARY KEY, lat REAL NOT NULL, lon REAL NOT NULL, at_ms INTEGER NOT NULL, src TEXT NOT NULL);";

    private readonly SqliteDb _db; private readonly object _lk = new();

    public static string PathFor(string stationDbPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stationDbPath)) ?? ".", "monitor.db");

    public MonitorStore(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _db = SqliteDb.Open(path); _db.Script(Schema);
    }

    /// <summary>Guarda una copia reenviada de un paquete propio (idempotente: la misma copia exacta del mismo servidor no se repite).</summary>
    public void AddReport(long atMs, string source, string dest, string path, byte[] info, string server)
    {
        lock (_lk)
        {
            var dup = _db.Query("SELECT 1 FROM own_reports WHERE at_ms=? AND source=? AND path=? AND server=?", atMs, source, path, server); if (dup.Count > 0) return;
            _db.Execute("INSERT INTO own_reports(at_ms,source,dest,path,info,server) VALUES(?,?,?,?,?,?)", atMs, source, dest, path, info, server);
        }
    }

    /// <summary>Guarda (o actualiza si es mas reciente) la posicion de un receptor.</summary>
    public void UpsertPosition(MonitorPosition p)
    {
        lock (_lk)
        {
            var cur = _db.Query("SELECT at_ms FROM positions WHERE call=?", p.Call.ToUpperInvariant()); if (cur.Count > 0 && cur[0][0] is long old && old >= p.AtMs) return;
            _db.Execute("INSERT INTO positions(call,lat,lon,at_ms,src) VALUES(?,?,?,?,?) ON CONFLICT(call) DO UPDATE SET lat=excluded.lat, lon=excluded.lon, at_ms=excluded.at_ms, src=excluded.src", p.Call.ToUpperInvariant(), p.Lat, p.Lon, p.AtMs, p.Source);
        }
    }

    public long ReportCount() { lock (_lk) return _db.ScalarLong("SELECT COUNT(*) FROM own_reports") ?? 0; }

    public static MonitorPosition? ReadPosition(SqliteDb db, string call)
    {
        var r = db.Query("SELECT call,lat,lon,at_ms,src FROM positions WHERE call=?", (call ?? "").ToUpperInvariant());
        return r.Count == 0 ? null : new MonitorPosition((string)r[0][0]!, Convert.ToDouble(r[0][1]), Convert.ToDouble(r[0][2]), (long)r[0][3]!, (string)r[0][4]!);
    }

    public void Dispose() => _db.Dispose();
}

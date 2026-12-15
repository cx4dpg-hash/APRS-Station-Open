namespace AprsStation.Core.Storage;

/// <summary>Mejor distancia observada con UNA estacion en una categoria, con la evidencia minima para revisarla. <see cref="Call"/> es la estacion oida (RX) o el receptor (TX).
/// Las dos posiciones llevan calidad (<c>ReceiverFix</c>), fecha y procedencia. Es cobertura OBSERVADA: ni teorica ni exhaustiva.</summary>
public sealed record CoverageRecord(string Kind, string Call, double Km, long AtMs, double Lat, double Lon, string PosKind, long PosAtMs, string PosSource,
    double OwnLat, double OwnLon, string OwnKind, long OwnAtMs, string OwnSource, string Frame, string Evidence, long FirstMs, long LastMs)
{
    public const string RxDirect = "rx_direct", RxDigi = "rx_digi", TxDirect = "tx_direct", TxDigi = "tx_digi";
    public static readonly string[] Kinds = { RxDirect, RxDigi, TxDirect, TxDigi };
    public static string KindText(string k) => k switch { RxDirect => "RX directo", RxDigi => "RX por digipeater", TxDirect => "TX recibida directo", TxDigi => "TX recibida vía digipeater", _ => k };
    public bool IsTx => Kind is TxDirect or TxDigi;
}

/// <summary>Records de cobertura (<c>records.db</c>, junto a la base operativa). Es una base APARTE: la retencion de <c>station.db</c> no la toca, y una version anterior de la aplicacion simplemente no la lee.
/// Una fila por categoria y estacion: se conserva la mayor distancia (a igual distancia, la evidencia de mejor calidad), mas la primera y la ultima vez que se observo. Repetir el analisis no cambia nada.</summary>
public sealed class RecordStore : IDisposable
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS records(kind TEXT NOT NULL, call TEXT NOT NULL, km REAL NOT NULL, at_ms INTEGER NOT NULL, lat REAL NOT NULL, lon REAL NOT NULL, pos_kind TEXT NOT NULL, pos_at_ms INTEGER NOT NULL, pos_source TEXT NOT NULL,
  own_lat REAL NOT NULL, own_lon REAL NOT NULL, own_kind TEXT NOT NULL, own_at_ms INTEGER NOT NULL, own_source TEXT NOT NULL, frame TEXT NOT NULL, evidence TEXT NOT NULL, first_ms INTEGER NOT NULL, last_ms INTEGER NOT NULL,
  PRIMARY KEY(kind, call)) WITHOUT ROWID;";
    private const string Cols = "kind,call,km,at_ms,lat,lon,pos_kind,pos_at_ms,pos_source,own_lat,own_lon,own_kind,own_at_ms,own_source,frame,evidence,first_ms,last_ms";

    private readonly SqliteDb _db;
    public static string PathFor(string stationDbPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stationDbPath)) ?? ".", "records.db");

    public RecordStore(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _db = SqliteDb.Open(path); _db.Script(Schema);
    }

    public void Begin() => _db.Execute("BEGIN IMMEDIATE");
    public void Commit() => _db.Execute("COMMIT");
    public void Rollback() { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } }

    public long Mark(string key) => long.TryParse(_db.Query("SELECT value FROM meta WHERE key=?", key) is { Count: > 0 } r ? r[0][0] as string : null, out var v) ? v : 0;
    public void SetMark(string key, long value) => _db.Execute("INSERT INTO meta(key,value) VALUES(?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public void Offer(CoverageRecord n)
    {
        var old = _db.Query("SELECT " + Cols + " FROM records WHERE kind=? AND call=?", n.Kind, n.Call).Select(Row).FirstOrDefault();
        var keep = n;
        if (old != null)
        {
            bool better = n.Km > old.Km + 0.001 || (Math.Abs(n.Km - old.Km) <= 0.001 && Quality(n) > Quality(old));
            keep = (better ? n : old) with { FirstMs = Math.Min(old.FirstMs, n.FirstMs), LastMs = Math.Max(old.LastMs, n.LastMs) };
            if (keep == old) return;
        }
        _db.Execute("INSERT OR REPLACE INTO records(" + Cols + ") VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", keep.Kind, keep.Call, keep.Km, keep.AtMs, keep.Lat, keep.Lon, keep.PosKind, keep.PosAtMs, keep.PosSource,
            keep.OwnLat, keep.OwnLon, keep.OwnKind, keep.OwnAtMs, keep.OwnSource, keep.Frame, keep.Evidence, keep.FirstMs, keep.LastMs);
    }

    private static int Quality(CoverageRecord r) => Math.Min(Position.ReceiverFix.Rank(r.PosKind), Position.ReceiverFix.Rank(r.OwnKind));

    private static double D(object? o) => Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture);
    private static CoverageRecord Row(object?[] r) => new((string)r[0]!, (string)r[1]!, D(r[2]), (long)r[3]!, D(r[4]), D(r[5]), (string)r[6]!, (long)r[7]!, (string)r[8]!, D(r[9]), D(r[10]), (string)r[11]!, (long)r[12]!, (string)r[13]!, (string)r[14]!, (string)r[15]!, (long)r[16]!, (long)r[17]!);

    public List<CoverageRecord> All() => _db.Query("SELECT " + Cols + " FROM records ORDER BY km DESC, call").Select(Row).ToList();

    /// <summary>Lectura de solo consulta para la interfaz; vacio si todavia no hay base.</summary>
    public static List<CoverageRecord> Read(string path)
    {
        try { if (!File.Exists(path)) return new(); using var db = SqliteDb.Open(path, readOnly: true); return db.Query("SELECT " + Cols + " FROM records ORDER BY km DESC, call").Select(Row).ToList(); }
        catch (SqliteException) { return new(); }
    }

    public void Dispose() => _db.Dispose();
}

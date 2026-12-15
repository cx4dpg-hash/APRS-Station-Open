using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.Engine;

namespace AprsStation.Core.Storage;

/// <summary>Retencion y limites del almacenamiento (todo configurable). Los datos mas viejos que cada plazo se borran; si el tamano EN USO supera <see cref="MaxBytes"/> se borran primero las recepciones mas
/// antiguas y despues los eventos mas antiguos. Los mensajes y las estaciones solo se borran por plazo.</summary>
public sealed record StoreOptions
{
    public int RetainPacketDays { get; init; } = 30;
    public int RetainEventDays { get; init; } = 90;
    public int RetainMessageDays { get; init; } = 365;
    public int RetainStationDays { get; init; } = 365;
    public int RetainStatsDays { get; init; } = 730;
    public long MaxBytes { get; init; } = 256L * 1024 * 1024;
    /// <summary>Recepciones iguales (origen, destino, informacion; la ruta no cuenta) dentro de esta ventana son UN paquete logico con varias recepciones (como en la ingesta de produccion).</summary>
    public int PacketWindowSeconds { get; init; } = 30;
    /// <summary>Agrupacion de escrituras: una transaccion cada FlushInterval o MaxBatch elementos.</summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(2);
    public int MaxBatch { get; init; } = 500;
    public int QueueLimit { get; init; } = 20000;
    public TimeSpan PruneInterval { get; init; } = TimeSpan.FromMinutes(10);
    public int MaxEventTextLength { get; init; } = 500;

    public const string FileName = "retention.json";
    /// <summary>Politica configurable (Configuracion › Almacenamiento): <c>retention.json</c> en la carpeta de datos con <c>packetDays</c>, <c>eventDays</c> y <c>maxMb</c>. Sin archivo, o con valores fuera de rango, se usan los valores de siempre (30 dias de paquetes,
    /// 90 de eventos, 256 MB). El archivo solo lo escribe el operador desde la aplicacion tras confirmar el alcance de una reduccion.</summary>
    public static StoreOptions FromDataDir(string dataDir)
    {
        var o = new StoreOptions();
        try
        {
            string f = System.IO.Path.Combine(dataDir, FileName); if (!File.Exists(f)) return o;
            using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f)); var r = d.RootElement;
            int Pick(string n, int cur, int lo, int hi) => r.TryGetProperty(n, out var v) && v.TryGetInt32(out int x) && x >= lo && x <= hi ? x : cur;
            return o with { RetainPacketDays = Pick("packetDays", o.RetainPacketDays, 1, 3650), RetainEventDays = Pick("eventDays", o.RetainEventDays, 1, 3650), MaxBytes = Pick("maxMb", (int)(o.MaxBytes >> 20), 16, 65536) * 1024L * 1024L };
        }
        catch (Exception) { return o; }
    }

    public static void Save(string dataDir, int packetDays, int eventDays, int maxMb)
    {
        Directory.CreateDirectory(dataDir); File.WriteAllText(System.IO.Path.Combine(dataDir, FileName), System.Text.Json.JsonSerializer.Serialize(new { packetDays, eventDays, maxMb }));
    }
}

/// <summary><see cref="Decoder"/>: quien decodifico la recepcion RF («Dire Wolf · canal 0.3», «TNC KISS»); null = no aplica o no se conoce.</summary>
public sealed record RxRecord(long AtMs, string Medium, string Source, string Dest, string Path, byte[] Info, bool Exact, string? AudioLevel = null, string? Decoder = null);
public sealed record MessageRecord(string Id, string Direction, string Peer, string Text, string? MsgNo, string Transport, long CreatedMs, long UpdatedMs, string? State, int Attempts, string Detail, string Own = "");
public sealed record EventRecord(long AtMs, string Kind, string Detail);

public sealed class StoreBatch
{
    public List<RxRecord> Rx { get; } = new();
    /// <summary>Recorrido RF→APRS-IS: la ultima instantanea de cada (run, seq) del lote.</summary>
    public Dictionary<(long Run, long Seq), GateEntry> Gate { get; } = new();
    public Dictionary<string, MessageRecord> Messages { get; } = new();
    public List<EventRecord> Events { get; } = new();
    public Dictionary<(string Day, string Key), long> Stats { get; } = new();
    /// <summary>Hechos del historial de TX (se fusionan por operacion en el almacen).</summary>
    public List<AprsStation.Core.Tx.TxActivityEvent> Tx { get; } = new();
    public int Count => Rx.Count + Gate.Count + Messages.Count + Events.Count + Stats.Count + Tx.Count;
    public void Stat(long atMs, string key, long n = 1) { var k = (StationStore.Day(atMs), key); Stats[k] = Stats.GetValueOrDefault(k) + n; }
}

public sealed record PacketRow(long Id, string Source, string Dest, byte[] Info, long FirstMs, long LastMs, int Receptions, int RfReceptions, int IsReceptions)
{
    public DateTimeOffset FirstUtc => DateTimeOffset.FromUnixTimeMilliseconds(FirstMs);
    public DateTimeOffset LastUtc => DateTimeOffset.FromUnixTimeMilliseconds(LastMs);
    public string InfoLatin1 => Encoding.Latin1.GetString(Info);
}
public sealed record ReceptionRow(long Id, long PacketId, long AtMs, string Medium, string Path, int? Hops, bool Exact, string? AudioLevel, string? Decoder = null) { public DateTimeOffset AtUtc => DateTimeOffset.FromUnixTimeMilliseconds(AtMs); }
public sealed record StationRow(string Callsign, long FirstMs, long LastMs, string LastMedium, string LastPath, long LastPacketId, int Packets, int Receptions, int RfReceptions, int IsReceptions)
{ public DateTimeOffset LastUtc => DateTimeOffset.FromUnixTimeMilliseconds(LastMs); }
public sealed record MessageRow(string Id, string Direction, string Peer, string Text, string? MsgNo, string Transport, long CreatedMs, long UpdatedMs, string? State, int Attempts, string Detail, string Own = "")
{ public DateTimeOffset CreatedUtc => DateTimeOffset.FromUnixTimeMilliseconds(CreatedMs); }
public sealed record EventRow(long Id, long AtMs, string Kind, string Detail) { public DateTimeOffset AtUtc => DateTimeOffset.FromUnixTimeMilliseconds(AtMs); }
public sealed record StatRow(string Day, string Key, long Value);
public sealed record StoreInfo(string Path, long UsedBytes, long FileBytes, long Packets, long Receptions, long Stations, long Messages, long Events, int SchemaVersion, int SqliteVersion, bool PreviousShutdownClean);
public sealed record PruneResult(long Receptions, long Packets, long Stations, long Messages, long Events, long Stats, long CapReceptions, long CapEvents);

/// <summary>Almacenamiento persistente (SQLite, WAL) de paquetes recibidos, estaciones, mensajes, eventos y estadisticas. Reutiliza el modelo de la ingesta de produccion (<c>packets</c> logicos por huella SHA-256 de
/// origen+destino+informacion en una ventana; <c>receptions</c>; <c>stations</c>; <c>events</c>; <c>user_version</c>) sin tocar su base: esta es otra (<c>station.db</c> en la carpeta de datos de la aplicacion).
/// <b>Nunca guarda</b> autorizaciones de TX, perfiles, credenciales ni secretos: solo trafico, mensajes, eventos y contadores. Fechas: milisegundos UTC (Unix). No es un componente en tiempo real: la recepcion
/// escribe a traves de <see cref="StoreRecorder"/> (cola acotada, un hilo, errores contenidos).</summary>
public sealed partial class StationStore : IDisposable
{
    public const int SchemaVersion = 3;
    private const int MinSqlite = 3024000;          // «ON CONFLICT DO UPDATE»
    private static readonly Regex StateKey = new("^[a-z][a-z0-9_]{0,31}$", RegexOptions.Compiled);
    private static readonly string[] ForbiddenState = { "tx", "auth", "secret", "pass", "token", "cred", "key" };

    private const string Schema = @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE packets(id INTEGER PRIMARY KEY, packet_key TEXT NOT NULL, source TEXT NOT NULL, dest TEXT NOT NULL, info BLOB NOT NULL, first_ms INTEGER NOT NULL, last_ms INTEGER NOT NULL,
  receptions INTEGER NOT NULL, rf_receptions INTEGER NOT NULL, is_receptions INTEGER NOT NULL);
CREATE INDEX packets_source ON packets(source, last_ms);
CREATE INDEX packets_last ON packets(last_ms);
CREATE TABLE receptions(id INTEGER PRIMARY KEY, packet_id INTEGER NOT NULL REFERENCES packets(id), at_ms INTEGER NOT NULL, medium TEXT NOT NULL CHECK(medium IN ('RF','IS')),
  path TEXT NOT NULL, hops INTEGER, exact INTEGER NOT NULL, audio_level TEXT);
CREATE INDEX receptions_packet ON receptions(packet_id);
CREATE INDEX receptions_at ON receptions(at_ms);
CREATE TABLE stations(callsign TEXT PRIMARY KEY, first_ms INTEGER NOT NULL, last_ms INTEGER NOT NULL, last_medium TEXT NOT NULL, last_path TEXT NOT NULL, last_packet_id INTEGER NOT NULL,
  packets INTEGER NOT NULL, receptions INTEGER NOT NULL, rf_receptions INTEGER NOT NULL, is_receptions INTEGER NOT NULL);
CREATE INDEX stations_last ON stations(last_ms);
CREATE TABLE messages(id TEXT PRIMARY KEY, direction TEXT NOT NULL CHECK(direction IN ('IN','OUT')), peer TEXT NOT NULL, text TEXT NOT NULL, msgno TEXT,
  transport TEXT NOT NULL CHECK(transport IN ('RF','IS')), created_ms INTEGER NOT NULL, updated_ms INTEGER NOT NULL, state TEXT, attempts INTEGER NOT NULL, detail TEXT NOT NULL, own TEXT NOT NULL DEFAULT '');
CREATE INDEX messages_peer ON messages(peer, created_ms);
CREATE INDEX messages_created ON messages(created_ms);
CREATE TABLE events(id INTEGER PRIMARY KEY, at_ms INTEGER NOT NULL, kind TEXT NOT NULL, detail TEXT NOT NULL);
CREATE INDEX events_at ON events(at_ms);
CREATE INDEX events_kind ON events(kind, at_ms);
CREATE TABLE stats(day TEXT NOT NULL, key TEXT NOT NULL, value INTEGER NOT NULL, PRIMARY KEY(day, key)) WITHOUT ROWID;
" + GateSchema + TxLogSql.Schema;

    /// <summary>Esquema v2: trazabilidad del reenvio RF→APRS-IS. UNA fila por recepcion evaluada (run+seq la identifican; una nueva instantanea de la misma recepcion actualiza su fila), enlazada al paquete unico por
    /// <c>packet_id</c> SIN copiar su informacion. Sin clave foranea a proposito: la retencion de recepciones/paquetes no debe quedar bloqueada por estas filas.</summary>
    private const string GateSchema = @"
CREATE TABLE gate_log(id INTEGER PRIMARY KEY, run INTEGER NOT NULL, seq INTEGER NOT NULL, packet_id INTEGER, rx_ms INTEGER NOT NULL, source TEXT NOT NULL, route TEXT NOT NULL,
  stage TEXT NOT NULL CHECK(stage IN ('rejected','duplicate','queued','written','notwritten','undetermined')), reason TEXT NOT NULL, queued_ms INTEGER, written_ms INTEGER, ended_ms INTEGER);
CREATE UNIQUE INDEX gate_log_key ON gate_log(run, seq);
CREATE INDEX gate_log_rx ON gate_log(rx_ms);
CREATE INDEX gate_log_packet ON gate_log(packet_id);
";

    private readonly SqliteDb _db; private readonly object _lk = new(); private readonly StoreOptions _o;
    private readonly Dictionary<string, (long id, long firstMs, long lastMs, long directMs)> _win = new();
    public string Path { get; }
    public bool PreviousShutdownClean { get; }

    private StationStore(SqliteDb db, string path, StoreOptions o, bool prevClean) { _db = db; Path = path; _o = o; PreviousShutdownClean = prevClean; }

    public static string Day(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static StationStore Open(string path, StoreOptions? options = null)
    {
        var o = options ?? StoreOptions.FromDataDir(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var db = SqliteDb.Open(path);
        try
        {
            if (SqliteDb.LibraryVersion < MinSqlite) throw new SqliteException(-1, "winsqlite3 demasiado antigua: " + SqliteDb.LibraryVersion);
            int ver = (int)(db.ScalarLong("PRAGMA user_version") ?? 0);
            if (ver == 0) db.Execute("PRAGMA auto_vacuum=2");                                   // INCREMENTAL: antes de crear tablas (permite devolver espacio al borrar)
            db.Query("PRAGMA journal_mode=WAL");
            db.Execute("PRAGMA synchronous=NORMAL");                                              // con WAL: sin corrupcion; ante un corte de luz solo pueden perderse las ultimas transacciones
            db.Execute("PRAGMA foreign_keys=ON");
            bool prevClean = true;
            if (ver == 0)
            {
                db.Execute("BEGIN IMMEDIATE");
                try { db.Script(Schema); db.Execute("INSERT INTO meta VALUES('schema_version', ?)", SchemaVersion.ToString()); db.Execute("PRAGMA user_version=" + SchemaVersion); db.Execute("COMMIT"); }
                catch { try { db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
            }
            else if (ver != SchemaVersion && ver != 1 && ver != 2) throw new SqliteException(-2, $"version de esquema {ver} no soportada (esperada {SchemaVersion})");
            else
            {
                prevClean = db.Query("SELECT value FROM meta WHERE key='clean_shutdown'") is { Count: > 0 } r && (r[0][0] as string) == "1";
                if (ver == 1)                                                                    // migracion v1 → v2: solo se AÑADE la tabla de trazabilidad; nada existente se toca
                {
                    db.Execute("BEGIN IMMEDIATE");
                    try { db.Script(GateSchema); db.Execute("UPDATE meta SET value=? WHERE key='schema_version'", SchemaVersion.ToString()); db.Execute("PRAGMA user_version=" + SchemaVersion); db.Execute("COMMIT"); }
                    catch { try { db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
                }
                if (ver < 3)                                                                     // migracion v2 → v3: solo se AÑADE la tabla del historial de TX; nada existente se toca
                {
                    db.Execute("BEGIN IMMEDIATE");
                    try { db.Script(TxLogSql.Schema); db.Execute("UPDATE meta SET value=? WHERE key='schema_version'", SchemaVersion.ToString()); db.Execute("PRAGMA user_version=" + SchemaVersion); db.Execute("COMMIT"); }
                    catch { try { db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
                }
                db.Execute("UPDATE gate_log SET stage='undetermined', reason='la aplicación se cerró con el paquete en cola: no se sabe si llegó a escribirse' WHERE stage='queued'");     // de una ejecucion anterior: no se supone nada
            }
            TxLogSql.EnsureDigiTable(db); TxLogSql.View(db);                                  // retransmisiones aparte del historial que leen las versiones anteriores
            EnsureOwnColumn(db);                                                             // Encargo 03: identidad local de cada mensaje. Solo se AÑADE una columna (user_version no cambia: una version anterior sigue abriendo la base)
            EnsureDecoderColumn(db);                                                          // decodificador de cada recepcion RF: solo se AÑADE una columna (user_version no cambia)
            var s = new StationStore(db, path, o, prevClean);
            s.SetMetaRaw("clean_shutdown", "0"); s.SetMetaRaw("last_start_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            return s;
        }
        catch { db.Dispose(); throw; }
    }

    /// <summary>Añade <c>messages.own</c> si falta. Los mensajes anteriores quedan con «» (identidad local no determinada): no se infiere ni se reescribe nada.</summary>
    internal static void EnsureOwnColumn(SqliteDb db)
    {
        if ((db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('messages') WHERE name='own'") ?? 0) > 0) return;
        db.Execute("ALTER TABLE messages ADD COLUMN own TEXT NOT NULL DEFAULT ''");
    }

    /// <summary>Añade <c>receptions.decoder</c> si falta. Las recepciones anteriores quedan en null (no se conoce): no se infiere ni se reescribe nada.</summary>
    internal static void EnsureDecoderColumn(SqliteDb db)
    {
        if ((db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('receptions') WHERE name='decoder'") ?? 0) > 0) return;
        db.Execute("ALTER TABLE receptions ADD COLUMN decoder TEXT");
    }

    private void SetMetaRaw(string key, string value) { lock (_lk) _db.Execute("INSERT INTO meta(key,value) VALUES(?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value); }

    /// <summary>Estado operativo NO sensible. Se rechazan nombres que sugieran TX, autorizacion, secretos o credenciales: esos datos jamas se guardan.</summary>
    public void SetState(string key, string value)
    {
        if (!StateKey.IsMatch(key ?? "") || ForbiddenState.Any(f => key!.Contains(f))) throw new ArgumentException("Nombre de estado no permitido (nunca se guardan TX, autorizaciones ni secretos): " + key);
        SetMetaRaw("st_" + key, value ?? "");
    }
    public string? GetState(string key) { lock (_lk) return _db.Query("SELECT value FROM meta WHERE key=?", "st_" + key) is { Count: > 0 } r ? r[0][0] as string : null; }

    // ------------------------------------------------------------------ escritura (una transaccion por lote)
    public void Apply(StoreBatch b)
    {
        if (b.Count == 0) return;
        lock (_lk)
        {
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var r in b.Rx) InsertRx(r);
                foreach (var g in b.Gate.Values.OrderBy(x => x.Run).ThenBy(x => x.Seq)) UpsertGate(g);          // despues de los paquetes: el paquete de esta recepcion ya existe
                foreach (var m in b.Messages.Values)
                    _db.Execute("INSERT INTO messages(id,direction,peer,text,msgno,transport,created_ms,updated_ms,state,attempts,detail,own) VALUES(?,?,?,?,?,?,?,?,?,?,?,?) " +
                                "ON CONFLICT(id) DO UPDATE SET updated_ms=excluded.updated_ms, state=excluded.state, attempts=excluded.attempts, detail=excluded.detail, msgno=excluded.msgno, own=CASE WHEN messages.own='' THEN excluded.own ELSE messages.own END",
                                m.Id, m.Direction, m.Peer, m.Text, m.MsgNo, m.Transport, m.CreatedMs, m.UpdatedMs, m.State, m.Attempts, m.Detail, m.Own);
                foreach (var tx in b.Tx) UpsertTx(tx);
                foreach (var e in b.Events) _db.Execute("INSERT INTO events(at_ms,kind,detail) VALUES(?,?,?)", e.AtMs, e.Kind, Cut(e.Detail, e.Kind == AprsStation.Core.Reporting.PskLogEntry.Kind ? AprsStation.Core.Reporting.PskLogEntry.MaxStoredLength : _o.MaxEventTextLength));
                foreach (var s in b.Stats) _db.Execute("INSERT INTO stats(day,key,value) VALUES(?,?,?) ON CONFLICT(day,key) DO UPDATE SET value=value+excluded.value", s.Key.Day, s.Key.Key, s.Value);
                _db.Execute("COMMIT");
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } _win.Clear(); throw; }
        }
    }

    private static string Cut(string s, int n) => s.Length <= n ? s : s.Substring(0, n);

    private void InsertRx(RxRecord r)
    {
        var src = r.Source.ToUpperInvariant(); var dst = r.Dest.ToUpperInvariant(); bool rf = r.Medium == "RF";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(src + "\0" + dst + "\0").Concat(r.Info).ToArray()));
        long window = _o.PacketWindowSeconds * 1000L; long pid; bool isNew;
        // Una transmision solo puede oirse DIRECTA una vez: otra recepcion RF directa separada por mas de 1,5 s es otra transmision aunque el contenido sea identico. La ventana se cuenta desde la PRIMERA recepcion (no se encadena).
        bool direct = rf && AprsStation.Core.Position.RfRoute.Parse(r.Path).Kind == AprsStation.Core.Position.RouteKind.Direct;
        bool known = _win.TryGetValue(key, out var w) && Math.Abs(r.AtMs - w.firstMs) <= window && !(direct && w.directMs >= 0 && Math.Abs(r.AtMs - w.directMs) > 1500);
        if (known)
        {
            pid = w.id; isNew = false;
            _db.Execute("UPDATE packets SET first_ms=min(first_ms,?), last_ms=max(last_ms,?), receptions=receptions+1, rf_receptions=rf_receptions+?, is_receptions=is_receptions+? WHERE id=?", r.AtMs, r.AtMs, rf ? 1 : 0, rf ? 0 : 1, pid);
        }
        else
        {
            isNew = true;
            _db.Execute("INSERT INTO packets(packet_key,source,dest,info,first_ms,last_ms,receptions,rf_receptions,is_receptions) VALUES(?,?,?,?,?,?,1,?,?)", key, src, dst, r.Info, r.AtMs, r.AtMs, rf ? 1 : 0, rf ? 0 : 1);
            pid = _db.ScalarLong("SELECT last_insert_rowid()") ?? 0;
        }
        _win[key] = known ? (pid, Math.Min(w.firstMs, r.AtMs), Math.Max(w.lastMs, r.AtMs), w.directMs >= 0 ? w.directMs : direct ? r.AtMs : -1) : (pid, r.AtMs, r.AtMs, direct ? r.AtMs : -1);
        if (_win.Count > 4096) foreach (var k in _win.Where(x => r.AtMs - x.Value.lastMs > window).Select(x => x.Key).ToList()) _win.Remove(k);
        int? hops = null;
        if (rf) { var parts = r.Path.Length == 0 ? Array.Empty<string>() : r.Path.Split(','); int last = Array.FindLastIndex(parts, p => p.EndsWith('*')); hops = last + 1; }
        _db.Execute("INSERT INTO receptions(packet_id,at_ms,medium,path,hops,exact,audio_level,decoder) VALUES(?,?,?,?,?,?,?,?)", pid, r.AtMs, r.Medium, r.Path, hops, r.Exact, r.AudioLevel, r.Decoder);
        _db.Execute("INSERT INTO stations(callsign,first_ms,last_ms,last_medium,last_path,last_packet_id,packets,receptions,rf_receptions,is_receptions) VALUES(?,?,?,?,?,?,?,1,?,?) " +
                    "ON CONFLICT(callsign) DO UPDATE SET first_ms=min(first_ms,excluded.first_ms), last_ms=max(last_ms,excluded.last_ms), last_medium=CASE WHEN excluded.last_ms>=last_ms THEN excluded.last_medium ELSE last_medium END, " +
                    "last_path=CASE WHEN excluded.last_ms>=last_ms THEN excluded.last_path ELSE last_path END, last_packet_id=CASE WHEN excluded.last_ms>=last_ms THEN excluded.last_packet_id ELSE last_packet_id END, " +
                    "packets=packets+excluded.packets, receptions=receptions+1, rf_receptions=rf_receptions+excluded.rf_receptions, is_receptions=is_receptions+excluded.is_receptions",
                    src, r.AtMs, r.AtMs, r.Medium, r.Path, pid, isNew ? 1 : 0, rf ? 1 : 0, rf ? 0 : 1);
    }

    /// <summary>Inserta o actualiza (por run+seq) el recorrido de una recepcion. El paquete se enlaza una sola vez, con la misma huella que usa <see cref="InsertRx"/>; si no se encuentra queda sin enlace (no se inventa).</summary>
    private void UpsertGate(GateEntry g)
    {
        var ex = _db.Query("SELECT packet_id FROM gate_log WHERE run=? AND seq=?", g.Run, g.Seq); bool exists = ex.Count > 0; long? pid = exists ? ex[0][0] as long? : null;
        if (pid == null) pid = FindPacket(g);
        var stage = GateText.Name(g.Stage);
        if (exists)
            _db.Execute("UPDATE gate_log SET packet_id=COALESCE(packet_id,?), stage=?, reason=?, queued_ms=?, written_ms=?, ended_ms=? WHERE run=? AND seq=?", pid, stage, Cut(g.Reason, 300), g.QueuedMs, g.WrittenMs, g.EndedMs, g.Run, g.Seq);
        else
            _db.Execute("INSERT INTO gate_log(run,seq,packet_id,rx_ms,source,route,stage,reason,queued_ms,written_ms,ended_ms) VALUES(?,?,?,?,?,?,?,?,?,?,?)", g.Run, g.Seq, pid, g.RfMs, g.Source.ToUpperInvariant(), Cut(g.Route, 200), stage, Cut(g.Reason, 300), g.QueuedMs, g.WrittenMs, g.EndedMs);
    }

    private long? FindPacket(GateEntry g)
    {
        var src = g.Source.ToUpperInvariant(); var dst = g.Dest.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(src + "\0" + dst + "\0").Concat(g.Info).ToArray())); long window = _o.PacketWindowSeconds * 1000L;
        var exact = _db.Query("SELECT p.id FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.at_ms=? AND r.medium='RF' AND p.packet_key=? ORDER BY r.id DESC LIMIT 1", g.RfMs, key);      // la recepcion exacta que se evaluo
        if (exact.Count > 0) return exact[0][0] as long?;
        if (_win.TryGetValue(key, out var w) && g.RfMs - w.lastMs <= window && g.RfMs >= w.lastMs - window) return w.id;
        var r = _db.Query("SELECT id FROM packets WHERE source=? AND last_ms>=? AND last_ms<=? AND packet_key=? ORDER BY last_ms DESC LIMIT 1", src, g.RfMs - window - 60000, g.RfMs + window + 60000, key);       // indice packets(source,last_ms)
        return r.Count > 0 ? r[0][0] as long? : null;
    }

    public List<GateRow> GateRecent(long sinceMs, int limit = 500) { lock (_lk) return GateQueries.Recent(_db, sinceMs, limit); }
    public List<GateRow> GateForPacket(long packetId) { lock (_lk) return GateQueries.ForPacket(_db, packetId); }
    public GatePersisted GateTotals(long sinceMs) { lock (_lk) return GateQueries.Totals(_db, sinceMs); }

    // ------------------------------------------------------------------ consultas (indices: packets(source,last_ms), packets(last_ms), receptions(packet_id), messages(peer,created_ms), events(kind,at_ms))
    private static PacketRow P(object?[] r) => new((long)r[0]!, (string)r[1]!, (string)r[2]!, (byte[])r[3]!, (long)r[4]!, (long)r[5]!, (int)(long)r[6]!, (int)(long)r[7]!, (int)(long)r[8]!);
    private const string PCols = "id,source,dest,info,first_ms,last_ms,receptions,rf_receptions,is_receptions";

    /// <summary>Paquetes logicos, del mas reciente al mas antiguo. <paramref name="medium"/> "RF" o "IS" = con al menos una recepcion por ese medio.</summary>
    public List<PacketRow> Packets(string? source = null, string? medium = null, long? sinceMs = null, long? untilMs = null, int limit = 100, int offset = 0)
    {
        var sql = new StringBuilder("SELECT " + PCols + " FROM packets WHERE 1=1"); var a = new List<object?>();
        if (source != null) { sql.Append(" AND source=?"); a.Add(source.ToUpperInvariant()); }
        if (medium == "RF") sql.Append(" AND rf_receptions>0"); else if (medium == "IS") sql.Append(" AND is_receptions>0");
        if (sinceMs != null) { sql.Append(" AND last_ms>=?"); a.Add(sinceMs); }
        if (untilMs != null) { sql.Append(" AND last_ms<?"); a.Add(untilMs); }
        sql.Append(" ORDER BY last_ms DESC, id DESC LIMIT ? OFFSET ?"); a.Add(Math.Clamp(limit, 1, 1000)); a.Add(Math.Max(0, offset));
        lock (_lk) return _db.Query(sql.ToString(), a.ToArray()).Select(P).ToList();
    }

    public PacketRow? Packet(long id) { lock (_lk) return _db.Query("SELECT " + PCols + " FROM packets WHERE id=?", id).Select(P).FirstOrDefault(); }

    public List<ReceptionRow> Receptions(long packetId)
    { lock (_lk) return _db.Query("SELECT id,packet_id,at_ms,medium,path,hops,exact,audio_level,decoder FROM receptions WHERE packet_id=? ORDER BY at_ms,id", packetId).Select(r => new ReceptionRow((long)r[0]!, (long)r[1]!, (long)r[2]!, (string)r[3]!, (string)r[4]!, r[5] is long h ? (int)h : null, (long)r[6]! != 0, r[7] as string, r[8] as string)).ToList(); }

    private static StationRow S(object?[] r) => new((string)r[0]!, (long)r[1]!, (long)r[2]!, (string)r[3]!, (string)r[4]!, (long)r[5]!, (int)(long)r[6]!, (int)(long)r[7]!, (int)(long)r[8]!, (int)(long)r[9]!);
    private const string SCols = "callsign,first_ms,last_ms,last_medium,last_path,last_packet_id,packets,receptions,rf_receptions,is_receptions";
    public StationRow? Station(string callsign) { lock (_lk) return _db.Query("SELECT " + SCols + " FROM stations WHERE callsign=?", callsign.ToUpperInvariant()).Select(S).FirstOrDefault(); }
    public List<StationRow> Stations(int limit = 100, long? sinceMs = null)
    { lock (_lk) return _db.Query("SELECT " + SCols + " FROM stations WHERE last_ms>=? ORDER BY last_ms DESC LIMIT ?", sinceMs ?? 0L, Math.Clamp(limit, 1, 1000)).Select(S).ToList(); }

    private static MessageRow M(object?[] r) => new((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!, r[4] as string, (string)r[5]!, (long)r[6]!, (long)r[7]!, r[8] as string, (int)(long)r[9]!, (string)r[10]!, r.Length > 11 ? (r[11] as string ?? "") : "");
    private const string MCols = "id,direction,peer,text,msgno,transport,created_ms,updated_ms,state,attempts,detail,own";
    /// <summary>Conversacion con una estacion, en orden cronologico (los ultimos <paramref name="limit"/>).</summary>
    public List<MessageRow> Conversation(string peer, int limit = 200)
    { lock (_lk) { var l = _db.Query("SELECT " + MCols + " FROM messages WHERE peer=? ORDER BY created_ms DESC, rowid DESC LIMIT ?", peer.ToUpperInvariant(), Math.Clamp(limit, 1, 5000)).Select(M).ToList(); l.Reverse(); return l; } }
    public List<MessageRow> Messages(long? sinceMs = null, int limit = 200)
    { lock (_lk) { var l = _db.Query("SELECT " + MCols + " FROM messages WHERE created_ms>=? ORDER BY created_ms DESC, rowid DESC LIMIT ?", sinceMs ?? 0L, Math.Clamp(limit, 1, 5000)).Select(M).ToList(); l.Reverse(); return l; } }

    public List<EventRow> Events(string? kind = null, long? sinceMs = null, int limit = 200)
    {
        var sql = "SELECT id,at_ms,kind,detail FROM events WHERE at_ms>=?" + (kind != null ? " AND kind=?" : "") + " ORDER BY at_ms DESC, id DESC LIMIT ?";
        var a = new List<object?> { sinceMs ?? 0L }; if (kind != null) a.Add(kind); a.Add(Math.Clamp(limit, 1, 5000));
        lock (_lk) return _db.Query(sql, a.ToArray()).Select(r => new EventRow((long)r[0]!, (long)r[1]!, (string)r[2]!, (string)r[3]!)).ToList();
    }

    public List<StatRow> Stats(string fromDay, string toDay)
    { lock (_lk) return _db.Query("SELECT day,key,value FROM stats WHERE day>=? AND day<=? ORDER BY day,key", fromDay, toDay).Select(r => new StatRow((string)r[0]!, (string)r[1]!, (long)r[2]!)).ToList(); }
    public long StatTotal(string key) { lock (_lk) return _db.ScalarLong("SELECT COALESCE(SUM(value),0) FROM stats WHERE key=?", key) ?? 0; }

    public long UsedBytes() { lock (_lk) return UsedBytesLocked(); }
    private long UsedBytesLocked() => ((_db.ScalarLong("PRAGMA page_count") ?? 0) - (_db.ScalarLong("PRAGMA freelist_count") ?? 0)) * (_db.ScalarLong("PRAGMA page_size") ?? 4096);

    public StoreInfo Info()
    {
        lock (_lk)
        {
            long F(string t) => _db.ScalarLong("SELECT COUNT(*) FROM " + t) ?? 0;
            long file = 0; try { file = new FileInfo(Path).Length; } catch (IOException) { }
            return new StoreInfo(Path, UsedBytesLocked(), file, F("packets"), F("receptions"), F("stations"), F("messages"), F("events"), SchemaVersion, SqliteDb.LibraryVersion, PreviousShutdownClean);
        }
    }

    // ------------------------------------------------------------------ retencion
    public PruneResult Prune(DateTimeOffset now)
    {
        long Cut(int days) => now.AddDays(-days).ToUnixTimeMilliseconds();
        long Chunked(string table, string col, long cutoff)
        {
            long total = 0, n;
            do { lock (_lk) n = _db.Execute($"DELETE FROM {table} WHERE id IN (SELECT id FROM {table} WHERE {col}<? ORDER BY id LIMIT 5000)", cutoff); total += n; } while (n >= 5000);
            return total;
        }
        Chunked("gate_log", "rx_ms", Cut(_o.RetainPacketDays));                                    // la trazabilidad se conserva tanto como los paquetes
        long rx = Chunked("receptions", "at_ms", Cut(_o.RetainPacketDays)), pk, ev = Chunked("events", "at_ms", Cut(_o.RetainEventDays)), st, ms, sx;
        lock (_lk)
        {
            pk = _db.Execute("DELETE FROM packets WHERE last_ms<? AND NOT EXISTS (SELECT 1 FROM receptions r WHERE r.packet_id=packets.id)", Cut(_o.RetainPacketDays));
            st = _db.Execute("DELETE FROM stations WHERE last_ms<?", Cut(_o.RetainStationDays));
            ms = _db.Execute("DELETE FROM messages WHERE updated_ms<?", Cut(_o.RetainMessageDays));
            sx = _db.Execute("DELETE FROM stats WHERE day<?", Day(Cut(_o.RetainStatsDays)));
            _win.Clear();
        }
        long capRx = 0, capEv = 0;
        for (int i = 0; i < 60; i++)
        {
            lock (_lk)
            {
                _db.Execute("PRAGMA incremental_vacuum");
                if (UsedBytesLocked() <= _o.MaxBytes) break;
                long total = _db.ScalarLong("SELECT COUNT(*) FROM receptions") ?? 0;
                if (total > 0)
                {
                    long chunk = Math.Max(500, total / 10);
                    capRx += _db.Execute("DELETE FROM receptions WHERE id IN (SELECT id FROM receptions ORDER BY id LIMIT ?)", chunk);
                    pk += _db.Execute("DELETE FROM packets WHERE NOT EXISTS (SELECT 1 FROM receptions r WHERE r.packet_id=packets.id)");
                    _db.Execute("DELETE FROM gate_log WHERE packet_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM packets p WHERE p.id=gate_log.packet_id)");
                }
                else
                {
                    long ne = _db.ScalarLong("SELECT COUNT(*) FROM events") ?? 0; if (ne == 0) break;
                    capEv += _db.Execute("DELETE FROM events WHERE id IN (SELECT id FROM events ORDER BY id LIMIT ?)", Math.Max(500, ne / 10));
                }
            }
        }
        lock (_lk) { _db.Execute("PRAGMA incremental_vacuum"); _db.Query("PRAGMA wal_checkpoint(PASSIVE)"); }
        return new PruneResult(rx, pk, st, ms, ev, sx, capRx, capEv);
    }

    public void Dispose()
    {
        lock (_lk)
        {
            try { _db.Execute("INSERT INTO meta(key,value) VALUES('clean_shutdown','1') ON CONFLICT(key) DO UPDATE SET value='1'"); _db.Query("PRAGMA wal_checkpoint(TRUNCATE)"); } catch (SqliteException) { }
            _db.Dispose();
        }
    }
}

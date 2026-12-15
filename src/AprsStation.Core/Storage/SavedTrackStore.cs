using System.Globalization;
using AprsStation.Core.Position;

namespace AprsStation.Core.Storage;

/// <summary>Un recorrido guardado por el usuario («Guardar sin vencimiento»). <see cref="Lat"/>/<see cref="Lon"/> es el ancla en el mapa general: la ULTIMA posicion del tramo.
/// <see cref="RfPoints"/>, <see cref="IsPoints"/> y <see cref="BothPoints"/> cuentan los puntos por procedencia (solo RF, solo APRS-IS, ambos); los que no tienen procedencia conocida no entran en ninguno.</summary>
public sealed record SavedTrack(long Id, string Call, long SavedMs, long StartMs, long EndMs, double Lat, double Lon, int Points, int RfPoints, int IsPoints, int BothPoints, double? MinAltM, double? MaxAltM, string Note)
{
    public DateTime StartUtc => DateTimeOffset.FromUnixTimeMilliseconds(StartMs).UtcDateTime;
    public DateTime EndUtc => DateTimeOffset.FromUnixTimeMilliseconds(EndMs).UtcDateTime;
    public DateTime SavedUtc => DateTimeOffset.FromUnixTimeMilliseconds(SavedMs).UtcDateTime;
}

/// <summary>Recorridos guardados sin vencimiento (<c>guardados.db</c>, junto a la base operativa). Es una base APARTE de <c>station.db</c>: la retencion y la limpieza del historial automatico no la tocan
/// (<see cref="StationStore.Prune"/> solo opera sobre station.db). Un guardado se elimina unicamente de forma manual (<see cref="Delete"/>). Cada punto conserva hora, posicion, altitud si existe, velocidad y
/// rumbo si vinieron, comentario original y PROCEDENCIA (RF, APRS-IS o ambas). Sin WAL: un solo archivo.</summary>
public sealed class SavedTrackStore : IDisposable
{
    public const int SchemaVersion = 5;
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS saved_tracks(id INTEGER PRIMARY KEY, call TEXT NOT NULL, saved_ms INTEGER NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL, lat REAL NOT NULL, lon REAL NOT NULL,
  points INTEGER NOT NULL, rf_points INTEGER NOT NULL, is_points INTEGER NOT NULL, both_points INTEGER NOT NULL, min_alt REAL, max_alt REAL, note TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_saved_tracks_call ON saved_tracks(call, start_ms);
CREATE TABLE IF NOT EXISTS saved_points(track_id INTEGER NOT NULL, seq INTEGER NOT NULL, at_ms INTEGER NOT NULL, lat REAL NOT NULL, lon REAL NOT NULL, alt REAL, speed REAL, course REAL,
  medium TEXT NOT NULL, origin TEXT NOT NULL, comment TEXT NOT NULL, PRIMARY KEY(track_id, seq)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS saved_receivers(track_id INTEGER NOT NULL, call TEXT NOT NULL, lat REAL NOT NULL, lon REAL NOT NULL, pos_kind TEXT NOT NULL, pos_at_ms INTEGER NOT NULL, source TEXT NOT NULL, stored_ms INTEGER NOT NULL,
  PRIMARY KEY(track_id, call)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS external_rx(source TEXT NOT NULL, at_ms INTEGER NOT NULL, dest TEXT NOT NULL, path TEXT NOT NULL, info BLOB NOT NULL, origin TEXT NOT NULL, file TEXT NOT NULL, imported_ms INTEGER NOT NULL,
  PRIMARY KEY(source, at_ms, info)) WITHOUT ROWID;";

    private readonly SqliteDb _db; private readonly object _lk = new();
    public string Path { get; }

    public static string PathFor(string stationDbPath) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(stationDbPath)) ?? ".", "guardados.db");

    public SavedTrackStore(string path)
    {
        Path = path; var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _db = SqliteDb.Open(path); _db.Script(Schema); Migrate();
        _db.Execute("INSERT INTO meta(key,value) VALUES('schema_version',?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", SchemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Esquema 5: <c>saved_receivers</c> conserva la MEJOR posicion de cada receptor del recorrido (con su calidad, fecha y procedencia) para que no dependa del vencimiento del historial; es una tabla APARTE y aditiva: los puntos guardados no se reescriben. Esquema 4: ademas los receptores documentados de cada punto (<c>links</c>, JSON de <see cref="RxLink"/>; vacio en lo guardado antes: se derivan de la ruta y el iGate guardados). Esquema 2: cada punto conserva ademas la RUTA de la recepcion, el primer iGate documentado (con su posicion verificable) y el texto de evidencia de recepcion (RF / APRS-IS). Se agregan columnas a una base del esquema 1 sin tocar sus datos.</summary>
    private void Migrate()
    {
        var have = _db.Query("PRAGMA table_info(saved_points)").Select(r => (string)r[1]!).ToHashSet();
        foreach (var (col, def) in new[] { ("path", "TEXT NOT NULL DEFAULT ''"), ("igate", "TEXT NOT NULL DEFAULT ''"), ("igate_lat", "REAL"), ("igate_lon", "REAL"), ("evidence", "TEXT NOT NULL DEFAULT ''"), ("links", "TEXT NOT NULL DEFAULT ''") })
            if (!have.Contains(col)) _db.Execute("ALTER TABLE saved_points ADD COLUMN " + col + " " + def);
    }

    private static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    private static double D(object? o) => Convert.ToDouble(o, CultureInfo.InvariantCulture);
    private static double? DN(object? o) => o == null ? null : Convert.ToDouble(o, CultureInfo.InvariantCulture);

    /// <summary>Guarda el tramo (al menos 1 punto). El mismo tramo exacto (indicativo, primera y ultima hora, cantidad de puntos) no se duplica: devuelve el guardado que ya existia y
    /// <paramref name="existed"/> = true. Todo se escribe en una sola transaccion: o queda completo o no queda nada.</summary>
    public long Save(string call, IReadOnlyList<TrackSample> samples, string note, DateTime nowUtc, out bool existed)
    {
        existed = false;
        if (string.IsNullOrWhiteSpace(call)) throw new ArgumentException("Falta el indicativo.", nameof(call));
        if (samples == null || samples.Count == 0) throw new ArgumentException("El tramo no tiene posiciones.", nameof(samples));
        call = call.Trim().ToUpperInvariant();
        var pts = samples.OrderBy(s => s.Utc).ToList(); long start = Ms(pts[0].Utc), end = Ms(pts[^1].Utc); var last = pts[^1];
        int rf = pts.Count(p => p.Medium == "RF"), ip = pts.Count(p => p.Medium == "IS"), both = pts.Count(p => p.Medium == "RF+IS");
        var alts = pts.Where(p => p.AltitudeM.HasValue).Select(p => p.AltitudeM!.Value).ToList();
        lock (_lk)
        {
            var dup = _db.Query("SELECT id FROM saved_tracks WHERE call=? AND start_ms=? AND end_ms=? AND points=?", call, start, end, pts.Count);
            if (dup.Count > 0) { existed = true; long did = (long)dup[0][0]!; if (!string.IsNullOrWhiteSpace(note)) _db.Execute("UPDATE saved_tracks SET note=? WHERE id=?", note.Trim(), did); return did; }
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                _db.Execute("INSERT INTO saved_tracks(call,saved_ms,start_ms,end_ms,lat,lon,points,rf_points,is_points,both_points,min_alt,max_alt,note) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?)",
                    call, Ms(nowUtc), start, end, last.Lat, last.Lon, pts.Count, rf, ip, both, alts.Count > 0 ? alts.Min() : null, alts.Count > 0 ? alts.Max() : null, note ?? "");
                long id = _db.ScalarLong("SELECT last_insert_rowid()") ?? 0;
                _db.Execute("DELETE FROM saved_receivers WHERE track_id=?", id);          // restos de un guardado eliminado con una version que no conoce esta tabla (puede reutilizar el id)
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    _db.Execute("INSERT INTO saved_points(track_id,seq,at_ms,lat,lon,alt,speed,course,medium,origin,comment,path,igate,igate_lat,igate_lon,evidence,links) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                        id, i, Ms(p.Utc), p.Lat, p.Lon, p.AltitudeM, p.SpeedKnots, p.CourseDeg, p.Medium ?? "", p.Origin ?? "", p.Comment ?? "", p.Path ?? "", p.Igate ?? "", p.IgateLat, p.IgateLon, p.Evidence ?? "", RxLink.ToJson(p.Links));
                }
                foreach (var r in ReceiverSummary.Of(pts)) if (r.Fix != null) PutReceiver(id, r.Call, r.Fix, Ms(nowUtc), false);
                _db.Execute("COMMIT"); return id;
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
        }
    }

    /// <summary>Guarda la posicion de un receptor SOLO si no habia una o si la nueva es de mejor calidad (<see cref="ReceiverFix.Rank"/>): una posicion historica nunca se reemplaza por una referencia posterior. true si se escribio.</summary>
    private bool PutReceiver(long trackId, string call, ReceiverFix fix, long nowMs, bool lockIt = true)
    {
        call = call.Trim().ToUpperInvariant();
        var cur = _db.Query("SELECT pos_kind,pos_at_ms FROM saved_receivers WHERE track_id=? AND call=?", trackId, call);
        if (cur.Count > 0)
        {
            int old = ReceiverFix.Rank((string)cur[0][0]!); long oldAt = (long)cur[0][1]!;
            if (old > ReceiverFix.Rank(fix.Kind) || (old == ReceiverFix.Rank(fix.Kind) && oldAt >= fix.AtMs)) return false;
        }
        _db.Execute("INSERT INTO saved_receivers(track_id,call,lat,lon,pos_kind,pos_at_ms,source,stored_ms) VALUES(?,?,?,?,?,?,?,?) ON CONFLICT(track_id,call) DO UPDATE SET lat=excluded.lat, lon=excluded.lon, pos_kind=excluded.pos_kind, pos_at_ms=excluded.pos_at_ms, source=excluded.source, stored_ms=excluded.stored_ms",
            trackId, call, fix.Lat, fix.Lon, fix.Kind, fix.AtMs, fix.Source ?? "", nowMs);
        return true;
    }

    /// <summary>Completa un guardado con posiciones de receptores obtenidas DESPUES (<paramref name="resolve"/> recibe el indicativo y la hora de la primera observacion que lo cita). Solo agrega o mejora filas de <c>saved_receivers</c>:
    /// los puntos del recorrido no se modifican. Devuelve cuantos receptores recibieron o mejoraron su posicion.</summary>
    public int RefreshReceivers(long id, Func<string, long, ReceiverFix?> resolve, DateTime nowUtc)
    {
        var pts = Points(id); int n = 0;
        lock (_lk)
        {
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var r in ReceiverSummary.Of(pts))
                {
                    if (r.Fix != null && ReceiverFix.Rank(r.Fix.Kind) >= ReceiverFix.Rank(ReceiverFix.Historical)) continue;
                    var f = resolve(r.Call, new DateTimeOffset(DateTime.SpecifyKind(r.FirstUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds());
                    if (f != null && ReceiverFix.Valid(f.Lat, f.Lon) && (r.Fix == null || ReceiverFix.Rank(f.Kind) > ReceiverFix.Rank(r.Fix.Kind)) && PutReceiver(id, r.Call, f, Ms(nowUtc))) n++;
                }
                _db.Execute("COMMIT"); return n;
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
        }
    }

    /// <summary>Posiciones de receptores conservadas con el guardado (indicativo → posicion).</summary>
    public Dictionary<string, ReceiverFix> Receivers(long id)
    {
        lock (_lk)
            return _db.Query("SELECT call,lat,lon,pos_kind,pos_at_ms,source FROM saved_receivers WHERE track_id=?", id)
                .ToDictionary(r => (string)r[0]!, r => new ReceiverFix(D(r[1]), D(r[2]), (string)r[3]!, (long)r[4]!, (string)r[5]!), StringComparer.OrdinalIgnoreCase);
    }

    private static SavedTrack Row(object?[] r) => new((long)r[0]!, (string)r[1]!, (long)r[2]!, (long)r[3]!, (long)r[4]!, D(r[5]), D(r[6]), (int)(long)r[7]!, (int)(long)r[8]!, (int)(long)r[9]!, (int)(long)r[10]!, DN(r[11]), DN(r[12]), (string)r[13]!);
    private const string Cols = "id,call,saved_ms,start_ms,end_ms,lat,lon,points,rf_points,is_points,both_points,min_alt,max_alt,note";

    /// <summary>Todos los guardados, el mas reciente primero.</summary>
    public List<SavedTrack> List() { lock (_lk) return _db.Query("SELECT " + Cols + " FROM saved_tracks ORDER BY saved_ms DESC, id DESC").Select(Row).ToList(); }
    public SavedTrack? Get(long id) { lock (_lk) { var r = _db.Query("SELECT " + Cols + " FROM saved_tracks WHERE id=?", id); return r.Count == 0 ? null : Row(r[0]); } }
    public int Count() { lock (_lk) return (int)(_db.ScalarLong("SELECT COUNT(*) FROM saved_tracks") ?? 0); }

    /// <summary>Los puntos del guardado en orden cronologico, tal como se guardaron.</summary>
    public List<TrackSample> Points(long id)
    {
        List<TrackSample> pts; Dictionary<string, ReceiverFix> rx;
        lock (_lk)
            pts = _db.Query("SELECT at_ms,lat,lon,alt,speed,course,medium,origin,comment,path,igate,igate_lat,igate_lon,evidence,links FROM saved_points WHERE track_id=? ORDER BY seq", id)
                .Select(r => new TrackSample(DateTimeOffset.FromUnixTimeMilliseconds((long)r[0]!).UtcDateTime, D(r[1]), D(r[2]), DN(r[4]), DN(r[5]), DN(r[3]), (string)r[8]!, (string)r[7]!, (string)r[6]!,
                    (string)r[9]!, (string)r[10]!, DN(r[11]), DN(r[12]), (string)r[13]!, LinksOf(r))).ToList();
        pts = pts.Select(p => AprsWeather.IsWeatherComment(p.Comment) ? p with { SpeedKnots = null, CourseDeg = null } : p).ToList();      // guardados anteriores: ese «ddd/sss» era viento (solo al leer)
        rx = Receivers(id); return rx.Count == 0 ? pts : pts.Select(p => WithReceivers(p, rx)).ToList();
    }

    /// <summary>Superpone, solo al LEER, la posicion conservada de los receptores que el punto no traia con coordenadas. Lo guardado del punto no se toca; lo que el punto ya traia con posicion prevalece.</summary>
    private static TrackSample WithReceivers(TrackSample p, Dictionary<string, ReceiverFix> rx)
    {
        var links = p.Links ?? Array.Empty<RxLink>(); bool changed = false; var nl = new List<RxLink>(links.Count);
        foreach (var l in links)
        {
            if (!l.HasPos && rx.TryGetValue(l.Call, out var f))
            {      // una referencia se rotula respecto de ESTA observacion: anterior o posterior a la hora en que se registro
                string kind = f.Kind is ReceiverFix.Before or ReceiverFix.After && f.AtMs > 0 ? (f.AtMs > new DateTimeOffset(DateTime.SpecifyKind(p.Utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() ? ReceiverFix.After : ReceiverFix.Before) : f.Kind;
                nl.Add(l with { Lat = f.Lat, Lon = f.Lon, PosSource = ReceiverFix.Describe(kind, f.AtMs, string.IsNullOrWhiteSpace(f.Source) ? "guardado con el recorrido" : f.Source), PosKind = kind, PosAtMs = f.AtMs }); changed = true;
            }
            else nl.Add(l);
        }
        double? ilat = p.IgateLat, ilon = p.IgateLon;
        if (p.Igate.Length > 0 && !(ilat.HasValue && ilon.HasValue) && rx.TryGetValue(p.Igate, out var g)) { ilat = g.Lat; ilon = g.Lon; changed = true; }
        return changed ? p with { Links = nl, IgateLat = ilat, IgateLon = ilon } : p;
    }

    private static IReadOnlyList<RxLink> LinksOf(object?[] r)
    {
        var stored = RxLink.FromJson(r[14] as string); if (stored.Count > 0) return stored;
        return RxLink.Derive((string)r[9]!, (string)r[10]!, DN(r[11]), DN(r[12]), (string)r[6]!);
    }

    /// <summary>Cambia el nombre (nota) de un guardado. true si existia.</summary>
    public bool Rename(long id, string name) { lock (_lk) return _db.Execute("UPDATE saved_tracks SET note=? WHERE id=?", (name ?? "").Trim(), id) > 0; }

    // ------------------------------------------------------------------ evidencia externa (aprs.fi)
    /// <summary>Incorpora recepciones de APRS-IS documentadas por una fuente externa. No toca station.db. Idempotente: la misma (origen, hora, contenido) no se repite. Devuelve (agregadas, ya existentes).</summary>
    public (int Added, int Existing) ImportExternal(IEnumerable<ExternalRx> rows, string file, DateTime nowUtc)
    {
        int add = 0, ex = 0; long now = Ms(nowUtc);
        lock (_lk)
        {
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var r in rows)
                {
                    if (_db.Query("SELECT 1 FROM external_rx WHERE source=? AND at_ms=? AND info=?", r.Source, r.AtMs, r.Info).Count > 0) { ex++; continue; }
                    _db.Execute("INSERT INTO external_rx(source,at_ms,dest,path,info,origin,file,imported_ms) VALUES(?,?,?,?,?,?,?,?)", r.Source, r.AtMs, r.Dest, r.Path, r.Info, r.Origin, System.IO.Path.GetFileName(file ?? ""), now); add++;
                }
                _db.Execute("COMMIT"); return (add, ex);
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
        }
    }

    public int ExternalCount(string? source = null) { lock (_lk) return (int)((source == null ? _db.ScalarLong("SELECT COUNT(*) FROM external_rx") : _db.ScalarLong("SELECT COUNT(*) FROM external_rx WHERE source=?", source.ToUpperInvariant())) ?? 0); }

    /// <summary>Elimina lo importado de un origen (accion manual).</summary>
    public int DeleteExternal(string? source = null) { lock (_lk) return source == null ? _db.Execute("DELETE FROM external_rx") : _db.Execute("DELETE FROM external_rx WHERE source=?", source.ToUpperInvariant()); }

    /// <summary>Lectura de SOLO LECTURA de la evidencia externa de un indicativo (sin crear la base si no existe). Vacia si no hay nada o la base es anterior.</summary>
    public static List<ExternalRx> ReadExternal(string guardadosPath, string call, long sinceMs, long untilMs)
    {
        try
        {
            if (!File.Exists(guardadosPath)) return new();
            using var db = SqliteDb.Open(guardadosPath, readOnly: true);
            return db.Query("SELECT source,at_ms,dest,path,info,origin FROM external_rx WHERE source=? AND at_ms>=? AND at_ms<=? ORDER BY at_ms", (call ?? "").Trim().ToUpperInvariant(), sinceMs, untilMs)
                     .Select(r => new ExternalRx((string)r[0]!, (long)r[1]!, (string)r[2]!, (string)r[3]!, (byte[])r[4]!, (string)r[5]!)).ToList();
        }
        catch (Exception) { return new(); }
    }

    /// <summary>Elimina un guardado (accion manual del usuario). true si existia.</summary>
    public bool Delete(long id)
    {
        lock (_lk)
        {
            _db.Execute("BEGIN IMMEDIATE");
            try { _db.Execute("DELETE FROM saved_points WHERE track_id=?", id); _db.Execute("DELETE FROM saved_receivers WHERE track_id=?", id); int n = _db.Execute("DELETE FROM saved_tracks WHERE id=?", id); _db.Execute("COMMIT"); return n > 0; }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
        }
    }

    public void Dispose() => _db.Dispose();
}

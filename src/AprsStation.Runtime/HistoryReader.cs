using System.Text;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

public sealed record HistPacket(long Id, string Source, string Dest, string Info, DateTime FirstUtc, DateTime LastUtc, int Receptions, int RfReceptions, int IsReceptions, string LastPath = "", string? LastLevel = null);
public sealed record HistReception(DateTime AtUtc, string Medium, string Path, int? Hops, bool Exact, string? AudioLevel);
/// <summary>Estacion del historial. <see cref="Origin"/> es el ORIGEN con la semantica unica de la aplicacion: los medios por los que se ha recibido ALGUNA vez (toda la base, no solo la ultima recepcion): «RF», «IS» o «RF+IS».</summary>
public sealed record HistStation(string Call, DateTime LastUtc, int Packets, int Receptions, long LastPacketId, string LastMedium = "", int RfReceptions = 0, int IsReceptions = 0)
{
    public string Origin => HistoryReader.OriginOf(RfReceptions, IsReceptions);
}

/// <summary>Lectura del historial de SQLite para la interfaz: SOLO LECTURA (conexion propia de solo lectura, sin tocar el estado de cierre limpio ni competir con el registrador) y con LIMITES duros
/// en cada consulta (paquetes, estaciones y recepciones por paquete) para no cargar la base entera en memoria.</summary>
public static class HistoryReader
{
    public const int MaxPackets = 1000, MaxStations = 1000, MaxReceptions = 200;

    /// <summary>SEMANTICA UNICA DE «ORIGEN» (lista, busqueda historica, mapa e historial de paquetes): son los medios por los que se ha recibido la estacion (o el paquete) alguna vez, en todo lo guardado:
    /// «RF» = solo por RF, «IS» = solo por APRS-IS, «RF+IS» = por ambos (aunque sea en momentos distintos). El periodo es otro criterio: la ultima recepcion cae dentro del periodo.</summary>
    public static string OriginOf(int rf, int isr) => rf > 0 && isr > 0 ? "RF+IS" : rf > 0 ? "RF" : isr > 0 ? "IS" : "";

    /// <summary>Condicion SQL del filtro de origen sobre columnas rf_receptions / is_receptions (de estaciones y de paquetes): «RF» solo RF, «IS» solo APRS-IS, «BOTH» ambos; otro valor = sin filtro. Sin parametros: solo devuelve constantes.</summary>
    internal static string OriginCond(string? medium) => medium switch { "RF" => " AND rf_receptions>0 AND is_receptions=0", "IS" => " AND is_receptions>0 AND rf_receptions=0", "BOTH" => " AND rf_receptions>0 AND is_receptions>0", _ => "" };

    private static DateTime Utc(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    private static T? WithDb<T>(string path, Func<SqliteDb, T> f) where T : class
    {
        try { if (!File.Exists(path)) return null; using var db = SqliteDb.Open(path, readOnly: true); TxLogSql.View(db); return f(db); }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ historial de TX (solo lectura)
    /// <summary>Operaciones de TX (mas recientes primero) con filtros. null si no hay base legible o es anterior al historial de TX.</summary>
    public static List<TxRow>? Tx(string dbPath, TxQuery q) => WithDb(dbPath, db => TxQueries.Run(db, q));
    /// <summary>Simbolo APRS (tabla + codigo) de una estacion segun su ultimo paquete de posicion en el historial; vacio si no hay (el visor usa entonces un marcador neutro). Solo lectura.</summary>
    public static string SymbolOf(string dbPath, string call)
    {
        try
        {
            if (!File.Exists(dbPath)) return ""; using var db = SqliteDb.Open(dbPath, readOnly: true);
            foreach (var r in db.Query("SELECT p.dest,p.info FROM packets p WHERE p.source=? AND " + PositionTypes + " ORDER BY p.last_ms DESC LIMIT 5", (call ?? "").Trim().ToUpperInvariant()))
            { var pos = AprsStation.Core.Position.AprsPositionParser.Parse((string)r[0]!, Encoding.Latin1.GetString((byte[])r[1]!)); if (pos != null && pos.SymbolCode != (char)0) return pos.SymbolTable.ToString() + pos.SymbolCode; }
        }
        catch (Exception) { }
        return "";
    }

    public static TxRow? TxOne(string dbPath, string opId) { try { if (!File.Exists(dbPath)) return null; using var db = SqliteDb.Open(dbPath, readOnly: true); TxLogSql.View(db); return TxQueries.Get(db, opId); } catch (Exception) { return null; } }
    /// <summary>Observaciones en APRS-IS de lo transmitido (correlacion exacta de origen, destino e informacion; ver <see cref="TxTracking"/>). Vacio si no hay ninguna; null si la base no se puede leer.</summary>
    public static Dictionary<string, List<TxObservation>>? TxObservations(string dbPath, IReadOnlyList<TxRow> rows) => WithDb(dbPath, db =>
    {
        SqliteDb? mon = null; try { var mp = MonitorStore.PathFor(dbPath); if (File.Exists(mp)) mon = SqliteDb.Open(mp, readOnly: true); } catch (Exception) { mon = null; }
        try { return TxTracking.Correlate(db, rows, mon); } finally { mon?.Dispose(); }
    });

    /// <summary>Posicion de un receptor guardada por el monitor de seguimiento (con su fuente y fecha), o null.</summary>
    public static MonitorPosition? MonitorPositionOf(string dbPath, string call)
    {
        try { var mp = MonitorStore.PathFor(dbPath); if (!File.Exists(mp)) return null; using var m = SqliteDb.Open(mp, readOnly: true); return MonitorStore.ReadPosition(m, call); } catch (Exception) { return null; }
    }

    /// <summary>Marca barata de cambios (filas, ultima actualizacion) para refrescar la pantalla solo cuando hay novedades.</summary>
    public static (long Count, long Updated)? TxStamp(string dbPath)
    {
        try { if (!File.Exists(dbPath)) return null; using var db = SqliteDb.Open(dbPath, readOnly: true); TxLogSql.View(db); var r = db.Query("SELECT count(*), COALESCE(max(updated_ms),0) FROM tx_all"); return r.Count == 0 ? null : ((long)r[0][0]!, (long)r[0][1]!); }
        catch (Exception) { return null; }
    }

    /// <summary>Los ultimos paquetes UNICOS (cada uno con su cantidad de recepciones), del mas reciente al mas antiguo. null si no hay base legible.</summary>
    public static List<HistPacket>? Packets(string dbPath, int limit = 300) => WithDb(dbPath, db =>
        db.Query("SELECT id,source,dest,info,first_ms,last_ms,receptions,rf_receptions,is_receptions,(SELECT path FROM receptions r WHERE r.packet_id=packets.id ORDER BY at_ms DESC, id DESC LIMIT 1),(SELECT audio_level FROM receptions r WHERE r.packet_id=packets.id ORDER BY at_ms DESC, id DESC LIMIT 1) FROM packets ORDER BY last_ms DESC, id DESC LIMIT ?", Math.Clamp(limit, 1, MaxPackets))
          .Select(r => new HistPacket((long)r[0]!, (string)r[1]!, (string)r[2]!, Encoding.Latin1.GetString((byte[])r[3]!), Utc((long)r[4]!), Utc((long)r[5]!), (int)(long)r[6]!, (int)(long)r[7]!, (int)(long)r[8]!, r[9] as string ?? "", r[10] as string)).ToList());

    /// <summary>Paquetes de POSICION (y objetos/items) recibidos por APRS-IS desde <paramref name="sinceUtc"/>, del mas reciente al mas antiguo, acotados a <paramref name="limit"/> filas. Es lo que el mapa de APRS-IS necesita
    /// al abrir: no depende de los ultimos N paquetes mezclados (con una zona concurrida los de APRS-IS desplazarian a todo lo demas). null si no hay base legible.</summary>
    public static List<HistPacket>? RecentIsPositions(string dbPath, DateTime sinceUtc, int limit = 4000) => WithDb(dbPath, db =>
    {
        long since = new DateTimeOffset(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return db.Query("SELECT id,source,dest,info,first_ms,last_ms,receptions,rf_receptions,is_receptions,(SELECT path FROM receptions r WHERE r.packet_id=packets.id AND r.medium='IS' ORDER BY at_ms DESC, id DESC LIMIT 1),NULL FROM packets WHERE is_receptions>0 AND last_ms>=? ORDER BY last_ms DESC, id DESC LIMIT ?", since, Math.Clamp(limit, 1, 10000))
                 .Select(r => new HistPacket((long)r[0]!, (string)r[1]!, (string)r[2]!, Encoding.Latin1.GetString((byte[])r[3]!), Utc((long)r[4]!), Utc((long)r[5]!), (int)(long)r[6]!, (int)(long)r[7]!, (int)(long)r[8]!, r[9] as string ?? "", null))
                 .Where(h => h.Info.Length > 0 && "!=/@`';)".IndexOf(h.Info[0]) >= 0).ToList();
    });

    /// <summary>La ULTIMA posicion de CADA estacion, objeto o item recibida desde <paramref name="sinceUtc"/>, por RF y por APRS-IS (un mismo paquete puede ser las dos). Sin tope por paquetes: en una zona concurrida los
    /// ultimos N dejarian sin marcador a quien transmitio antes dentro del periodo. El resultado esta acotado por la cantidad de estaciones, no de paquetes. Del mas antiguo al mas reciente; null si no hay base legible.</summary>
    public static List<HistPacket>? LatestPositions(string dbPath, DateTime sinceUtc) => WithDb(dbPath, db =>
    {
        long since = new DateTimeOffset(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var rows = db.Query("SELECT p.id,p.source,p.dest,p.info,p.first_ms,p.last_ms,p.receptions,p.rf_receptions,p.is_receptions FROM packets p WHERE p.last_ms>=? AND substr(p.info,1,1) IN (x'21',x'3D',x'2F',x'40',x'60',x'27',x'1C',x'1D',x'3B',x'29') ORDER BY p.last_ms DESC, p.id DESC", since);
        var rf = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var net = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var found = new List<HistPacket>();
        foreach (var r in rows)
        {
            string source = (string)r[1]!, dest = (string)r[2]!, info = Encoding.Latin1.GetString((byte[])r[3]!);
            var pos = AprsStation.Core.Position.AprsPositionParser.Parse(dest, info);
            if (pos == null) continue;
            string entity = string.IsNullOrEmpty(pos.ObjectName) ? source : pos.ObjectName;
            int rfn = (int)(long)r[7]!, isn = (int)(long)r[8]!;
            bool usable = !pos.Killed && !(Math.Abs(pos.Latitude) < 1e-9 && Math.Abs(pos.Longitude) < 1e-9);
            // un objeto o item dado de baja cierra su entidad: no se resucita una posicion anterior
            bool wantRf = rfn > 0 && (usable || pos.Killed) && rf.Add(entity), wantIs = isn > 0 && (usable || pos.Killed) && net.Add(entity);
            if (usable && (wantRf || wantIs)) found.Add(new HistPacket((long)r[0]!, source, dest, info, Utc((long)r[4]!), Utc((long)r[5]!), (int)(long)r[6]!, rfn, isn));
        }
        for (int i = 0; i < found.Count; i++)       // la ruta solo de las elegidas
        {
            var p = db.Query("SELECT path,audio_level FROM receptions WHERE packet_id=? ORDER BY at_ms DESC, id DESC LIMIT 1", found[i].Id);
            if (p.Count > 0) found[i] = found[i] with { LastPath = p[0][0] as string ?? "", LastLevel = p[0][1] as string };
        }
        found.Reverse(); return found;
    });

    /// <summary>Posiciones propias de cada estacion desde <paramref name="sinceUtc"/> para trazar los recorridos del periodo: una muestra por transmision (la misma regla que <see cref="SummaryTrack"/>) con el medio por el que se
    /// recibio. Sin objetos ni items, sin log de Dire Wolf ni evidencia externa. Del mas antiguo al mas reciente. Solo lectura; null si no hay base legible.</summary>
    public static Dictionary<string, List<AprsStation.Core.Position.TrackSample>>? PeriodReadings(string dbPath, DateTime sinceUtc) => WithDb(dbPath, db =>
    {
        long since = new DateTimeOffset(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var rows = db.Query("SELECT p.id,p.source,p.dest,p.info,r.at_ms,r.medium FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.at_ms>=? AND " + PositionTypes + " ORDER BY r.at_ms DESC LIMIT ?", since, MaxSummaryRows);
        var groups = new Dictionary<string, (string Source, string Dest, string Info, bool Stamped, List<(long At, string Medium)> Rx)>();
        foreach (var r in rows)
        {
            string source = (string)r[1]!, info = Encoding.Latin1.GetString((byte[])r[3]!); bool stamped = HasTransmissionStamp(info);
            string key = stamped ? "S\n" + source + "\n" + info : "P" + (long)r[0]!;
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = (source, (string)r[2]!, info, stamped, new List<(long, string)>());
            g.Rx.Add(((long)r[4]!, (string)r[5]!));
        }
        var res = new Dictionary<string, List<AprsStation.Core.Position.TrackSample>>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups.Values)
        {
            var list = g.Rx.OrderBy(x => x.At).ToList(); AprsStation.Core.Position.TrackSample? parsed = null; int a = 0;
            while (a < list.Count)
            {
                long t0 = list[a].At; int b = a; bool rf = false, ip = false;
                while (b < list.Count && (g.Stamped || list[b].At - t0 <= SameTransmissionSeconds * 1000L)) { if (list[b].Medium == "RF") rf = true; else if (list[b].Medium == "IS") ip = true; b++; }
                parsed ??= AprsStation.Core.Position.StationTrack.FromPacket(Utc(t0), g.Dest, g.Info, "db");
                if (parsed == null) break;
                if (!(Math.Abs(parsed.Lat) < 1e-9 && Math.Abs(parsed.Lon) < 1e-9))
                {
                    if (!res.TryGetValue(g.Source, out var l)) res[g.Source] = l = new();
                    l.Add(parsed with { Utc = Utc(t0), Medium = MediumOf(rf ? 1 : 0, ip ? 1 : 0) });
                }
                a = b;
            }
        }
        foreach (var l in res.Values) l.Sort((x, y) => x.Utc.CompareTo(y.Utc));
        return res;
    });

    public static List<HistStation>? Stations(string dbPath, int limit = 500) => WithDb(dbPath, db =>
        db.Query("SELECT callsign,last_ms,packets,receptions,last_packet_id,last_medium,rf_receptions,is_receptions FROM stations ORDER BY last_ms DESC LIMIT ?", Math.Clamp(limit, 1, MaxStations))
          .Select(r => new HistStation((string)r[0]!, Utc((long)r[1]!), (int)(long)r[2]!, (int)(long)r[3]!, (long)r[4]!, r[5] as string ?? "", (int)(long)r[6]!, (int)(long)r[7]!)).ToList());

    /// <summary>Busqueda de estaciones por indicativo (contiene, sin distinguir mayusculas; % y _ se tratan como texto) con filtros de ORIGEN (semantica unica, ver <see cref="OriginOf"/>: «RF» solo RF, «IS» solo APRS-IS, «BOTH» ambos, vacio = todos) y de periodo
    /// (ultima recepcion desde <paramref name="sinceUtc"/>). Consulta ACOTADA: como maximo <paramref name="limit"/> (tope 200) filas por pagina, del mas reciente al mas antiguo; <paramref name="offset"/> pagina.
    /// La tabla de estaciones tiene un registro por indicativo (indice por ultima recepcion): no recorre paquetes.</summary>
    public static List<HistStation>? SearchStations(string dbPath, string text, string medium = "", DateTime? sinceUtc = null, int limit = 50, int offset = 0) => WithDb(dbPath, db =>
    {
        string pat = "%" + (text ?? "").Trim().ToUpperInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        long since = sinceUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(sinceUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0;
        return db.Query("SELECT callsign,last_ms,packets,receptions,last_packet_id,last_medium,rf_receptions,is_receptions FROM stations WHERE callsign LIKE ? ESCAPE '\\' AND last_ms>=?" + OriginCond(medium) + " ORDER BY last_ms DESC, callsign LIMIT ? OFFSET ?",
                        pat, since, Math.Clamp(limit, 1, 200), Math.Max(0, offset))
                 .Select(r => new HistStation((string)r[0]!, Utc((long)r[1]!), (int)(long)r[2]!, (int)(long)r[3]!, (long)r[4]!, r[5] as string ?? "", (int)(long)r[6]!, (int)(long)r[7]!)).ToList();
    });

    /// <summary>Historial de UNA estacion (paquetes unicos emitidos por ella, del mas reciente al mas antiguo) paginado por cursor: pasar (<paramref name="beforeMs"/>, <paramref name="beforeId"/>) de la ultima fila
    /// para pedir la pagina siguiente. Usa el indice (origen, ultima recepcion): cada pagina cuesta lo mismo con mucho historial. Filtros: origen (misma semantica que en estaciones, ver <see cref="OriginOf"/>, aplicada a cada paquete) y periodo.
    /// Solo paquetes cuyo ORIGEN es esa estacion (los objetos y items de otra estacion no se buscan aqui).</summary>
    public static List<HistPacket>? StationPackets(string dbPath, string call, string medium = "", DateTime? sinceUtc = null, long beforeMs = long.MaxValue, long beforeId = long.MaxValue, int limit = 50) => WithDb(dbPath, db =>
    {
        long since = sinceUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(sinceUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0;
        string cond = OriginCond(medium);      // la misma semantica que en estaciones, aplicada al paquete (RF solo, APRS-IS solo, ambos)
        return db.Query("SELECT id,source,dest,info,first_ms,last_ms,receptions,rf_receptions,is_receptions,(SELECT path FROM receptions r WHERE r.packet_id=packets.id ORDER BY at_ms DESC, id DESC LIMIT 1),(SELECT audio_level FROM receptions r WHERE r.packet_id=packets.id ORDER BY at_ms DESC, id DESC LIMIT 1) FROM packets WHERE source=? AND last_ms>=? AND (last_ms<? OR (last_ms=? AND id<?))" + cond + " ORDER BY last_ms DESC, id DESC LIMIT ?",
                        (call ?? "").Trim().ToUpperInvariant(), since, beforeMs, beforeMs, beforeId, Math.Clamp(limit, 1, 200))
                 .Select(r => new HistPacket((long)r[0]!, (string)r[1]!, (string)r[2]!, Encoding.Latin1.GetString((byte[])r[3]!), Utc((long)r[4]!), Utc((long)r[5]!), (int)(long)r[6]!, (int)(long)r[7]!, (int)(long)r[8]!, r[9] as string ?? "", r[10] as string)).ToList();
    });

    public const int MaxTrackSamples = 5000;

    /// <summary>Posiciones RECIBIDAS POR RF de una estacion (paquetes cuyo origen es ella), en orden cronologico; la hora es la de la PRIMERA recepcion por RF del paquete. Tope <see cref="MaxTrackSamples"/> (las mas recientes).
    /// null si no hay base legible.</summary>
    public static List<AprsStation.Core.Position.TrackSample>? StationTrack(string dbPath, string call, DateTime? sinceUtc = null) => WithDb(dbPath, db =>
    {
        long since = sinceUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(sinceUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0;
        var rows = db.Query("SELECT dest,info,(SELECT min(at_ms) FROM receptions r WHERE r.packet_id=packets.id AND r.medium='RF') AS t FROM packets WHERE source=? AND rf_receptions>0 AND last_ms>=? ORDER BY t DESC LIMIT ?",
                            (call ?? "").Trim().ToUpperInvariant(), since, MaxTrackSamples);
        var l = new List<AprsStation.Core.Position.TrackSample>();
        foreach (var r in rows)
        {
            if (r[2] is not long ms) continue;
            var s = AprsStation.Core.Position.StationTrack.FromPacket(Utc(ms), (string)r[0]!, Encoding.Latin1.GetString((byte[])r[1]!), "db"); if (s != null) l.Add(s);
        }
        l.Reverse(); return l;
    });

    /// <summary>Procedencia de un paquete segun donde se recibio: «RF», «IS», «RF+IS» o vacio.</summary>
    public static string MediumOf(long rfReceptions, long isReceptions) => rfReceptions > 0 && isReceptions > 0 ? "RF+IS" : rfReceptions > 0 ? "RF" : isReceptions > 0 ? "IS" : "";

    public const int MaxSummaryRows = 400000;
    /// <summary>Ventana en la que las copias del MISMO paquete se consideran la misma transmision (la misma ventana de 30 s con la que APRS-IS descarta duplicados). Pasada esa ventana, otra recepcion del mismo contenido es OTRA transmision.</summary>
    public const int SameTransmissionSeconds = 30;
    private const string PositionTypes = PositionTypesSql;
    internal const string PositionTypesSql = "substr(p.info,1,1) IN (x'21',x'3D',x'2F',x'40',x'60',x'27',x'1C',x'1D')";

    /// <summary>Resultado de <see cref="Track"/>: las posiciones, cuantas recepciones se leyeron y si se llego al tope de lectura (en ese caso faltan las mas antiguas: se avisa, no se oculta).</summary>
    public sealed record TrackResult(List<AprsStation.Core.Position.TrackSample> Samples, int Receptions, bool Truncated, int FromLog);

    /// <summary>iGate documentado por la ruta de una recepcion de APRS-IS: el indicativo que sigue a «qAR»/«qAO» (clientes que ingresan paquetes recibidos por RF). «qAC», «qAS», «qAX»… llevan un servidor o un cliente sin
    /// verificar: NO son evidencia de un iGate. Vacio si no hay evidencia.</summary>
    public static string IgateOf(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var parts = path.Split(',');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var q = parts[i].Trim(); if (q != "qAR" && q != "qAr" && q != "qAO" && q != "qAo") continue;
            var c = parts[i + 1].Trim().TrimEnd('*'); return System.Text.RegularExpressions.Regex.IsMatch(c, "^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$") ? c : "";
        }
        return "";
    }

    private static readonly System.Text.RegularExpressions.Regex StampRx = new(@"^[/@]\d{6}[hz/]|(?<![0-9])\d{2}:\d{2}:\d{2}Z", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>true si el paquete lleva su propia hora de transmision (marca de tiempo APRS «hhmmssh» o «hh:mm:ssZ» en el comentario, como hacen los globos): dos paquetes IGUALES no pueden ser transmisiones distintas, asi que una copia
    /// tardia (un iGate la reenvia minutos despues) es evidencia de la misma transmision y no una posicion nueva. Sin marca, el mismo contenido separado mas de <see cref="SameTransmissionSeconds"/> s es otra transmision.</summary>
    public static bool HasTransmissionStamp(string info) => !string.IsNullOrEmpty(info) && StampRx.IsMatch(info);

    private sealed class Rx { public long At; public string Medium = "", Path = "", Level = ""; public string Ext = ""; }

    /// <summary>Recorrido de una estacion: UNA muestra por TRANSMISION. Las copias de un mismo paquete recibidas dentro de <see cref="SameTransmissionSeconds"/> son una sola transmision (por RF, por APRS-IS o por ambos); el mismo contenido
    /// recibido mas tarde es otra transmision (el almacen unico por paquete no la oculta). Nunca se descartan posiciones por repetir coordenadas: la altitud y la hora tambien cuentan.
    /// <paramref name="filter"/>: Todos = union (prioridad APRS-IS para ruta e iGate, evidencia RF conservada), Is = solo APRS-IS, Rf = solo lo decodificado por RF. <paramref name="known"/> da la posicion de estaciones
    /// que la base no tiene (la propia). Solo lectura. null si no hay base legible.</summary>
    public static List<AprsStation.Core.Position.TrackSample>? SummaryTrack(string dbPath, string call, DateTime sinceUtc, DateTime? untilUtc = null, AprsStation.Core.Position.TrackFilter filter = AprsStation.Core.Position.TrackFilter.All, Func<string, (double Lat, double Lon)?>? known = null)
        => SummaryTrackFull(dbPath, call, sinceUtc, untilUtc, filter, known)?.Samples;

    public static TrackResult? SummaryTrackFull(string dbPath, string call, DateTime sinceUtc, DateTime? untilUtc = null, AprsStation.Core.Position.TrackFilter filter = AprsStation.Core.Position.TrackFilter.All, Func<string, (double Lat, double Lon)?>? known = null) => WithDb(dbPath, db =>
    {
        long since = new DateTimeOffset(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        long until = untilUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(untilUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : long.MaxValue;
        string mediumCond = filter == AprsStation.Core.Position.TrackFilter.Rf ? " AND r.medium='RF'" : filter == AprsStation.Core.Position.TrackFilter.Is ? " AND r.medium='IS'" : "";
        var rows = db.Query("SELECT p.id,p.dest,p.info,r.at_ms,r.medium,r.path,r.audio_level FROM packets p JOIN receptions r ON r.packet_id=p.id WHERE p.source=? AND r.at_ms>=? AND r.at_ms<=? AND " + PositionTypes + mediumCond +
                            " ORDER BY p.id, r.at_ms LIMIT ?", call.Trim().ToUpperInvariant(), since, until, MaxSummaryRows);
        var track = new List<AprsStation.Core.Position.TrackSample>(); using var cache = new ReceiverResolver(db, MonitorStore.PathFor(dbPath), known);
        // Agrupar las recepciones por PAQUETE. El almacen crea otra fila si el mismo contenido reaparece fuera de su ventana de duplicados; un paquete con hora propia (globos) es siempre UNA transmision aunque
        // una copia llegue minutos despues, asi que sus filas se reunen por contenido. Sin hora propia cada fila se divide en transmisiones por la ventana de SameTransmissionSeconds.
        var groups = new Dictionary<string, (string Dest, string Info, bool Stamped, List<Rx> Rx)>();
        foreach (var r in rows)
        {
            string dest = (string)r[1]!, info = Encoding.Latin1.GetString((byte[])r[2]!); bool stamped = HasTransmissionStamp(info);
            string key = stamped ? "S\n" + info : "P" + (long)r[0]!;
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = (dest, info, stamped, new List<Rx>());
            g.Rx.Add(new Rx { At = (long)r[3]!, Medium = (string)r[4]!, Path = r[5] as string ?? "", Level = r[6] as string ?? "" });
        }
        // Evidencia externa (aprs.fi importado en guardados.db): recepciones de APRS-IS documentadas por esa fuente. No son recepciones de esta estacion y se rotulan como tales.
        int ext = 0;
        if (filter != AprsStation.Core.Position.TrackFilter.Rf)
            foreach (var e in SavedTrackStore.ReadExternal(SavedTrackStore.PathFor(dbPath), call, since, until))
            {
                string info = Encoding.Latin1.GetString(e.Info); bool stamped = HasTransmissionStamp(info); string key = stamped ? "S\n" + info : "X\n" + info;
                if (!groups.TryGetValue(key, out var g)) groups[key] = g = (e.Dest, info, stamped, new List<Rx>());
                g.Rx.Add(new Rx { At = e.AtMs, Medium = "IS", Path = e.Path, Ext = e.Origin }); ext++;
            }
        foreach (var g in groups.Values)
        {
            var list = g.Rx.OrderBy(x => x.At).ToList(); int a = 0;
            while (a < list.Count)
            {
                long t0 = list[a].At; int b = a; var grp = new List<Rx>();
                while (b < list.Count && (g.Stamped || list[b].At - t0 <= SameTransmissionSeconds * 1000L)) { grp.Add(list[b]); b++; }
                var s = AprsStation.Core.Position.StationTrack.FromPacket(Utc(t0), g.Dest, g.Info, "db");
                if (s != null) track.Add(Describe(db, s, grp, known, cache));
                a = b;
            }
        }
        track.Sort((x, y) => x.Utc.CompareTo(y.Utc));
        return new TrackResult(track, rows.Count + ext, rows.Count >= MaxSummaryRows, 0);
    });

    private static string Hms(long ms) => Utc(ms).ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "Z";

    private static AprsStation.Core.Position.TrackSample Describe(SqliteDb db, AprsStation.Core.Position.TrackSample s, List<Rx> grp, Func<string, (double Lat, double Lon)?>? known, ReceiverResolver cache)
    {
        bool rf = grp.Any(g => g.Medium == "RF"), ip = grp.Any(g => g.Medium == "IS"); var primary = grp.FirstOrDefault(g => g.Medium == "IS") ?? grp[0];
        var ev = new List<string>(); foreach (var g in grp.Take(8)) ev.Add((g.Medium == "RF" ? "RF " : g.Ext.Length > 0 ? "APRS-IS (" + g.Ext + ") " : "APRS-IS ") + Hms(g.At) + (g.Path.Length > 0 ? " · ruta " + g.Path : "") + (g.Level.Length > 0 ? " · nivel " + g.Level : ""));
        if (grp.Count > 8) ev.Add("(+" + (grp.Count - 8) + " recepciones más)");
        string ig = ""; double? la = null, lo = null;
        var firstIg = grp.Where(g => g.Medium == "IS").Select(g => (g, c: IgateOf(g.Path))).FirstOrDefault(x => !string.IsNullOrEmpty(x.c));
        if (!string.IsNullOrEmpty(firstIg.c))
        {
            ig = firstIg.c; var pos = cache.Resolve(ig, firstIg.g.At); if (pos != null) { la = pos.Lat; lo = pos.Lon; }
            ev.Add("Primer iGate documentado: " + ig + (la.HasValue ? " (posición " + la.Value.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + ", " + lo!.Value.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + ")" : " (posición desconocida: no se dibuja el enlace)"));
        }
        // Receptores documentados por TODAS las copias de la transmision (no solo la primera): digipeaters usados, iGates «qAR»/«qAO» y entradas desde Internet. Sin duplicados. Posicion solo si es verificable.
        var links = new List<AprsStation.Core.Position.RxLink>(); var seenL = new HashSet<string>();
        foreach (var g in grp) foreach (var (k, c, e) in AprsStation.Core.Position.RxLink.FromPath(g.Path, g.Medium == "IS"))
        {
            if (!seenL.Add(k + "|" + c)) continue; var lp = k == AprsStation.Core.Position.RxLink.Inet ? null : cache.Resolve(c, g.At);
            links.Add(new AprsStation.Core.Position.RxLink(k, c, e + " · " + Hms(g.At) + (g.Ext.Length > 0 ? " (" + g.Ext + ")" : ""), lp?.Lat, lp?.Lon, lp != null ? AprsStation.Core.Position.ReceiverFix.Describe(lp.Kind, lp.AtMs, lp.Source) : "", lp?.Kind ?? "", lp?.AtMs));
        }
        return s with { Origin = grp.All(g => g.Ext.Length > 0) ? "aprs.fi" : s.Origin, Medium = MediumOf(rf ? 1 : 0, ip ? 1 : 0), Path = primary.Path, Igate = ig, IgateLat = la, IgateLon = lo, Evidence = string.Join("\n", ev), Links = links };
    }

    /// <summary>Recorrido completo (base + log CSV de Dire Wolf). Las posiciones que Dire Wolf decodifico y la base no tiene se agregan como RF con origen «log»; una posicion de la base que solo figuraba por APRS-IS y tambien esta en el log
    /// pasa a «RF+IS» (con filtro Todos). Con filtro APRS-IS no se agrega nada del log. null si no hay base legible (y tampoco log).</summary>
    public static TrackResult? Track(string dbPath, string logDir, string call, DateTime sinceUtc, DateTime? untilUtc, AprsStation.Core.Position.TrackFilter filter, Func<string, (double Lat, double Lon)?>? known = null)
    {
        var r = SummaryTrackFull(dbPath, call, sinceUtc, untilUtc, filter, known);
        if (filter == AprsStation.Core.Position.TrackFilter.Is || string.IsNullOrWhiteSpace(logDir)) return r;
        var list = r?.Samples ?? new List<AprsStation.Core.Position.TrackSample>(); int added = 0;
        List<AprsStation.Core.Position.TrackSample> log; try { log = AprsStation.Core.Position.DireWolfLog.Read(logDir, call, sinceUtc); } catch (Exception) { log = new(); }
        foreach (var l in log)
        {
            if (untilUtc.HasValue && l.Utc > untilUtc.Value) continue;
            int k = list.FindIndex(d => (Math.Abs((d.Utc - l.Utc).TotalSeconds) <= 3 && AprsStation.Core.Position.StationTrack.DistanceM(d.Lat, d.Lon, l.Lat, l.Lon) < 30 && AprsStation.Core.Position.StationTrack.SameAlt(d, l)) || (d.Comment.Length > 0 && d.Comment == l.Comment && HasTransmissionStamp(d.Comment) && Math.Abs((d.Utc - l.Utc).TotalSeconds) <= 300));
            string line = "RF " + l.Utc.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "Z · log de Dire Wolf";
            if (k >= 0) { if (list[k].Medium == "IS") list[k] = list[k] with { Medium = "RF+IS", Evidence = list[k].Evidence + "\n" + line }; continue; }
            list.Add(l with { Origin = "log", Medium = "RF", Evidence = line + " (decodificada por Dire Wolf; no figura en la base)" }); added++;
        }
        list.Sort((x, y) => x.Utc.CompareTo(y.Utc));
        return new TrackResult(list, r?.Receptions ?? 0, r?.Truncated ?? false, added);
    }

    /// <summary>Estado de reenvio RF→APRS-IS de los paquetes recientes (sin duplicados), desde <paramref name="sinceUtc"/>; null si la base no tiene trazabilidad (esquema anterior): en ese caso NO se sabe nada.</summary>
    public static List<GateRow>? GateRecent(string dbPath, DateTime sinceUtc, int limit = 2000) => WithDb(dbPath, db => GateQueries.Recent(db, new DateTimeOffset(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(), limit));

    /// <summary>Historial persistente de mensajes (entrantes y salientes): los ultimos <paramref name="limit"/>, en orden cronologico. null si no hay base legible.</summary>
    public static List<MessageRow>? Messages(string dbPath, int limit = 500) => WithDb(dbPath, db =>
    {
        bool hasOwn = (db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('messages') WHERE name='own'") ?? 0) > 0;          // base creada antes del Encargo 03: sin identidad local
        var l = db.Query("SELECT id,direction,peer,text,msgno,transport,created_ms,updated_ms,state,attempts,detail," + (hasOwn ? "own" : "''") + " FROM messages ORDER BY created_ms DESC, rowid DESC LIMIT ?", Math.Clamp(limit, 1, 2000))
                  .Select(r => new MessageRow((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!, r[4] as string, (string)r[5]!, (long)r[6]!, (long)r[7]!, r[8] as string, (int)(long)r[9]!, (string)r[10]!, (string)(r[11] ?? ""))).ToList();
        for (int k = 0; k < l.Count; k++) if (l[k].Own.Length == 0) { var o = AttributeOwn(db, l[k]); if (o.Length > 0) l[k] = l[k] with { Own = o }; }          // solo con evidencia; nada se escribe en la base
        l.Reverse(); return l;
    });

    /// <summary>Identidad local de un mensaje ANTERIOR al registro de identidad, solo si hay evidencia en el propio historial: un mensaje recibido lleva en la trama guardada el destinatario (nuestro indicativo completo);
    /// uno enviado, el origen en el historial de TX. Sin evidencia devuelve «» (no se atribuye a ningun perfil). Solo lectura.</summary>
    public static string AttributeOwn(SqliteDb db, MessageRow m)
    {
        try
        {
            string peer = m.Peer ?? "", text = m.Text ?? ""; string tail = text + (m.MsgNo != null ? "{" + m.MsgNo : "");
            if (m.Direction == "IN")
            {
                var r = db.Query("SELECT trim(substr(CAST(p.info AS TEXT),2,9)) FROM packets p WHERE p.source=? COLLATE NOCASE AND p.last_ms BETWEEN ? AND ? AND substr(CAST(p.info AS TEXT),1,1)=':' AND substr(CAST(p.info AS TEXT),11,1)=':' AND substr(CAST(p.info AS TEXT),12)=? LIMIT 1", peer, m.CreatedMs - 600000, m.CreatedMs + 600000, tail);
                return r.Count > 0 && r[0][0] is string a ? a.ToUpperInvariant() : "";
            }
            var t = db.Query("SELECT upper(x.src) FROM tx_log x WHERE x.kind<>'Digipeat' AND CAST(x.content AS TEXT)=? AND COALESCE(x.requested_ms,x.updated_ms) BETWEEN ? AND ? LIMIT 1", ":" + peer.PadRight(9) + ":" + tail, m.CreatedMs - 600000, m.CreatedMs + 600000);
            return t.Count > 0 && t[0][0] is string s2 ? s2 : "";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>Todo el recorrido de un paquete unico, duplicados incluidos (hasta <see cref="GateQueries.MaxPerPacket"/>).</summary>
    public static List<GateRow>? GateForPacket(string dbPath, long packetId) => WithDb(dbPath, db => GateQueries.ForPacket(db, packetId));

    /// <summary>Contadores persistidos del periodo (indice por hora de recepcion). null si no hay trazabilidad en la base.</summary>
    public static GatePersisted? GateTotals(string dbPath, DateTime sinceUtc) => WithDb(dbPath, db => GateQueries.Totals(db, new DateTimeOffset(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds()));

    /// <summary>Recepciones de un paquete (las ultimas <see cref="MaxReceptions"/>), en orden cronologico.</summary>
    public static List<HistReception>? Receptions(string dbPath, long packetId) => WithDb(dbPath, db =>
        db.Query("SELECT at_ms,medium,path,hops,exact,audio_level FROM receptions WHERE packet_id=? ORDER BY at_ms DESC, id DESC LIMIT ?", packetId, MaxReceptions)
          .Select(r => new HistReception(Utc((long)r[0]!), (string)r[1]!, (string)r[2]!, r[3] is long h ? (int)h : null, (long)r[4]! != 0, r[5] as string)).Reverse().ToList());
}

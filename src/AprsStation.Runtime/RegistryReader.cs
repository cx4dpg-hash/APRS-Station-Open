using System.Globalization;
using System.Text;
using AprsStation.Core.Position;
using AprsStation.Core.Reporting;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

/// <summary>Clase de evento del Registro unificado. Cada una sale de UNA fuente persistente: recepciones (<c>receptions</c>), tx_log, mensajes salientes por APRS-IS (<c>messages</c>), gate_log y events (los envios y errores de PSK Reporter son una clase propia: no son transmisiones de radio).</summary>
public enum RegKind { RxRf = 0, RxIs = 1, TxRf = 2, TxIs = 3, Gate = 4, System = 5, Psk = 6 }

/// <summary>Una fila del Registro: UN evento registrado (no un paquete). Una misma trama recibida por RF y por APRS-IS, o dos veces por el mismo medio, son filas distintas (observaciones reales); nada se elimina por compartir contenido, indicativo,
/// coordenadas o marca temporal. <see cref="Level"/>: 0 correcto, 1 aviso, 2 error, 3 neutro.</summary>
public sealed record RegRow(string Src, long Id, string Ref, long TimeMs, RegKind Kind, string Call, string Dest, string Type, string Route, string Origin, string Status, int Level, string Content)
{
    public string Key => Src + ":" + Ref;
    public DateTimeOffset TimeUtc => DateTimeOffset.FromUnixTimeMilliseconds(TimeMs);
    public string EventText => Kind switch { RegKind.RxRf => "RX RF", RegKind.RxIs => "RX APRS-IS", RegKind.TxRf => "TX RF", RegKind.TxIs => "TX APRS-IS", RegKind.Gate => "Reenvío iGate", RegKind.Psk => "PSK Reporter", _ => "Sistema" };
}

/// <summary>Consulta del Registro. Todos los criterios se combinan (Y). Son FILTROS DE CONSULTA sobre lo ya almacenado: no cambian lo que se captura (suscripciones/filtros de APRS-IS) ni la politica de almacenamiento ni el mapa.</summary>
public sealed record RegFilter
{
    public long? FromMs { get; init; }
    public long? ToMs { get; init; }
    /// <summary>Techo de tiempo: ignora lo registrado DESPUES (consulta historica o pausa: el listado no cambia aunque lleguen eventos).</summary>
    public long? CeilingMs { get; init; }
    public IReadOnlyCollection<RegKind>? Kinds { get; init; }
    /// <summary>Actividad propia: todo lo de la operacion local (recepcion RF, TX, reenvios, sistema) y del trafico de APRS-IS solo lo que es de la estacion (su indicativo base) o va dirigido a ella.</summary>
    public bool OwnOnly { get; init; }
    public string OwnCall { get; init; } = "";
    public string Call { get; init; } = "";
    public string Dest { get; init; } = "";
    public string Type { get; init; } = "";
    public string Origin { get; init; } = "";
    public string Status { get; init; } = "";
    /// <summary>Origen segun la evidencia (una de <see cref="ActivityOrigin.Filters"/>); vacio = todos. Una sola definicion con el mapa y las estadisticas.</summary>
    public string Class { get; init; } = "";
    public string Text { get; init; } = "";
    /// <summary>Orden: t, kind, call, dest, type, route, origin, status. Siempre desempata por tiempo y clase para que el listado sea estable.</summary>
    public string OrderBy { get; init; } = "t";
    public bool Descending { get; init; } = true;
}

public sealed record RegCounts(long Total, long[] ByKind, long Packets, long Calls, long Cwop = 0);

/// <summary>Todo lo registrado de un evento (crudo, sin interpretar): la interfaz lo presenta en Detalle, Trama original y Eventos relacionados.</summary>
public sealed record RegRaw(RegRow Row, string Source, string Dest, string Path, byte[] Info, string Frame, string? AudioLevel, int? Hops, bool? Exact, long? PacketId, long? PacketFirstMs, long? PacketLastMs,
    List<RegReception> Receptions, List<GateRow> Gate, TxRow? Tx, List<TxObservation> Observations, MessageRow? Message, EventRow? Event, List<RegNear> Near)
{
    /// <summary>Decodificador de ESTA recepcion RF; null = no registrado (recepcion anterior a la 2.0.0-rc23) o no aplica.</summary>
    public string? Decoder { get; init; }
    /// <summary>El envio o error de PSK Reporter (solo en esa clase de evento).</summary>
    public PskLogEntry? Psk { get; init; }
    /// <summary>En un envio: las recepciones RF que contiene. En una recepcion RF: los envios que la contienen.</summary>
    public List<RegPsk> PskLinks { get; init; } = new();
}
/// <summary>Vinculo verificable entre un envio a PSK Reporter y una recepcion RF (misma hora exacta y mismo origen que anoto el motor). <see cref="Row"/> null = esa recepcion ya no esta en la base.</summary>
public sealed record RegPsk(long AtMs, string Text, RegRow? Row);
public sealed record RegReception(long Id, long AtMs, string Medium, string Path, int? Hops, bool Exact, string? AudioLevel);
/// <summary>Evento cercano en el tiempo sin vinculo verificable (se muestra como «probable», nunca como confirmado).</summary>
public sealed record RegNear(string Key, long AtMs, string Text, string Why);

public sealed record RegBounds(long? OldestMs, long? NewestMs, long Receptions, long Packets, long Events, long Tx, long Gate, long Messages, int RetainPacketDays, int RetainEventDays, long MaxBytes);

/// <summary>Registro unificado de actividad: lee DIRECTAMENTE de SQLite (solo lectura), con consultas paginadas por indice de tiempo; nunca carga la base en memoria. Una sola definicion de cada concepto:
/// <b>trama/paquete</b> = fila de <c>packets</c> (contenido unico), <b>observacion/recepcion</b> = fila de <c>receptions</c>, <b>evento</b> = una fila de este Registro.</summary>
public static partial class RegistryReader
{
    public const int DefaultPage = 100;

    private static T? With<T>(string path, Func<SqliteDb, T> f) where T : class { try { if (!File.Exists(path)) return null; using var db = Open(path); return f(db); } catch (Exception) { return null; } }

    /// <summary>Conexion de solo lectura con la vista de TX y la funcion de origen.</summary>
    private static SqliteDb Open(string path) { var db = SqliteDb.Open(path, readOnly: true); TxLogSql.View(db); Register(db); return db; }
    private static void Register(SqliteDb db)
    {
        db.CreateTextFunction("aprs_origin", 3, a => ActivityOrigin.Text(ActivityOrigin.Classify(a[0], a[1], a[2])));
        db.CreateTextFunction("aprs_psk", 2, a => PskField(PskLogEntry.FromJson(a[0]), a[1], a[0]));
    }

    private static string PskField(PskLogEntry? e, string field, string raw) => field switch
    {
        "call" => e?.Calls ?? "", "dest" => e?.Receiver ?? "", "route" => e == null || e.FrequencyHz == 0 ? "" : e.FrequencyText + " · " + PskReporterEncoder.Mode,
        "status" => e?.Result ?? "Registrado", _ => e?.Summary() ?? raw
    };

    private static T? WithN<T>(string path, Func<SqliteDb, T?> f) where T : class { try { if (!File.Exists(path)) return null; using var db = Open(path); return f(db); } catch (Exception) { return null; } }

    // ------------------------------------------------------------------ expresiones SQL comunes
    /// <summary>Tipo de paquete segun el DTI (primer byte de la informacion): UNA sola tabla para listado, filtro y exportacion.</summary>
    public static string TypeSql(string info) =>
        "CASE hex(substr(" + info + ",1,1)) WHEN '21' THEN 'Posición' WHEN '3D' THEN 'Posición' WHEN '2F' THEN 'Posición' WHEN '40' THEN 'Posición' WHEN '3A' THEN 'Mensaje' WHEN '3E' THEN 'Estado' WHEN '3B' THEN 'Objeto' WHEN '29' THEN 'Ítem' " +
        "WHEN '60' THEN 'Mic-E' WHEN '27' THEN 'Mic-E' WHEN '1C' THEN 'Mic-E' WHEN '1D' THEN 'Mic-E' WHEN '54' THEN 'Telemetría' WHEN '5F' THEN 'Clima' WHEN '7D' THEN 'Tercero' WHEN '' THEN 'Vacío' ELSE 'Otro' END";

    public static readonly string[] Types = { "Posición", "Mensaje", "Estado", "Objeto", "Ítem", "Mic-E", "Telemetría", "Clima", "Tercero", "Vacío", "Otro" };
    public static readonly string[] Origins = { "RF", "APRS-IS", "Local · RF", "Digipeater · RF", "Local · APRS-IS", "iGate", "PSK Reporter", "Sistema" };
    public static readonly string[] Statuses = { "Recibido", "Emitida (local)", "Repetida (local)", "En curso", "Cancelada", "Fallida", "Rechazada", "Escrito en APRS-IS", "Duplicado", "Rechazado", "En cola", "No escrito", "Sin determinar", "Confirmado", "Emitido sin ACK", "Esperando ACK", "Vencido", "Entregado a APRS-IS", "Registrado", "Error", "Caducada", "Entregada a TX", "Excluido", "Ruta rechazada", "Descartada", PskLogEntry.SentText };

    private static string Like(string s) => "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    private static string BaseCall(string c) { c = (c ?? "").Trim().ToUpperInvariant(); int i = c.IndexOf('-'); return i > 0 ? c.Substring(0, i) : c; }

    private sealed class Sub { public string Sql = ""; public List<object?> Args = new(); }

    private static readonly string[] EventLabel = { "Sistema", "APRS-IS", "Almacenamiento", "RX inválido", "IS→RF", "Baliza", "TX motor" };

    /// <summary>Sub-consulta de una clase de evento con TODOS los filtros aplicados dentro (los indices de tiempo se aprovechan). withRaw agrega la trama original (para exportar).</summary>
    /// <summary>Destinatario APRS de un mensaje (los 9 caracteres tras «:»): es DISTINTO del destino AX.25 (tocall del software, p. ej. APZAS1). Vacio si el paquete no es un mensaje.</summary>
    public static string AddresseeSql(string info) => "(CASE WHEN substr(" + info + ",1,1)=':' OR hex(substr(" + info + ",1,1))='3A' THEN trim(CAST(substr(" + info + ",2,9) AS TEXT)) ELSE '' END)";

    private static Sub Build(RegKind k, RegFilter f, bool withRaw, int variant = 0)
    {
        var s = new Sub(); long from = f.FromMs ?? 0, to = Math.Min(f.ToMs ?? long.MaxValue, f.CeilingMs ?? long.MaxValue);
        string destF = "", t, call, dest, type, route, origin, status, lvl, content, raw, from_, srcId, id, refc, kindN; string own = BaseCall(f.OwnCall);
        switch (k)
        {
            case RegKind.RxRf: case RegKind.RxIs:
                t = "r.at_ms"; call = "p.source"; string ad = AddresseeSql("p.info"); dest = "(CASE WHEN " + ad + "<>'' THEN " + ad + " ELSE p.dest END)"; destF = "(p.dest||' '||" + ad + ")"; type = TypeSql("p.info"); route = "r.path"; origin = k == RegKind.RxRf ? "'RF'" : "'APRS-IS'"; status = "'Recibido'"; lvl = "0"; content = "CAST(p.info AS TEXT)";
                raw = "p.source||'>'||p.dest||(CASE WHEN r.path<>'' THEN ','||r.path ELSE '' END)||':'||CAST(p.info AS TEXT)"; from_ = "receptions r JOIN packets p ON p.id=r.packet_id"; srcId = "'rx'"; id = "r.id"; refc = "CAST(r.id AS TEXT)"; kindN = ((int)k).ToString();
                s.Args.Add(k == RegKind.RxRf ? "RF" : "IS"); break;
            case RegKind.TxRf:
                t = "COALESCE(x.requested_ms,x.updated_ms)"; call = "x.src"; string adx = AddresseeSql("x.content"); dest = "(CASE WHEN " + adx + "<>'' THEN " + adx + " ELSE x.dest END)"; destF = "(x.dest||' '||" + adx + ")"; type = "x.ptype"; route = "x.via"; origin = "(CASE WHEN x.kind='Digipeat' THEN 'Digipeater · RF' ELSE 'Local · RF' END)";
                status = "(CASE WHEN x.kind='Digipeat' AND x.stage='finished' THEN 'Repetida (local)' WHEN x.kind='Digipeat' AND x.stage IN ('cancelled','refused') AND x.detail LIKE '%caducada%' THEN 'Caducada' ELSE CASE x.stage WHEN 'finished' THEN 'Emitida (local)' WHEN 'cancelled' THEN 'Cancelada' WHEN 'failed' THEN 'Fallida' WHEN 'refused' THEN 'Rechazada' ELSE 'En curso' END END)";
                lvl = "(CASE x.stage WHEN 'finished' THEN 0 WHEN 'cancelled' THEN 1 WHEN 'failed' THEN 2 WHEN 'refused' THEN 3 ELSE 1 END)"; content = "x.content"; raw = "x.frame"; from_ = "tx_all x"; srcId = "'tx'"; id = "x.rid"; refc = "x.op_id"; kindN = "2"; break;
            case RegKind.TxIs when variant == 1:
                {
                    string L = "substr(e.detail,instr(e.detail,'|')+1)", hdr = "substr(" + L + ",1,instr(" + L + ",':')-1)", dp = "substr(" + hdr + ",instr(" + hdr + ",'>')+1)", info = "substr(" + L + ",instr(" + L + ",':')+1)", adz = AddresseeSql(info);
                    t = "e.at_ms"; call = "substr(" + L + ",1,instr(" + L + ",'>')-1)"; string axd = "(CASE WHEN instr(" + dp + ",',')>0 THEN substr(" + dp + ",1,instr(" + dp + ",',')-1) ELSE " + dp + " END)"; dest = "(CASE WHEN " + adz + "<>'' THEN " + adz + " ELSE " + axd + " END)"; destF = "(" + axd + "||' '||" + adz + ")";
                    type = TypeSql(info); route = "(CASE WHEN instr(" + dp + ",',')>0 THEN substr(" + dp + ",instr(" + dp + ",',')+1) ELSE '' END)"; origin = "'Local · APRS-IS'"; status = "'Entregado a APRS-IS'"; lvl = "0"; content = L; raw = L; from_ = "events e"; srcId = "'evtx'"; id = "e.id"; refc = "CAST(e.id AS TEXT)"; kindN = "3"; break;
                }
            case RegKind.TxIs:
                t = "m.created_ms"; call = "'" + (f.OwnCall.Trim().Length > 0 ? f.OwnCall.Trim().ToUpperInvariant() : "(esta estación)").Replace("'", "''") + "'"; dest = "m.peer"; type = "'Mensaje'"; route = "''"; origin = "'Local · APRS-IS'";
                status = "(CASE m.state WHEN 'Acked' THEN 'Confirmado' WHEN 'Expired' THEN 'Vencido' WHEN 'Failed' THEN 'Fallida' WHEN 'Rejected' THEN 'Rechazada' WHEN 'Sent' THEN 'Emitido sin ACK' WHEN 'SentToTransport' THEN 'Esperando ACK' ELSE 'En curso' END)";
                lvl = "(CASE m.state WHEN 'Acked' THEN 0 WHEN 'Expired' THEN 1 WHEN 'Failed' THEN 2 WHEN 'Rejected' THEN 2 ELSE 1 END)"; content = "m.text"; raw = "m.text"; from_ = "messages m"; srcId = "'msg'"; id = "m.rowid"; refc = "m.id"; kindN = "3"; break;
            case RegKind.Gate:
                t = "g.rx_ms"; call = "g.source"; string adg = AddresseeSql("p.info"); dest = "(CASE WHEN " + adg + "<>'' THEN " + adg + " ELSE COALESCE(p.dest,'') END)"; destF = "(COALESCE(p.dest,'')||' '||" + adg + ")"; type = "COALESCE(" + TypeSql("p.info") + ",'')"; route = "g.route"; origin = "'iGate'";
                status = "(CASE g.stage WHEN 'written' THEN 'Escrito en APRS-IS' WHEN 'duplicate' THEN 'Duplicado' WHEN 'rejected' THEN 'Rechazado' WHEN 'queued' THEN 'En cola' WHEN 'notwritten' THEN 'No escrito' ELSE 'Sin determinar' END)";
                lvl = "(CASE g.stage WHEN 'written' THEN 0 WHEN 'duplicate' THEN 3 WHEN 'rejected' THEN 1 WHEN 'queued' THEN 1 WHEN 'notwritten' THEN 2 ELSE 1 END)"; content = "g.reason"; raw = "COALESCE(g.source||'>'||p.dest||(CASE WHEN g.route<>'' THEN ','||g.route ELSE '' END)||':'||CAST(p.info AS TEXT),'')"; from_ = "gate_log g LEFT JOIN packets p ON p.id=g.packet_id"; srcId = "'gate'"; id = "g.id"; refc = "CAST(g.id AS TEXT)"; kindN = "4"; break;
            case RegKind.Psk:
                t = "e.at_ms"; call = "aprs_psk(e.detail,'call')"; dest = "aprs_psk(e.detail,'dest')"; type = "'Informe'"; route = "aprs_psk(e.detail,'route')"; origin = "'PSK Reporter'"; status = "aprs_psk(e.detail,'status')";
                lvl = "(CASE aprs_psk(e.detail,'status') WHEN 'Error' THEN 2 ELSE 0 END)"; content = "aprs_psk(e.detail,'content')"; raw = "e.detail"; from_ = "events e"; srcId = "'psk'"; id = "e.id"; refc = "CAST(e.id AS TEXT)"; kindN = "6"; break;
            default:
                t = "e.at_ms"; call = "''"; dest = "''"; type = "(CASE e.kind WHEN 'Lifecycle' THEN 'Sistema' WHEN 'AprsIs' THEN 'APRS-IS' WHEN 'Storage' THEN 'Almacenamiento' WHEN 'RxInvalid' THEN 'RX inválido' WHEN 'IsToRf' THEN 'IS→RF' WHEN 'Beacon' THEN 'Baliza' WHEN 'Tx' THEN 'TX motor' WHEN 'Digi' THEN 'Digipeater' ELSE e.kind END)"; route = "''"; origin = "'Sistema'";
                status = "(CASE WHEN e.kind='Digi' AND e.detail LIKE 'REPITE%' THEN 'Entregada a TX' WHEN e.kind='Digi' AND e.detail LIKE 'DUPLICADO%' THEN 'Duplicado' WHEN e.kind='Digi' AND e.detail LIKE 'EXCLUIDO%' THEN 'Excluido' WHEN e.kind='Digi' AND e.detail LIKE 'RUTA%' THEN 'Ruta rechazada' WHEN e.kind='Digi' THEN 'Descartada' WHEN e.detail LIKE '%RECHAZAD%' OR e.detail LIKE '%rechaz%' THEN 'Rechazado' WHEN e.kind='RxInvalid' THEN 'Error' WHEN e.detail LIKE '%error%' OR e.detail LIKE '%fall%' OR e.detail LIKE '%Failed%' THEN 'Error' ELSE 'Registrado' END)";
                lvl = "(CASE WHEN e.kind='Digi' AND e.detail LIKE 'REPITE%' THEN 0 WHEN e.kind='Digi' THEN 3 WHEN e.detail LIKE '%RECHAZAD%' OR e.detail LIKE '%rechaz%' THEN 1 WHEN e.kind='RxInvalid' OR e.detail LIKE '%error%' OR e.detail LIKE '%fall%' OR e.detail LIKE '%Failed%' THEN 2 ELSE 3 END)"; content = "e.detail"; raw = "e.kind||': '||e.detail"; from_ = "events e"; srcId = "'evt'"; id = "e.id"; refc = "CAST(e.id AS TEXT)"; kindN = "5"; break;
        }
        var w = new List<string>();
        if (k == RegKind.RxRf || k == RegKind.RxIs) w.Add("r.medium=?");
        if (k == RegKind.TxIs && variant == 0) w.Add("m.direction='OUT' AND m.transport='IS'");
        if (k == RegKind.TxIs && variant == 1) w.Add("e.kind='TxIs'");
        if (k == RegKind.Psk) w.Add("e.kind='" + PskLogEntry.Kind + "'");
        if (k == RegKind.System) w.Add("e.kind<>'" + PskLogEntry.Kind + "'");
        if (k == RegKind.TxRf && f.Origin == "Digipeater · RF") w.Add("x.kind='Digipeat'");
        if (k == RegKind.TxRf && f.Origin == "Local · RF") w.Add("x.kind<>'Digipeat'");
        if (destF.Length == 0) destF = dest;
        w.Add(t + ">=?"); s.Args.Add(from); w.Add(t + "<=?"); s.Args.Add(to);
        if (f.Class.Length > 0)
        {
            if (k is RegKind.RxRf or RegKind.RxIs) { w.Add("aprs_origin(r.medium,r.path,?)=?"); s.Args.Add(f.OwnCall.Trim()); s.Args.Add(f.Class); }
            if (k == RegKind.TxRf) w.Add(f.Class == ActivityOrigin.RepeatText ? "x.kind='Digipeat'" : "x.kind<>'Digipeat'");
        }
        if (f.OwnOnly && k == RegKind.System) w.Add("e.kind<>'IsToRf'");      // las decisiones IS→RF son sobre trafico general de Internet (no operacion local): solo en la vista «Todo»
        if (f.OwnOnly)
        {
            if (k == RegKind.RxIs && f.Class.Length == 0) { w.Add("(p.source=? COLLATE NOCASE OR p.source LIKE ? OR (hex(substr(p.info,1,1))='3A' AND upper(CAST(substr(p.info,2,9) AS TEXT)) LIKE ?))"); s.Args.Add(own); s.Args.Add(own + "-%"); s.Args.Add(own + "%"); }
        }
        if (f.Call.Length > 0) { w.Add(call + " LIKE ? ESCAPE '\\'"); s.Args.Add(Like(f.Call.Trim())); }
        if (f.Dest.Length > 0) { w.Add(destF + " LIKE ? ESCAPE '\\'"); s.Args.Add(Like(f.Dest.Trim())); }
        if (f.Type.Length > 0) { w.Add(type + "=?"); s.Args.Add(f.Type); }
        if (f.Status.Length > 0) { w.Add(status + "=?"); s.Args.Add(f.Status); }
        if (f.Text.Length > 0) { string lk = Like(f.Text.Trim()); w.Add("(" + call + " LIKE ? ESCAPE '\\' OR " + destF + " LIKE ? ESCAPE '\\' OR " + content + " LIKE ? ESCAPE '\\')"); s.Args.Add(lk); s.Args.Add(lk); s.Args.Add(lk); }
        string select = srcId + " AS src," + id + " AS id," + refc + " AS ref," + t + " AS t," + kindN + " AS kind," + call + " AS call," + dest + " AS dest," + type + " AS type," + route + " AS route," + origin + " AS origin," + status + " AS status," + lvl + " AS lvl," + content + " AS content" + (withRaw ? "," + raw + " AS raw" : "");
        s.Sql = "SELECT " + select + " FROM " + from_ + " WHERE " + string.Join(" AND ", w);
        return s;
    }

    private static (string Sql, List<object?> Args) Union(RegFilter f, bool withRaw)
    {
        var kinds = f.Kinds == null || f.Kinds.Count == 0 ? Enum.GetValues<RegKind>() : f.Kinds.Distinct().ToArray(); var parts = new List<Sub>();
        if (f.Class.Length > 0) kinds = kinds.Intersect(KindsOf(f.Class)).ToArray();
        foreach (var k in kinds)
        {
            if (f.Origin.Length > 0 && OriginOf(k) != f.Origin && !(k == RegKind.TxRf && f.Origin == "Digipeater · RF")) continue;
            parts.Add(Build(k, f, withRaw)); if (k == RegKind.TxIs) parts.Add(Build(k, f, withRaw, 1));
        }
        if (parts.Count == 0) { var none = Build(RegKind.System, f with { FromMs = long.MaxValue, ToMs = long.MaxValue - 1 }, withRaw); parts.Add(none); }
        var args = new List<object?>(); foreach (var p in parts) args.AddRange(p.Args);
        return (string.Join(" UNION ALL ", parts.Select(p => p.Sql)), args);
    }

    private static RegKind[] KindsOf(string cls) => cls switch
    {
        ActivityOrigin.RfDirectText or ActivityOrigin.RfDigiText => new[] { RegKind.RxRf },
        ActivityOrigin.ExternalText or ActivityOrigin.IsDirectText or ActivityOrigin.OwnGateText => new[] { RegKind.RxIs },
        ActivityOrigin.UnknownText => new[] { RegKind.RxRf, RegKind.RxIs },
        ActivityOrigin.OwnTxText => new[] { RegKind.TxRf, RegKind.TxIs },
        ActivityOrigin.RepeatText => new[] { RegKind.TxRf },
        ActivityOrigin.SystemText => new[] { RegKind.System },
        _ => Array.Empty<RegKind>(),
    };

    private static string OriginOf(RegKind k) => k switch { RegKind.RxRf => "RF", RegKind.RxIs => "APRS-IS", RegKind.TxRf => "Local · RF", RegKind.TxIs => "Local · APRS-IS", RegKind.Gate => "iGate", RegKind.Psk => "PSK Reporter", _ => "Sistema" };

    private static string Order(RegFilter f)
    {
        string col = f.OrderBy switch { "kind" => "kind", "call" => "call COLLATE NOCASE", "dest" => "dest COLLATE NOCASE", "type" => "type", "route" => "route", "origin" => "origin", "status" => "status", _ => "t" };
        string d = f.Descending ? "DESC" : "ASC";
        return col == "t" ? "t " + d + ", kind ASC, id " + d : col + " " + d + ", t DESC, kind ASC, id DESC";
    }

    private static RegRow Row(object?[] r) => new((string)r[0]!, (long)r[1]!, (string)r[2]!, (long)r[3]!, (RegKind)(int)(long)r[4]!, (string)r[5]!, (string)r[6]!, (string)r[7]!, (string)r[8]!, (string)r[9]!, (string)r[10]!, (int)(long)r[11]!, (string)r[12]!);

    // ------------------------------------------------------------------ consultas
    /// <summary>Total de eventos del conjunto consultado (no de las filas visibles) y su desglose por clase. null si la base no se puede leer.</summary>
    public static RegCounts? Count(string dbPath, RegFilter f, bool detail = true) => With(dbPath, db => Count(db, f, detail));
    public static RegCounts Count(SqliteDb db, RegFilter f, bool detail = true)
    {
        Register(db);
        var (sql, args) = Union(f, false); var by = new long[7];
        foreach (var r in db.Query("SELECT kind,COUNT(*) FROM (" + sql + ") GROUP BY kind", args.ToArray())) by[(int)(long)r[0]!] = (long)r[1]!;
        long packets = 0, calls = 0; var rx = (f.Kinds == null || f.Kinds.Count == 0 ? new[] { RegKind.RxRf, RegKind.RxIs } : f.Kinds.Where(k => k is RegKind.RxRf or RegKind.RxIs).ToArray());
        if (detail && rx.Length > 0 && (f.Origin.Length == 0 || f.Origin is "RF" or "APRS-IS"))
        {
            var rf = f with { Kinds = rx }; var (s2, a2) = Union(rf, false); var res = db.Query("SELECT COUNT(DISTINCT call||'>'||dest||':'||content),COUNT(DISTINCT call) FROM (" + s2 + ")", a2.ToArray());
            if (res.Count > 0) { packets = (long)res[0][0]!; calls = (long)res[0][1]!; }
        }
        long cwop = 0; if (detail && (f.Kinds == null || f.Kinds.Count == 0 || f.Kinds.Contains(RegKind.RxIs)) && (f.Origin.Length == 0 || f.Origin == "APRS-IS")) { var cf = f with { Kinds = new[] { RegKind.RxIs } }; var (s3, a3) = Union(cf, false); var r3 = db.Query("SELECT COUNT(*) FROM (" + s3 + ") WHERE route LIKE '%CWOP%'", a3.ToArray()); if (r3.Count > 0) cwop = (long)r3[0][0]!; }
        return new RegCounts(by.Sum(), by, packets, calls, cwop);
    }

    /// <summary>Una pagina del listado (orden y desempate estables). offset/limit sobre el conjunto consultado.</summary>
    public static List<RegRow>? Page(string dbPath, RegFilter f, int offset, int limit) => With(dbPath, db => Page(db, f, offset, limit));
    public static List<RegRow> Page(SqliteDb db, RegFilter f, int offset, int limit)
    {
        Register(db);
        var (sql, args) = Union(f, false); args.Add(Math.Clamp(limit, 1, 5000)); args.Add(Math.Max(0, offset));
        return db.Query("SELECT src,id,ref,t,kind,call,dest,type,route,origin,status,lvl,content FROM (" + sql + ") ORDER BY " + Order(f) + " LIMIT ? OFFSET ?", args.ToArray()).Select(Row).ToList();
    }

    /// <summary>Posicion (0 = primera fila) que ocupa un evento en el listado ordenado por tiempo descendente de <paramref name="f"/>; null si no pertenece al conjunto. Permite saltar a un evento relacionado sin cargar nada mas.</summary>
    public static long? IndexOf(string dbPath, RegFilter f, RegRow row) => With(dbPath, db =>
    {
        var (sql, args) = Union(f with { OrderBy = "t", Descending = true }, false); long? res = null;
        var inSet = db.Query("SELECT COUNT(*) FROM (" + sql + ") WHERE src=? AND id=?", args.Concat(new object?[] { row.Src, row.Id }).ToArray());
        if (inSet.Count == 0 || (long)inSet[0][0]! == 0) return new long?[] { null };
        var r = db.Query("SELECT COUNT(*) FROM (" + sql + ") WHERE t>? OR (t=? AND kind<?) OR (t=? AND kind=? AND id>?)", args.Concat(new object?[] { row.TimeMs, row.TimeMs, (int)row.Kind, row.TimeMs, (int)row.Kind, row.Id }).ToArray());
        res = (long)r[0][0]!; return new[] { res };
    })?[0];

    /// <summary>true si el evento pertenece al conjunto filtrado (cualquier orden). Sirve para limpiar el detalle cuando un cambio de filtros lo deja fuera.</summary>
    public static bool IsMember(string dbPath, RegFilter f, RegRow row) => With(dbPath, db =>
    {
        var (sql, args) = Union(f, false); var r = db.Query("SELECT COUNT(*) FROM (" + sql + ") WHERE src=? AND id=?", args.Concat(new object?[] { row.Src, row.Id }).ToArray());
        return new bool[] { r.Count > 0 && (long)r[0][0]! > 0 };
    })?[0] ?? false;

    /// <summary>Exporta TODO el conjunto consultado, en bloques (sin tope de filas y sin cargarlo entero en memoria). Cada fila lleva la trama original disponible.</summary>
    public static long Export(string dbPath, RegFilter f, Action<RegRow, string> sink, Func<bool>? cancel = null)
    {
        long n = 0;
        try
        {
            if (!File.Exists(dbPath)) return 0; using var db = Open(dbPath); var (sql, args0) = Union(f, true); int off = 0;
            while (true)
            {
                var args = new List<object?>(args0) { 1000, off };
                var rows = db.Query("SELECT src,id,ref,t,kind,call,dest,type,route,origin,status,lvl,content,raw FROM (" + sql + ") ORDER BY " + Order(f) + " LIMIT ? OFFSET ?", args.ToArray());
                foreach (var r in rows) { sink(Row(r), (string)r[13]!); n++; }
                if (rows.Count < 1000 || (cancel != null && cancel())) break; off += 1000;
            }
        }
        catch (Exception) { }
        return n;
    }

    // ------------------------------------------------------------------ Comunicaciones (Encargo 03): la MISMA fuente que el Registro (receptions/packets), sin otra tabla de eventos APRS
    /// <summary>Mensaje general recibido: dirigido a CQ/ALL/QST o boletin (BLNn, NWSxxx). Una fila por OBSERVACION, con su medio.</summary>
    public sealed record BulletinRow(long Id, long AtMs, string Medium, string Source, string Addressee, string Text, string Path);
    private static string BulletinWhere(string ad) => "hex(substr(p.info,1,1))='3A' AND (" + ad + " IN ('CQ','ALL','QST') OR " + ad + " LIKE 'BLN%' OR " + ad + " LIKE 'NWS%')";
    public static List<BulletinRow>? Bulletins(string dbPath, int offset, int limit) => With(dbPath, db =>
    {
        string ad = AddresseeSql("p.info");
        return db.Query("SELECT r.id,r.at_ms,r.medium,p.source," + ad + ",substr(CAST(p.info AS TEXT),12),r.path FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE " + BulletinWhere(ad) + " ORDER BY r.at_ms DESC, r.id DESC LIMIT ? OFFSET ?", Math.Clamp(limit, 1, 2000), Math.Max(0, offset))
            .Select(r => new BulletinRow((long)r[0]!, (long)r[1]!, (string)r[2]!, (string)r[3]!, (string)r[4]!, (string)r[5]!, (string)r[6]!)).ToList();
    });
    public static long? BulletinCount(string dbPath) => With(dbPath, db => { string ad = AddresseeSql("p.info"); var r = db.Query("SELECT COUNT(*) FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE " + BulletinWhere(ad)); return new long?[] { r.Count > 0 ? (long)r[0][0]! : 0 }; })?[0];

    /// <summary>Medios por los que se OBSERVO un mensaje recibido (misma linea APRS: origen, destinatario, texto e id) cerca de su hora: solo lo que consta en las recepciones. Un mensaje visto por APRS-IS puede haberse originado por RF en otra estacion: eso NO se puede acreditar aqui.</summary>
    public static (int Rf, int Is) MessageMedia(string dbPath, string peer, string own, string text, string? msgNo, long atMs)
    {
        try
        {
            if (!File.Exists(dbPath)) return (0, 0); using var db = SqliteDb.Open(dbPath, readOnly: true); TxLogSql.View(db); string info = ":" + own.PadRight(9) + ":" + text + (msgNo != null ? "{" + msgNo : ""); int rf = 0, isr = 0;
            foreach (var r in db.Query("SELECT r.medium,COUNT(*) FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE p.source=? COLLATE NOCASE AND CAST(p.info AS TEXT)=? AND r.at_ms BETWEEN ? AND ? GROUP BY r.medium", peer, info, atMs - 600000, atMs + 600000)) { if ((string)r[0]! == "RF") rf = (int)(long)r[1]!; else isr = (int)(long)r[1]!; }
            return (rf, isr);
        }
        catch (Exception) { return (0, 0); }
    }

    /// <summary>ACK/REJ recibidos de <paramref name="peer"/> (indicativo completo) para el mensaje numerado <paramref name="msgNo"/> que le enviamos desde <paramref name="own"/>, entre dos instantes: solo lo que consta en las
    /// recepciones, con el medio de CADA observacion. No se infiere nada: si no hay filas, no hay evidencia.</summary>
    public sealed record AckRow(long AtMs, string Medium, string Kind);
    public static List<AckRow> Acks(string dbPath, string peer, string own, string msgNo, long fromMs, long toMs)
    {
        var l = new List<AckRow>();
        try
        {
            if (!File.Exists(dbPath) || string.IsNullOrEmpty(msgNo)) return l; using var db = SqliteDb.Open(dbPath, readOnly: true); TxLogSql.View(db);
            foreach (var kind in new[] { "ack", "rej" })
            {
                string info = ":" + own.PadRight(9) + ":" + kind + msgNo;
                foreach (var r in db.Query("SELECT r.at_ms,r.medium FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE p.source=? COLLATE NOCASE AND CAST(p.info AS TEXT)=? AND r.at_ms BETWEEN ? AND ? ORDER BY r.at_ms", peer, info, fromMs, toMs))
                    l.Add(new AckRow((long)r[0]!, (string)r[1]!, kind));
            }
        }
        catch (Exception) { }
        return l;
    }

    /// <summary>ACK propios: los ACK que ESTA estacion emitio para un mensaje recibido de <paramref name="peer"/> con identificador <paramref name="msgNo"/>. Por APRS-IS, la linea que acepto el cliente (evento «TxIs»); por RF, la operacion del historial de TX
    /// (con su etapa real: «finished» = emitida; otra etapa se informa tal cual, no se da por emitida). El REJ propio no existe: la aplicacion no emite REJ. Solo lectura; sin filas = sin evidencia.</summary>
    public sealed record OwnAckRow(long AtMs, string Medium, string Kind, string State);
    public static List<OwnAckRow> OwnAcks(string dbPath, string peer, string msgNo, long fromMs, long toMs)
    {
        var l = new List<OwnAckRow>();
        try
        {
            if (!File.Exists(dbPath) || string.IsNullOrEmpty(msgNo) || string.IsNullOrEmpty(peer)) return l; using var db = SqliteDb.Open(dbPath, readOnly: true); TxLogSql.View(db); string tail = ":" + peer.ToUpperInvariant().PadRight(9) + ":ack" + msgNo;
            if (!System.Text.RegularExpressions.Regex.IsMatch(peer, "^[A-Za-z0-9-]{1,9}$") || !System.Text.RegularExpressions.Regex.IsMatch(msgNo, "^[A-Za-z0-9]{1,5}$")) return l;      // sin comodines LIKE posibles
            foreach (var r in db.Query("SELECT at_ms FROM events WHERE kind='TxIs' AND at_ms BETWEEN ? AND ? AND detail LIKE ? ORDER BY at_ms", fromMs, toMs, "%" + tail))
                l.Add(new OwnAckRow((long)r[0]!, "IS", "ack", "enviado a APRS-IS"));
            foreach (var r in db.Query("SELECT COALESCE(ended_ms,updated_ms),stage FROM tx_log WHERE kind<>'Digipeat' AND frame LIKE ? AND requested_ms BETWEEN ? AND ? ORDER BY requested_ms", "%" + tail, fromMs, toMs))
                l.Add(new OwnAckRow((long)r[0]!, "RF", "ack", (string)r[1]! == "finished" ? "emitido por RF" : "etapa: " + (string)r[1]!));
        }
        catch (Exception) { }
        return l;
    }

    /// <summary>Marca barata de cambios de TODAS las fuentes del Registro: si no cambia, no hay nada nuevo que leer.</summary>
    public static string? Stamp(string dbPath) => With(dbPath, db =>
    {
        var r = db.Query("SELECT (SELECT COALESCE(MAX(id),0) FROM receptions),(SELECT COALESCE(MAX(updated_ms),0)||'/'||COUNT(*) FROM tx_all),(SELECT COALESCE(MAX(id),0)||'/'||COALESCE(MAX(ended_ms),0) FROM gate_log),(SELECT COALESCE(MAX(id),0) FROM events),(SELECT COALESCE(MAX(updated_ms),0)||'/'||COUNT(*) FROM messages)");
        return r.Count == 0 ? "" : string.Join("|", r[0].Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)));
    });

    /// <summary>Cuantos eventos hay registrados DESPUES de un instante (para «N nuevos» mientras la vista esta pausada).</summary>
    public static long? CountSince(string dbPath, RegFilter f, long ceilingMs) { var c = Count(dbPath, f with { CeilingMs = null, FromMs = Math.Max(f.FromMs ?? 0, ceilingMs + 1) }); return c?.Total; }

    /// <summary>Estadisticas operativas (tabla <c>stats</c>, dia UTC): suma por clave de un dia (o de todos). Es OTRA fuente que el Registro: sus claves tienen alcance de dia UTC y definiciones propias.</summary>
    public static Dictionary<string, long>? StatsTotals(string dbPath, string? dayUtc) => WithN(dbPath, db =>
    {
        var d = new Dictionary<string, long>(); foreach (var r in dayUtc == null ? db.Query("SELECT key,SUM(value) FROM stats GROUP BY key") : db.Query("SELECT key,SUM(value) FROM stats WHERE day=? GROUP BY key", dayUtc)) d[(string)r[0]!] = (long)r[1]!; return d;
    });

    /// <summary>Limites reales de lo almacenado y la politica de retencion vigente en el codigo (para distinguir «no recibido», «no almacenado» y «vencido»).</summary>
    public static RegBounds? Bounds(string dbPath, StoreOptions? o = null) => With(dbPath, db =>
    {
        o ??= StoreOptions.FromDataDir(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dbPath)) ?? ""); long? min = null, max = null;
        void M(string sql) { var r = db.Query(sql); if (r.Count > 0 && r[0].Length > 1) { if (r[0][0] is long a) min = min == null ? a : Math.Min(min.Value, a); if (r[0][1] is long b) max = max == null ? b : Math.Max(max.Value, b); } }
        M("SELECT MIN(at_ms),MAX(at_ms) FROM receptions"); M("SELECT MIN(at_ms),MAX(at_ms) FROM events"); M("SELECT MIN(COALESCE(requested_ms,updated_ms)),MAX(COALESCE(requested_ms,updated_ms)) FROM tx_all"); M("SELECT MIN(rx_ms),MAX(rx_ms) FROM gate_log");
        long C(string t) => db.ScalarLong("SELECT COUNT(*) FROM " + t) ?? 0;
        return new RegBounds(min, max, C("receptions"), C("packets"), C("events"), C("tx_all"), C("gate_log"), C("messages"), o.RetainPacketDays, o.RetainEventDays, o.MaxBytes);
    });

    // ------------------------------------------------------------------ ficha comun (Mapa y Registro)
    /// <summary>Ultimas recepciones de UNA estacion (indicativo exacto), de la mas reciente a la mas antigua. <paramref name="medium"/>: null = ambos, «RF» o «IS».</summary>
    public static List<RegRow> StationReceptions(string dbPath, string call, string? medium, int limit = 200) => With(dbPath, db =>
    {
        var l = new List<RegRow>(); var args = new List<object?> { (call ?? "").ToUpperInvariant() }; if (medium != null) args.Add(medium); args.Add(Math.Clamp(limit, 1, 1000));
        foreach (var r in db.Query("SELECT r.id,r.at_ms,r.medium,p.source,p.dest," + TypeSql("p.info") + ",r.path,CAST(p.info AS TEXT) FROM packets p JOIN receptions r ON r.packet_id=p.id WHERE p.source=?" + (medium != null ? " AND r.medium=?" : "") + " ORDER BY r.at_ms DESC, r.id DESC LIMIT ?", args.ToArray()))
        {
            bool rf = (string)r[2]! == "RF";
            l.Add(new RegRow("rx", (long)r[0]!, Convert.ToString((long)r[0]!, CultureInfo.InvariantCulture)!, (long)r[1]!, rf ? RegKind.RxRf : RegKind.RxIs, (string)r[3]!, (string)r[4]!, (string)r[5]!, (string)r[6]!, rf ? "RF" : "APRS-IS", "Recibido", 0, (string)r[7]!));
        }
        return l;
    }) ?? new List<RegRow>();

    /// <summary>Definiciones de telemetria publicadas por la PROPIA estacion (mensajes a si misma): por cada clase, la ultima anterior a <paramref name="atMs"/> o, si no hay, la mas cercana posterior (Later = true).</summary>
    public static (TelemetryDefinitions Defs, bool Later) Telemetry(string dbPath, string call, long atMs)
    {
        var defs = TelemetryDefinitions.None; bool later = false;
        try
        {
            if (!File.Exists(dbPath) || string.IsNullOrEmpty(call)) return (defs, false); using var db = SqliteDb.Open(dbPath, readOnly: true);
            string head = ":" + call.ToUpperInvariant().PadRight(9) + ":";
            foreach (var kind in new[] { "PARM.", "UNIT.", "EQNS.", "BITS." })
            {
                var r = db.Query("SELECT CAST(info AS TEXT),first_ms FROM packets WHERE source=? AND substr(CAST(info AS TEXT),1,16)=? ORDER BY (first_ms<=?) DESC, abs(first_ms-?) LIMIT 1", call.ToUpperInvariant(), head + kind, atMs, atMs);
                if (r.Count == 0) continue;
                var text = (string)r[0][0]!; int id = text.IndexOf('{', head.Length); defs = defs.With(id > 0 ? text.Substring(head.Length, id - head.Length) : text.Substring(head.Length)); if ((long)r[0][1]! > atMs) later = true;
            }
        }
        catch (Exception) { }
        return (defs, later);
    }

    // ------------------------------------------------------------------ detalle de un evento
    public static RegRaw? Detail(string dbPath, RegRow row) => WithN(dbPath, db =>
    {
        PskLogEntry? psk = null; var pskLinks = new List<RegPsk>();
        var rec = new List<RegReception>(); var gate = new List<GateRow>(); var obs = new List<TxObservation>(); var near = new List<RegNear>();
        string source = row.Call, dest = row.Dest, path = row.Route, frame = ""; byte[] info = Array.Empty<byte>(); string? lvl = null, decoder = null; int? hops = null; bool? exact = null; long? pid = null, pf = null, pl = null; TxRow? tx = null; MessageRow? msg = null; EventRow? ev = null;
        void LoadPacket(long id)
        {
            var p = db.Query("SELECT source,dest,info,first_ms,last_ms FROM packets WHERE id=?", id); if (p.Count == 0) return;
            source = (string)p[0][0]!; dest = (string)p[0][1]!; info = (byte[])p[0][2]!; pf = (long)p[0][3]!; pl = (long)p[0][4]!; pid = id;
            foreach (var r in db.Query("SELECT id,at_ms,medium,path,hops,exact,audio_level FROM receptions WHERE packet_id=? ORDER BY at_ms DESC, id DESC LIMIT 200", id))
                rec.Add(new RegReception((long)r[0]!, (long)r[1]!, (string)r[2]!, (string)r[3]!, r[4] is long h ? (int?)h : null, (long)r[5]! != 0, r[6] as string));
            gate.AddRange(GateQueries.ForPacket(db, id));
        }
        switch (row.Src)
        {
            case "rx":
                {
                    var r = db.Query("SELECT packet_id,path,hops,exact,audio_level FROM receptions WHERE id=?", row.Id); if (r.Count == 0) return null;
                    if ((db.ScalarLong("SELECT COUNT(*) FROM pragma_table_info('receptions') WHERE name='decoder'") ?? 0) > 0) { var dr = db.Query("SELECT decoder FROM receptions WHERE id=?", row.Id); if (dr.Count > 0) decoder = dr[0][0] as string; }
                    path = (string)r[0][1]!; hops = r[0][2] is long h ? (int?)h : null; exact = (long)r[0][3]! != 0; lvl = r[0][4] as string; LoadPacket((long)r[0][0]!);
                    if (row.Kind == RegKind.RxRf) pskLinks.AddRange(SendsWith(db, row.TimeMs, source));
                    frame = source + ">" + dest + (path.Length > 0 ? "," + path : "") + ":" + Encoding.Latin1.GetString(info); break;
                }
            case "gate":
                {
                    var g = db.Query("SELECT packet_id FROM gate_log WHERE id=?", row.Id); if (g.Count > 0 && g[0][0] is long pk) LoadPacket(pk); path = row.Route; source = row.Call;
                    if (info.Length > 0) frame = source + ">" + dest + (path.Length > 0 ? "," + path : "") + ":" + Encoding.Latin1.GetString(info); break;
                }
            case "tx":
                {
                    tx = TxQueries.Get(db, row.Ref); if (tx != null)
                    {
                        source = tx.Source; dest = tx.Dest; path = tx.Via; frame = tx.Frame; info = Encoding.UTF8.GetBytes(tx.Content);
                        SqliteDb? mon = null; try { var mp = MonitorStore.PathFor(dbPath); if (File.Exists(mp)) mon = SqliteDb.Open(mp, readOnly: true); } catch (Exception) { mon = null; }
                        try { var d = TxTracking.Correlate(db, new[] { tx }, mon); if (d.TryGetValue(tx.OpId, out var l)) obs = l; } finally { mon?.Dispose(); }
                        long at = tx.RequestedMs ?? tx.UpdatedMs;
                        foreach (var e in db.Query("SELECT id,at_ms,kind,detail FROM events WHERE at_ms BETWEEN ? AND ? AND kind IN ('Beacon','Tx') ORDER BY at_ms LIMIT 12", at - 15000, (tx.EndedMs ?? at) + 15000))
                            near.Add(new RegNear("evt:" + e[0], (long)e[1]!, (string)e[2]! + ": " + (string)e[3]!, "mismo intervalo (±15 s); sin identificador común"));
                        if (tx.PacketType == "Mensaje")
                            foreach (var m in db.Query("SELECT id,created_ms,peer,text,state FROM messages WHERE direction='OUT' AND transport='RF' AND text=? AND created_ms BETWEEN ? AND ? LIMIT 5", tx.Content, at - 60000, at + 60000))
                                near.Add(new RegNear("msg:" + m[0], (long)m[1]!, "Mensaje a " + m[2] + " · estado " + (m[4] as string ?? "—"), "mismo texto (±60 s); sin identificador común"));
                    }
                    break;
                }
            case "msg":
                {
                    var m = db.Query("SELECT id,direction,peer,text,msgno,transport,created_ms,updated_ms,state,attempts,detail FROM messages WHERE rowid=?", row.Id);
                    if (m.Count > 0) { var x = m[0]; msg = new MessageRow((string)x[0]!, (string)x[1]!, (string)x[2]!, (string)x[3]!, x[4] as string, (string)x[5]!, (long)x[6]!, (long)x[7]!, x[8] as string, (int)(long)x[9]!, (string)x[10]!); dest = msg.Peer; info = Encoding.UTF8.GetBytes(msg.Text); frame = ""; }
                    break;
                }
            case "evtx":
                {
                    var e = db.Query("SELECT id,at_ms,kind,detail FROM events WHERE id=?", row.Id); if (e.Count == 0) return null; ev = new EventRow((long)e[0][0]!, (long)e[0][1]!, (string)e[0][2]!, (string)e[0][3]!);
                    string d = ev.Detail; int bar = d.IndexOf('|'); frame = bar >= 0 ? d.Substring(bar + 1) : d; int gt = frame.IndexOf('>'), co = frame.IndexOf(':');
                    if (gt > 0 && co > gt) { source = frame.Substring(0, gt); string dp = frame.Substring(gt + 1, co - gt - 1); int cm = dp.IndexOf(','); dest = cm >= 0 ? dp.Substring(0, cm) : dp; path = cm >= 0 ? dp.Substring(cm + 1) : ""; info = Encoding.Latin1.GetBytes(frame.Substring(co + 1)); }
                    break;
                }
            case "psk":
                {
                    var e = db.Query("SELECT id,at_ms,kind,detail FROM events WHERE id=?", row.Id); if (e.Count == 0) return null; ev = new EventRow((long)e[0][0]!, (long)e[0][1]!, (string)e[0][2]!, (string)e[0][3]!);
                    psk = PskLogEntry.FromJson(ev.Detail); source = row.Call; dest = row.Dest; path = "";
                    if (psk != null) foreach (var s in psk.Spots) pskLinks.Add(ReceptionOf(db, s));
                    break;
                }
            default:
                {
                    var e = db.Query("SELECT id,at_ms,kind,detail FROM events WHERE id=?", row.Id); if (e.Count == 0) return null; ev = new EventRow((long)e[0][0]!, (long)e[0][1]!, (string)e[0][2]!, (string)e[0][3]!); info = Encoding.UTF8.GetBytes(ev.Detail);
                    if (ev.Kind == "Beacon")
                        foreach (var x in db.Query("SELECT rid,op_id,requested_ms,description,stage FROM tx_all WHERE requested_ms BETWEEN ? AND ? ORDER BY requested_ms LIMIT 5", ev.AtMs - 15000, ev.AtMs + 15000))
                            near.Add(new RegNear("tx:" + x[1], (long)x[2]!, "TX " + x[3] + " · " + x[4], "mismo intervalo (±15 s); sin identificador común"));
                    break;
                }
        }
        return new RegRaw(row, source, dest, path, info, frame, lvl, hops, exact, pid, pf, pl, rec, gate, tx, obs, msg, ev, near) { Decoder = decoder, Psk = psk, PskLinks = pskLinks };
    });

    /// <summary>La recepcion RF que acredita una estacion informada: la que el motor anoto (misma hora y mismo origen).</summary>
    private static RegPsk ReceptionOf(SqliteDb db, PskLogSpot s)
    {
        var why = s.Call + (s.ViaDigipeater ? " (último digipeater) en la trama de " + s.Source : " oída directamente") + " · " + s.Source + ">" + s.Dest + (s.Path.Length > 0 ? "," + s.Path : "");
        var r = db.Query("SELECT r.id,r.path,p.source,p.dest FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.at_ms=? AND r.medium='RF' AND p.source=? COLLATE NOCASE ORDER BY r.id LIMIT 1", s.HeardMs, s.Source);
        if (r.Count == 0) return new RegPsk(s.HeardMs, why + " · la recepción ya no está en la base", null);
        long id = (long)r[0][0]!;
        return new RegPsk(s.HeardMs, why, new RegRow("rx", id, Convert.ToString(id, CultureInfo.InvariantCulture)!, s.HeardMs, RegKind.RxRf, (string)r[0][2]!, (string)r[0][3]!, "", (string)r[0][1]!, "RF", "Recibido", 0, ""));
    }

    /// <summary>Los envios (y fallos de envio) que contienen la recepcion RF de <paramref name="source"/> a esa hora. El envio es posterior: como mucho un dia.</summary>
    private static List<RegPsk> SendsWith(SqliteDb db, long heardMs, string source)
    {
        var l = new List<RegPsk>();
        foreach (var e in db.Query("SELECT id,at_ms,detail FROM events WHERE kind=? AND at_ms BETWEEN ? AND ? ORDER BY at_ms LIMIT 2000", PskLogEntry.Kind, heardMs - 5000, heardMs + 86400000L))
        {
            var x = PskLogEntry.FromJson((string)e[2]!); var s = x?.Spots.FirstOrDefault(v => v.HeardMs == heardMs && string.Equals(v.Source, source, StringComparison.OrdinalIgnoreCase));
            if (x == null || s == null) continue;
            long id = (long)e[0]!, at = (long)e[1]!;
            l.Add(new RegPsk(at, x.Result + (x.Failed ? ": " + x.Error : "") + " · informa " + s.Call + " → receptor " + x.Receiver + " · " + x.FrequencyText,
                new RegRow("psk", id, Convert.ToString(id, CultureInfo.InvariantCulture)!, at, RegKind.Psk, x.Calls, x.Receiver, "Informe", "", "PSK Reporter", x.Result, x.Failed ? 2 : 0, x.Summary())));
        }
        return l;
    }
}

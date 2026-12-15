using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Storage;

/// <summary>Fila del historial de TX (tabla <c>tx_log</c>, una por operacion). Fechas en milisegundos UTC; null = no registrado / desconocido (nunca se inventa). «transmitido» = audio entregado y PTT liberado
/// LOCALMENTE: no implica que otra estacion lo recibiera. <see cref="Unknown"/> lista los campos que una operacion historica no permite recuperar.</summary>
public sealed record TxRow(string OpId, string Origin, string Kind, string Description, string Frame, string Source, string Dest, string Via, string PacketType, string Content,
    double? FrequencyMhz, string? AudioDevice, string? AudioChannel, string? PttMethod, string? PttPort, bool? PttInvert, int? LevelPercent, long? PlannedMs,
    long? RequestedMs, long? PttOnMs, long? AudioStartMs, long? AudioEndMs, long? EndedMs, string Stage, string? PttResult, string? AudioResult, string Detail, bool Simulated, string Unknown, long UpdatedMs)
{
    public bool IsHistorical => Origin == "historical";
    public bool IsFinal => Stage is "finished" or "cancelled" or "failed" or "refused";
    public DateTimeOffset? RequestedUtc => RequestedMs is long m ? DateTimeOffset.FromUnixTimeMilliseconds(m) : null;
    /// <summary>Tiempo con el PTT activo (activacion → fin): solo si se conocen ambos extremos.</summary>
    public double? KeyedSeconds => PttOnMs is long a && EndedMs is long b && b >= a ? (b - a) / 1000.0 : null;
    public double? AudioSeconds => AudioStartMs is long a && AudioEndMs is long b && b >= a ? (b - a) / 1000.0 : null;
    /// <summary>Clasificacion para la interfaz: «completada» (finalizada localmente), «cancelada», «fallida», «rechazada», o «en curso».</summary>
    public string Result => Stage switch { "finished" => "completada", "cancelled" => "cancelada", "failed" => "fallida", "refused" => "rechazada", _ => "en curso" };
}

public sealed record TxQuery(long? FromMs = null, long? ToMs = null, string? Kind = null, string? Result = null, string? Text = null, string? Origin = null, int Limit = 300, bool? Digipeat = null);

public static class TxLogSql
{
    public const string Schema = @"
CREATE TABLE IF NOT EXISTS tx_log(op_id TEXT PRIMARY KEY, origin TEXT NOT NULL CHECK(origin IN ('live','historical')), kind TEXT NOT NULL, description TEXT NOT NULL, frame TEXT NOT NULL, src TEXT NOT NULL, dest TEXT NOT NULL, via TEXT NOT NULL,
  ptype TEXT NOT NULL, content TEXT NOT NULL, freq_mhz REAL, audio_dev TEXT, audio_ch TEXT, ptt_method TEXT, ptt_port TEXT, ptt_invert INTEGER, level_pct INTEGER, planned_ms INTEGER,
  requested_ms INTEGER, ptt_on_ms INTEGER, audio_start_ms INTEGER, audio_end_ms INTEGER, ended_ms INTEGER,
  stage TEXT NOT NULL CHECK(stage IN ('requested','started','audio','audio_done','finished','cancelled','failed','refused')), stage_rank INTEGER NOT NULL,
  ptt_result TEXT, audio_result TEXT, detail TEXT NOT NULL, simulated INTEGER NOT NULL, unknown TEXT NOT NULL, updated_ms INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS tx_log_requested ON tx_log(requested_ms);
CREATE INDEX IF NOT EXISTS tx_log_updated ON tx_log(updated_ms);
CREATE INDEX IF NOT EXISTS tx_log_stage ON tx_log(stage, requested_ms);
";

    /// <summary>Las retransmisiones del digipeater (paquetes de OTRAS estaciones) viven en su propia tabla, <c>tx_digi</c>: las versiones anteriores solo leen <c>tx_log</c> y las mostrarian como emisiones propias.
    /// Mismo esquema; <c>user_version</c> no cambia (una version anterior sigue abriendo la base y conserva la tabla sin tocarla).</summary>
    public const string DigiKind = "Digipeat";

    /// <summary>Crea <c>tx_digi</c> y traslada a ella cualquier retransmision que estuviera en <c>tx_log</c> (escrita por una candidata que aun no la separaba). Idempotente y en una transaccion.</summary>
    public static void EnsureDigiTable(SqliteDb db)
    {
        db.Execute("BEGIN IMMEDIATE");
        try
        {
            int a = Schema.IndexOf("CREATE TABLE", StringComparison.Ordinal), b = Schema.IndexOf("CREATE INDEX", StringComparison.Ordinal);
            db.Script(Schema.Substring(a, b - a).Replace("tx_log(", "tx_digi(") + "CREATE INDEX IF NOT EXISTS tx_digi_requested ON tx_digi(requested_ms);");
            db.Execute("INSERT OR IGNORE INTO tx_digi SELECT * FROM tx_log WHERE kind=?", DigiKind);
            db.Execute("DELETE FROM tx_log WHERE kind=? AND op_id IN (SELECT op_id FROM tx_digi)", DigiKind);
            db.Execute("COMMIT");
        }
        catch { try { db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
    }

    /// <summary>Define en ESTA conexion la vista temporal <c>tx_all</c> (emisiones propias + retransmisiones), por la que pasan todas las lecturas. Vale tambien en solo lectura y con bases anteriores sin <c>tx_digi</c>.
    /// <c>rid</c> identifica la fila de forma unica entre las dos tablas.</summary>
    public static void View(SqliteDb db)
    {
        bool Has(string t) => (db.ScalarLong("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='" + t + "'") ?? 0) > 0;
        if (!Has("tx_log")) return;
        db.Execute("CREATE TEMP VIEW IF NOT EXISTS tx_all AS SELECT rowid AS rid, * FROM tx_log" + (Has("tx_digi") ? " UNION ALL SELECT rowid + 1099511627776 AS rid, * FROM tx_digi" : ""));
    }

    public static (string Stage, int Rank) Of(TxActivityStage s) => s switch
    {
        TxActivityStage.Requested => ("requested", 1), TxActivityStage.PttOn => ("started", 2), TxActivityStage.AudioDelivered => ("audio", 3), TxActivityStage.AudioDone => ("audio_done", 4),
        TxActivityStage.Finished => ("finished", 9), TxActivityStage.Cancelled => ("cancelled", 9), TxActivityStage.Failed => ("failed", 9), _ => ("refused", 9)
    };

    public const string Cols = "op_id,origin,kind,description,frame,src,dest,via,ptype,content,freq_mhz,audio_dev,audio_ch,ptt_method,ptt_port,ptt_invert,level_pct,planned_ms,requested_ms,ptt_on_ms,audio_start_ms,audio_end_ms,ended_ms,stage,ptt_result,audio_result,detail,simulated,unknown,updated_ms";

    public static TxRow Row(object?[] r)
    {
        long? L(int i) => r[i] as long?; string S(int i) => r[i] as string ?? ""; string? N(int i) => r[i] as string;
        return new TxRow((string)r[0]!, S(1), S(2), S(3), S(4), S(5), S(6), S(7), S(8), S(9), r[10] as double?, N(11), N(12), N(13), N(14), L(15) is long inv ? inv != 0 : null, (int?)L(16), L(17),
            L(18), L(19), L(20), L(21), L(22), S(23), N(24), N(25), S(26), (L(27) ?? 0) != 0, S(28), L(29) ?? 0);
    }
}

public sealed partial class StationStore
{
    /// <summary>Fusiona un hecho de TX en la fila de su operacion (una fila por <c>op_id</c>: reenviar el mismo hecho no duplica). Las etapas no retroceden; los campos ya conocidos no se pierden.</summary>
    internal void UpsertTx(TxActivityEvent e)
    {
        var (stage, rank) = TxLogSql.Of(e.Stage); long at = e.At.ToUnixTimeMilliseconds(); var c = e.Context; bool fin = rank == 9;
        long? req = e.Stage is TxActivityStage.Requested or TxActivityStage.Refused ? at : null;
        long? pttOn = e.Stage == TxActivityStage.PttOn ? at : null, aStart = e.Stage == TxActivityStage.AudioDelivered ? at : null, aEnd = e.Stage == TxActivityStage.AudioDone ? at : null, ended = fin ? at : null;
        string id = e.OpId.ToString("D");
        string table = c != null && c.Frame.Length > 0 ? (c.Kind == TxLogSql.DigiKind ? "tx_digi" : "tx_log")
            : (_db.Query("SELECT 1 FROM tx_digi WHERE op_id=?", id).Count > 0 ? "tx_digi" : "tx_log");          // un hecho sin contexto sigue a su operacion
        _db.Execute(
            "INSERT INTO " + table + "(op_id,origin,kind,description,frame,src,dest,via,ptype,content,freq_mhz,audio_dev,audio_ch,ptt_method,ptt_port,ptt_invert,level_pct,planned_ms,requested_ms,ptt_on_ms,audio_start_ms,audio_end_ms,ended_ms,stage,stage_rank,ptt_result,audio_result,detail,simulated,unknown,updated_ms) " +
            "VALUES(" + string.Join(",", Enumerable.Repeat("?", 31)) + ") " +
            "ON CONFLICT(op_id) DO UPDATE SET " +
            "kind=CASE WHEN excluded.frame<>'' THEN excluded.kind ELSE kind END, description=CASE WHEN excluded.frame<>'' THEN excluded.description ELSE description END, frame=CASE WHEN excluded.frame<>'' THEN excluded.frame ELSE frame END, " +
            "src=CASE WHEN excluded.frame<>'' THEN excluded.src ELSE src END, dest=CASE WHEN excluded.frame<>'' THEN excluded.dest ELSE dest END, via=CASE WHEN excluded.frame<>'' THEN excluded.via ELSE via END, " +
            "ptype=CASE WHEN excluded.frame<>'' THEN excluded.ptype ELSE ptype END, content=CASE WHEN excluded.frame<>'' THEN excluded.content ELSE content END, freq_mhz=COALESCE(excluded.freq_mhz,freq_mhz), " +
            "audio_dev=COALESCE(excluded.audio_dev,audio_dev), audio_ch=COALESCE(excluded.audio_ch,audio_ch), ptt_method=COALESCE(excluded.ptt_method,ptt_method), ptt_port=COALESCE(excluded.ptt_port,ptt_port), ptt_invert=COALESCE(excluded.ptt_invert,ptt_invert), " +
            "level_pct=COALESCE(excluded.level_pct,level_pct), planned_ms=COALESCE(excluded.planned_ms,planned_ms), requested_ms=COALESCE(requested_ms,excluded.requested_ms), ptt_on_ms=COALESCE(ptt_on_ms,excluded.ptt_on_ms), " +
            "audio_start_ms=COALESCE(audio_start_ms,excluded.audio_start_ms), audio_end_ms=COALESCE(audio_end_ms,excluded.audio_end_ms), ended_ms=COALESCE(ended_ms,excluded.ended_ms), " +
            "stage=CASE WHEN excluded.stage_rank>=stage_rank THEN excluded.stage ELSE stage END, detail=CASE WHEN excluded.stage_rank>=stage_rank THEN excluded.detail ELSE detail END, " +
            "ptt_result=COALESCE(excluded.ptt_result,ptt_result), audio_result=COALESCE(excluded.audio_result,audio_result), simulated=MAX(simulated,excluded.simulated), " +
            "stage_rank=MAX(stage_rank,excluded.stage_rank), updated_ms=excluded.updated_ms",
            id, "live", c?.Kind ?? "", c?.Description ?? "", c?.Frame ?? "", c?.Source ?? "", c?.Dest ?? "", c?.Via ?? "", c?.PacketType ?? "", c?.Content ?? "",
            c != null ? c.FrequencyMhz : null, c?.AudioDevice, c?.AudioChannel, c?.PttMethod, c?.PttPort, c != null ? (c.PttInvert ? 1L : 0L) : null, c != null ? c.LevelPercent : null, c != null ? (long)Math.Round(c.PlannedSeconds * 1000) : null,
            req ?? (e.Stage == TxActivityStage.Requested ? at : null), pttOn, aStart, aEnd, ended, stage, rank, e.PttResult, e.AudioResult, Cut(e.Detail ?? "", _o.MaxEventTextLength), (c?.Simulated ?? false) ? 1L : 0L, "", at);
    }

    /// <summary>Operaciones de TX recientes (mas nuevas primero) con filtros opcionales. Solo lectura.</summary>
    public List<TxRow> QueryTx(TxQuery q) { lock (_lk) return TxQueries.Run(_db, q); }
    public TxRow? GetTx(string opId) { lock (_lk) return TxQueries.Get(_db, opId); }

    /// <summary>Incorpora al historial las emisiones MANUALES registradas por versiones anteriores en <c>tx-AAAAMMDD.log</c> (una sola vez, marca en <c>meta</c>; ademas cada operacion lleva un identificador
    /// determinista, de modo que repetir la importacion no duplica nada). Solo se recupera lo que el registro contiene; el resto queda en «desconocido».</summary>
    public TxImportResult ImportLegacyTxLogs(string logsDir, TimeZoneInfo? tz = null)
    {
        lock (_lk)
        {
            if (_db.Query("SELECT value FROM meta WHERE key='tx_import_v1'") is { Count: > 0 }) return new TxImportResult(0, 0, true);
            var ops = TxLegacyLogs.Parse(logsDir, tz ?? TimeZoneInfo.Local); int added = 0;
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var o in ops)
                    added += _db.Execute(
                        "INSERT OR IGNORE INTO tx_log(op_id,origin,kind,description,frame,src,dest,via,ptype,content,requested_ms,ended_ms,stage,stage_rank,ptt_result,audio_result,detail,simulated,unknown,updated_ms) " +
                        "VALUES(?,'historical',?,?,?,?,?,?,?,?,?,?,?,9,?,?,?,0,?,?)", o.OpId, "Manual", "prueba manual supervisada (histórico del registro de texto)", o.Frame, o.Source, o.Dest, o.Via, o.PacketType, o.Content, o.RequestedMs, o.EndedMs, o.Stage,
                        o.PttResult, "no registrado en la versión que realizó la emisión", o.Detail, TxLegacyLogs.UnknownFields, o.EndedMs);
                _db.Execute("INSERT INTO meta(key,value) VALUES('tx_import_v1',?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
                _db.Execute("COMMIT");
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
            return new TxImportResult(ops.Count, added, false);
        }
    }
}

public sealed record TxImportResult(int Found, int Added, bool AlreadyDone);

public static class TxQueries
{
    public static List<TxRow> Run(SqliteDb db, TxQuery q)
    {
        var sql = new StringBuilder("SELECT " + TxLogSql.Cols + " FROM tx_all WHERE 1=1"); var args = new List<object?>();
        if (q.FromMs is long f) { sql.Append(" AND COALESCE(requested_ms,updated_ms)>=?"); args.Add(f); }
        if (q.ToMs is long t) { sql.Append(" AND COALESCE(requested_ms,updated_ms)<?"); args.Add(t); }
        if (!string.IsNullOrEmpty(q.Kind)) { sql.Append(" AND ptype=?"); args.Add(q.Kind); }
        if (q.Digipeat is bool dg) sql.Append(dg ? " AND kind='Digipeat'" : " AND kind<>'Digipeat'");
        if (!string.IsNullOrEmpty(q.Origin)) { sql.Append(" AND origin=?"); args.Add(q.Origin); }
        if (!string.IsNullOrEmpty(q.Result))
            sql.Append(q.Result switch { "completada" => " AND stage='finished'", "cancelada" => " AND stage='cancelled'", "fallida" => " AND stage='failed'", "rechazada" => " AND stage='refused'", "en curso" => " AND stage IN ('requested','started','audio','audio_done')", _ => "" });
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            string pat = "%" + q.Text.Trim().ToUpperInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            sql.Append(" AND (UPPER(src) LIKE ? ESCAPE '\\' OR UPPER(dest) LIKE ? ESCAPE '\\' OR UPPER(content) LIKE ? ESCAPE '\\' OR UPPER(frame) LIKE ? ESCAPE '\\')"); args.AddRange(new object[] { pat, pat, pat, pat });
        }
        sql.Append(" ORDER BY COALESCE(requested_ms,updated_ms) DESC, op_id LIMIT ?"); args.Add((long)Math.Clamp(q.Limit, 1, 1000));
        return db.Query(sql.ToString(), args.ToArray()).Select(TxLogSql.Row).ToList();
    }

    public static TxRow? Get(SqliteDb db, string opId) => db.Query("SELECT " + TxLogSql.Cols + " FROM tx_all WHERE op_id=?", opId).Select(TxLogSql.Row).FirstOrDefault();
}

/// <summary>Reconstruye emisiones manuales a partir de los registros de texto de versiones anteriores (<c>tx-*.log</c>). Una operacion = la linea «Emisión manual iniciada: «trama»» + la linea de resultado que la sigue.
/// Las lineas de autorizacion y de rechazos previos al inicio NO son emisiones. La hora local del registro se convierte a UTC con la zona horaria de la maquina (sin segundos fraccionarios).</summary>
internal static class TxLegacyLogs
{
    public sealed record Op(string OpId, long RequestedMs, long EndedMs, string Frame, string Source, string Dest, string Via, string PacketType, string Content, string Stage, string PttResult, string Detail);

    public const string UnknownFields = "ptt_on_ms,audio_start_ms,audio_end_ms,audio_dev,audio_ch,ptt_method,ptt_port,ptt_invert,level_pct,freq_mhz,audio_result,duracion_exacta(el registro tiene resolucion de 1 s)";

    private static readonly Regex Line = new(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) \[(ok|error)\] Transmit: (.*)$", RegexOptions.Compiled);
    private static readonly Regex Started = new("^Emisión manual iniciada: «(.+?)»", RegexOptions.Compiled);

    public static List<Op> Parse(string logsDir, TimeZoneInfo tz)
    {
        var res = new List<Op>(); if (!Directory.Exists(logsDir)) return res;
        foreach (var f in Directory.GetFiles(logsDir, "tx-*.log").OrderBy(x => x, StringComparer.Ordinal))
        {
            string[] lines; try { lines = File.ReadAllLines(f, Encoding.UTF8); } catch (Exception) { continue; }
            (long ms, string frame)? open = null;
            foreach (var raw in lines)
            {
                var m = Line.Match(raw); if (!m.Success) continue;
                if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) continue;
                long ms = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), tz.GetUtcOffset(local)).ToUnixTimeMilliseconds(); string text = m.Groups[3].Value; bool ok = m.Groups[2].Value == "ok";
                var st = Started.Match(text);
                if (st.Success) { open = (ms, st.Groups[1].Value); continue; }
                if (open == null) continue;
                string stage = text.StartsWith("Emisión completada") ? "finished" : text.StartsWith("ERROR en la emisión") ? "failed" : text.StartsWith("Emisión no realizada") ? "cancelled" : "";
                if (stage.Length == 0) continue;                                              // linea intermedia (p. ej. una autorizacion): se ignora
                var fr = open.Value.frame; int gt = fr.IndexOf('>'), colon = fr.IndexOf(':'); if (gt <= 0 || colon < gt) { open = null; continue; }
                var path = fr.Substring(gt + 1, colon - gt - 1).Split(','); string info = fr.Substring(colon + 1);
                string id = "hist-" + open.Value.ms.ToString(CultureInfo.InvariantCulture) + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fr))).Substring(0, 8).ToLowerInvariant();
                string ptt = stage == "finished" ? "liberado según el controlador del puerto (no es una medición eléctrica)" : "no registrado";
                res.Add(new Op(id, open.Value.ms, ms, fr, fr.Substring(0, gt), path[0], string.Join(",", path.Skip(1)), TxActivityContext.PacketTypeOf(info), info, stage, ptt, text));
                open = null;
            }
        }
        return res;
    }
}

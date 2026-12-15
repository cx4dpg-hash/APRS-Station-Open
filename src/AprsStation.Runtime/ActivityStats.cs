using System.Globalization;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

public enum StatsStep { Day = 0, Week = 1, Month = 2 }

/// <summary>Un periodo de la evolucion (dia, semana desde el lunes o mes, en hora local).</summary>
public sealed record StatsBucket(DateTime Start, long RfPackets, long Stations, long Direct, long Digi, long Unknown, long Gated, long Repeats, long GateDiscards, long DigiDiscards);

/// <summary>Estadisticas de actividad calculadas sobre lo CONSERVADO en la base operativa. <b>Paquete RF</b> = contenido unico oido por radio (varias recepciones de la misma trama cuentan una vez); es «directo» si
/// alguna de sus recepciones lo fue, y si no «por digipeater». <b>Entregado a APRS-IS</b> = escrito en la conexion (no acredita que el servidor lo difundiera). <b>Confirmacion externa</b> = otra evidencia, aparte.</summary>
public sealed record ActivityReport(long? FromMs, long? ToMs, long? OldestRfMs, long? NewestRfMs,
    long RfPackets, long RfReceptions, long RfStations, long Direct, long Digi, long Unknown, long OwnHeard,
    long GateWritten, long GateConfirmed, long GateAlsoOthers, long GateDuplicate, long GateRejected, long GateNotWritten, long GateUndetermined, IReadOnlyList<(string Reason, long N)> GateReasons,
    long TxRf, long TxRfExternal, long TxIs, long Repeats, long RepeatsExternal, long RepeatsNotEmitted, IReadOnlyList<(string Reason, long N)> RepeatReasons,
    long DigiDiscards, IReadOnlyList<(string Reason, long N)> DigiReasons, long RfInvalid, IReadOnlyList<StatsBucket> Evolution);

public static class ActivityStats
{
    private const int TopReasons = 8;

    public static DateTime BucketStart(DateTime local, StatsStep step) => step switch { StatsStep.Month => new DateTime(local.Year, local.Month, 1), StatsStep.Week => local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)), _ => local.Date };

    private sealed class B { public long Rf, Direct, Digi, Unknown, Gated, Repeats, GateDisc, DigiDisc; public HashSet<string> Calls = new(StringComparer.OrdinalIgnoreCase); }

    public static ActivityReport? Compute(string stationDbPath, string ownCall, long? fromMs, long? toMs, StatsStep step)
    {
        try
        {
            if (!File.Exists(stationDbPath)) return null;
            using var db = SqliteDb.Open(stationDbPath, readOnly: true); TxLogSql.View(db);
            long from = fromMs ?? 0, to = toMs ?? long.MaxValue; string own = (ownCall ?? "").Trim().ToUpperInvariant();
            var buckets = new SortedDictionary<DateTime, B>();
            B At(long ms) { var k = BucketStart(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime, step); if (!buckets.TryGetValue(k, out var b)) buckets[k] = b = new B(); return b; }

            // ---- recepcion RF: por paquete unico
            var packets = new Dictionary<long, (long At, string Source, bool Direct, bool Digi)>(); long receptions = 0;
            foreach (var r in db.Query("SELECT r.packet_id,r.at_ms,r.path,p.source FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.medium='RF' AND r.at_ms>=? AND r.at_ms<=? ORDER BY r.at_ms", from, to))
            {
                receptions++; long id = (long)r[0]!, at = (long)r[1]!; var cls = ActivityOrigin.Classify("RF", (string)r[2]!, own);
                if (!packets.TryGetValue(id, out var v)) v = (at, (string)r[3]!, false, false);
                packets[id] = (v.At, v.Source, v.Direct || cls == OriginClass.RfDirect, v.Digi || cls == OriginClass.RfDigi);
            }
            long ownHeard = 0, direct = 0, digi = 0, unknown = 0, heard = 0; var calls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in packets.Values)
            {
                if (string.Equals(v.Source, own, StringComparison.OrdinalIgnoreCase)) { ownHeard++; continue; }          // mis paquetes repetidos por otro: no son estaciones escuchadas
                heard++; calls.Add(v.Source); var b = At(v.At); b.Rf++; b.Calls.Add(v.Source);
                if (v.Direct) { direct++; b.Direct++; } else if (v.Digi) { digi++; b.Digi++; } else { unknown++; b.Unknown++; }
            }

            // ---- reenvio RF → APRS-IS
            long written = 0, dup = 0, rej = 0, notw = 0, und = 0; var gateReasons = new Dictionary<string, long>(); var writtenPackets = new HashSet<long>();
            foreach (var r in db.Query("SELECT stage,reason,rx_ms,packet_id FROM gate_log WHERE rx_ms>=? AND rx_ms<=?", from, to))
            {
                string stage = (string)r[0]!; long at = (long)r[2]!;
                if (stage == "written") { written++; At(at).Gated++; if (r[3] is long pk) writtenPackets.Add(pk); }
                else if (stage == "duplicate") dup++;
                else if (stage == "rejected") { rej++; At(at).GateDisc++; Count(gateReasons, (string)r[1]!); }
                else if (stage == "notwritten") { notw++; At(at).GateDisc++; Count(gateReasons, "no escrito: " + (string)r[1]!); }
                else und++;
            }
            long confirmed = 0, others = 0;
            if (writtenPackets.Count > 0)
            {
                var mine = new HashSet<long>(); var other = new HashSet<long>();
                foreach (var r in db.Query("SELECT packet_id,path FROM receptions WHERE medium='IS' AND at_ms>=? AND at_ms<=?", from, to == long.MaxValue ? to : to + 600_000))
                {
                    long pk = (long)r[0]!; if (!writtenPackets.Contains(pk)) continue; var c = ActivityOrigin.Classify("IS", (string)r[1]!, own);
                    if (c == OriginClass.OwnGateCopy) mine.Add(pk); else if (c == OriginClass.ExternalRf) other.Add(pk);
                }
                confirmed = mine.Count; others = other.Count;
            }

            // ---- transmision propia y retransmisiones
            var tx = db.Query("SELECT " + TxLogSql.Cols + " FROM tx_all WHERE COALESCE(requested_ms,updated_ms)>=? AND COALESCE(requested_ms,updated_ms)<=?", from, to).Select(TxLogSql.Row).ToList();
            long txRf = 0, txExt = 0, rep = 0, repExt = 0, repNot = 0; var repReasons = new Dictionary<string, long>();
            SqliteDb? mon = null; try { var mp = MonitorStore.PathFor(stationDbPath); if (File.Exists(mp)) mon = SqliteDb.Open(mp, readOnly: true); } catch (SqliteException) { mon = null; }
            try
            {
                var obs = new Dictionary<string, List<TxObservation>>(); foreach (var g in tx.Chunk(500)) foreach (var kv in TxTracking.Correlate(db, g, mon)) obs[kv.Key] = kv.Value;
                foreach (var o in tx)
                {
                    bool isRep = o.Kind == "Digipeat", done = o.Stage == "finished", ext = obs.TryGetValue(o.OpId, out var l) && l.Any(x => x.External);
                    if (isRep)
                    {
                        if (done) { rep++; At(o.RequestedMs ?? o.UpdatedMs).Repeats++; if (ext) repExt++; }
                        else if (o.IsFinal) { repNot++; Count(repReasons, o.Detail.Length > 0 ? o.Detail : o.Stage); }
                    }
                    else if (done) { txRf++; if (ext) txExt++; }
                }
            }
            finally { mon?.Dispose(); }
            long txIs = db.ScalarLong("SELECT COUNT(*) FROM events WHERE kind='TxIs' AND at_ms>=? AND at_ms<=?", from, to) ?? 0;

            // ---- descartes del digipeater (eventos)
            long digiDisc = 0; var digiReasons = new Dictionary<string, long>();
            foreach (var r in db.Query("SELECT at_ms,detail FROM events WHERE kind='Digi' AND at_ms>=? AND at_ms<=?", from, to))
            {
                string d = (string)r[1]!; if (d.StartsWith("REPITE", StringComparison.Ordinal)) continue;
                digiDisc++; At((long)r[0]!).DigiDisc++; int cut = d.IndexOf(" · ", StringComparison.Ordinal), m = d.IndexOf("motivo: ", StringComparison.Ordinal);
                Count(digiReasons, (cut > 0 ? d.Substring(0, cut) : "DESCARTA") + (m >= 0 ? ": " + d.Substring(m + 8) : ""));
            }
            long invalid = db.ScalarLong("SELECT COALESCE(SUM(value),0) FROM stats WHERE key='rx_rf_invalid' AND day>=? AND day<=?", StationStore.Day(from), to == long.MaxValue ? "9999-12-31" : StationStore.Day(to)) ?? 0;
            var span = db.Query("SELECT MIN(at_ms),MAX(at_ms) FROM receptions WHERE medium='RF'");

            return new ActivityReport(fromMs, toMs, span.Count > 0 ? span[0][0] as long? : null, span.Count > 0 ? span[0][1] as long? : null,
                heard, receptions, calls.Count, direct, digi, unknown, ownHeard,
                written, confirmed, others, dup, rej, notw, und, Top(gateReasons),
                txRf, txExt, txIs, rep, repExt, repNot, Top(repReasons),
                digiDisc, Top(digiReasons), invalid,
                buckets.Select(k => new StatsBucket(k.Key, k.Value.Rf, k.Value.Calls.Count, k.Value.Direct, k.Value.Digi, k.Value.Unknown, k.Value.Gated, k.Value.Repeats, k.Value.GateDisc, k.Value.DigiDisc)).ToList());
        }
        catch (SqliteException) { return null; }
    }

    /// <summary>Origenes observados de cada estacion desde <paramref name="sinceMs"/> (la misma definicion que el Registro): lo usa el filtro de origen del mapa.</summary>
    public static Dictionary<string, HashSet<(string Medium, OriginClass Class)>>? StationOrigins(string stationDbPath, string ownCall, long sinceMs)
    {
        try
        {
            if (!File.Exists(stationDbPath)) return null; using var db = SqliteDb.Open(stationDbPath, readOnly: true);
            var d = new Dictionary<string, HashSet<(string, OriginClass)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in db.Query("SELECT p.source,r.medium,r.path FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.at_ms>=?", sinceMs))
            {
                string call = (string)r[0]!, medium = (string)r[1]!; if (!d.TryGetValue(call, out var set)) d[call] = set = new();
                set.Add((medium, ActivityOrigin.Classify(medium, (string)r[2]!, ownCall)));
            }
            return d;
        }
        catch (SqliteException) { return null; }
    }

    private static void Count(Dictionary<string, long> d, string key) { key = key.Length > 140 ? key.Substring(0, 140) : key.Length == 0 ? "(sin motivo registrado)" : key; d[key] = d.GetValueOrDefault(key) + 1; }
    private static IReadOnlyList<(string, long)> Top(Dictionary<string, long> d)
    {
        var l = d.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, x.Value)).ToList();
        if (l.Count <= TopReasons) return l;
        var top = l.Take(TopReasons).ToList(); top.Add(("otros " + (l.Count - TopReasons) + " motivos", l.Skip(TopReasons).Sum(x => x.Value))); return top;
    }

    public static string StepText(StatsStep s) => s switch { StatsStep.Week => "Semana", StatsStep.Month => "Mes", _ => "Día" };
    public static string BucketText(DateTime d, StatsStep s) => s switch { StatsStep.Month => d.ToString("MM/yyyy", CultureInfo.InvariantCulture), StatsStep.Week => "semana del " + d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), _ => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) };
}

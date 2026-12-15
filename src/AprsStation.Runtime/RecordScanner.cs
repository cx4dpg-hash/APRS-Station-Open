using System.Text;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

/// <summary>Indicativo propio completo y posicion CONFIGURADA ahora en el perfil (null si la estacion no es fija).</summary>
public sealed record OwnStationRef(string Call, double? Lat, double? Lon);

/// <summary>Donde estaba ESTA estacion en un momento dado, con la mejor evidencia: 1) una posicion que ella misma transmitio a menos de 30 min; 2) varias posiciones transmitidas coherentes; 3) la posicion configurada
/// ahora en el perfil, rotulada como referencia posterior: no se presenta como la que tenia entonces.</summary>
public sealed class OwnPositions
{
    private const long NearMs = 30 * 60_000L;
    private readonly List<(long At, double Lat, double Lon)> _sent = new(); private readonly OwnStationRef _own; private readonly long _nowMs; private readonly bool _coherent;

    public OwnPositions(SqliteDb db, OwnStationRef own, long nowMs)
    {
        _own = own; _nowMs = nowMs; if (own.Call.Length == 0) return;
        void Add(long at, string frame)
        {
            int gt = frame.IndexOf('>'), co = frame.IndexOf(':'); if (gt <= 0 || co < gt || !string.Equals(frame.Substring(0, gt), own.Call, StringComparison.OrdinalIgnoreCase)) return;
            string dest = frame.Substring(gt + 1, co - gt - 1).Split(',')[0], info = frame.Substring(co + 1); if (info.Length == 0 || info[0] is ';' or ')' or '}') return;
            var p = AprsPositionParser.Parse(dest, info); if (p != null && p.Ambiguity == 0 && p.ObjectName == null && ReceiverFix.Valid(p.Latitude, p.Longitude)) _sent.Add((at, p.Latitude, p.Longitude));
        }
        foreach (var r in db.Query("SELECT COALESCE(requested_ms,updated_ms),frame FROM tx_all WHERE kind<>'Digipeat' AND stage='finished' AND upper(src)=? ORDER BY 1 DESC LIMIT 4000", own.Call.ToUpperInvariant())) Add((long)r[0]!, (string)r[1]!);
        foreach (var r in db.Query("SELECT at_ms,substr(detail,instr(detail,'|')+1) FROM events WHERE kind='TxIs' ORDER BY at_ms DESC LIMIT 4000")) Add((long)r[0]!, (string)r[1]!);
        _coherent = _sent.Count >= 2 && _sent.All(s => ReceiverFix.DistanceM(s.Lat, s.Lon, _sent[0].Lat, _sent[0].Lon) < 300);
    }

    public ReceiverFix? At(long atMs)
    {
        (long At, double Lat, double Lon)? best = null;
        foreach (var s in _sent) if (Math.Abs(s.At - atMs) <= NearMs && (best == null || Math.Abs(s.At - atMs) < Math.Abs(best.Value.At - atMs))) best = s;
        if (best is { } b) return new ReceiverFix(b.Lat, b.Lon, ReceiverFix.Historical, b.At, "posición que transmitió esta estación a menos de 30 min");
        bool profile = _own.Lat.HasValue && _own.Lon.HasValue && ReceiverFix.Valid(_own.Lat.Value, _own.Lon.Value);
        if (_coherent && (!profile || ReceiverFix.DistanceM(_own.Lat!.Value, _own.Lon!.Value, _sent[0].Lat, _sent[0].Lon) < 300)) return new ReceiverFix(_sent[0].Lat, _sent[0].Lon, ReceiverFix.Approximate, _sent[0].At, "posiciones coherentes transmitidas por esta estación");
        return profile ? new ReceiverFix(_own.Lat!.Value, _own.Lon!.Value, ReceiverFix.After, _nowMs, "posición configurada AHORA en el perfil, no registrada en ese momento") : null;
    }
}

/// <summary>Actualiza <c>records.db</c> a partir de lo que hay en <c>station.db</c> (solo lectura) desde la ultima vez. RX: recepciones RF propias cuyo paquete trae SU posicion. TX: receptores que la evidencia de una
/// emision propia nombra (iGate ajeno por APRS-IS, o digipeater de la ruta, o repeticion oida por radio), con la posicion de ese receptor que resuelva <see cref="ReceiverResolver"/>. Sin posicion no hay distancia.</summary>
public static class RecordScanner
{
    private static readonly object Gate = new();
    public sealed record ScanResult(bool Ok, string Detail, int Rx, int Tx);

    public static ScanResult Scan(string stationDbPath, OwnStationRef own, DateTimeOffset? now = null)
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(stationDbPath) || own.Call.Length == 0) return new(false, "sin historial o sin indicativo propio", 0, 0);
                long nowMs = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
                using var db = SqliteDb.Open(stationDbPath, readOnly: true); TxLogSql.View(db);
                using var store = new RecordStore(RecordStore.PathFor(stationDbPath));
                var mine = new OwnPositions(db, own, nowMs); int rx, tx;
                store.Begin();
                try { rx = ScanRx(db, store, own, mine); tx = ScanTx(db, store, stationDbPath, own, mine); store.Commit(); }
                catch { store.Rollback(); throw; }
                return new(true, "", rx, tx);
            }
            catch (SqliteException e) { return new(false, e.Message, 0, 0); }
            catch (IOException e) { return new(false, e.Message, 0, 0); }
        }
    }

    private static int ScanRx(SqliteDb db, RecordStore store, OwnStationRef own, OwnPositions mine)
    {
        long mark = store.Mark("rx_id"), max = db.ScalarLong("SELECT COALESCE(MAX(id),0) FROM receptions") ?? 0; if (max < mark) mark = 0;          // base restaurada o nueva
        int n = 0;
        while (true)
        {
            var rows = db.Query("SELECT r.id,r.at_ms,r.path,p.source,p.dest,p.info FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.medium='RF' AND r.id>? ORDER BY r.id LIMIT 4000", mark);
            foreach (var r in rows)
            {
                mark = (long)r[0]!; long at = (long)r[1]!; string path = (string)r[2]!, src = (string)r[3]!, dest = (string)r[4]!, info = Encoding.Latin1.GetString((byte[])r[5]!);
                if (string.Equals(src, own.Call, StringComparison.OrdinalIgnoreCase) || info.Length == 0 || info[0] is ';' or ')' or '}') continue;          // objetos y terceros: su posicion no es la del emisor
                var cls = ActivityOrigin.Classify("RF", path, own.Call); if (cls is not (OriginClass.RfDirect or OriginClass.RfDigi)) continue;
                var p = AprsPositionParser.Parse(dest, info); if (p == null || p.Ambiguity > 0 || p.ObjectName != null || !ReceiverFix.Valid(p.Latitude, p.Longitude)) continue;
                var me = mine.At(at); if (me == null) continue;
                double km = ReceiverFix.DistanceM(me.Lat, me.Lon, p.Latitude, p.Longitude) / 1000.0;
                store.Offer(new CoverageRecord(cls == OriginClass.RfDirect ? CoverageRecord.RxDirect : CoverageRecord.RxDigi, src.ToUpperInvariant(), km, at, p.Latitude, p.Longitude, ReceiverFix.Historical, at, "posición del propio paquete recibido",
                    me.Lat, me.Lon, me.Kind, me.AtMs, me.Source, src + ">" + dest + (path.Length > 0 ? "," + path : "") + ":" + info, "recibido por RF en esta estación", at, at)); n++;
            }
            if (rows.Count < 4000) break;
        }
        store.SetMark("rx_id", mark); return n;
    }

    /// <summary>Receptores que UNA observacion de una emision propia nombra, y si cada uno la recibio directamente.</summary>
    public static IEnumerable<(string Call, bool Direct, string Evidence)> ReceiversOf(TxObservation o, bool repeat)
    {
        if (!o.External) yield break;
        if (o.ByRadio && repeat) { yield return (o.Igate.ToUpperInvariant(), true, "oí por radio su repetición inmediatamente después de la mía"); yield break; }
        if (o.ByRadio)      // emision propia oida de vuelta: solo el primer salto de la ruta me recibio directamente; los siguientes la recibieron de otro digipeater
        {
            var used = RfRoute.Parse(o.KnownPath).Hops;
            for (int k = 0; k < used.Count; k++) if (used[k].Call is { } c && !TxObservation.SameStation(c, o.Own))
                yield return (c, k == 0, (k == 0 ? "primer digipeater de la copia oída por radio, ruta «" : "digipeater posterior en la copia oída por radio, ruta «") + o.KnownPath + "»");
            yield break;
        }
        var route = RfRoute.Parse(o.KnownPath); var hops = route.Hops.ToList();
        if (repeat) { int i = hops.FindIndex(h => h.Call != null && TxObservation.SameStation(h.Call, o.Own)); if (i < 0) yield break; hops = hops.Skip(i + 1).ToList(); }
        if (hops.Count > 0 && hops[0].Call is { } first && !TxObservation.SameStation(first, o.Own)) yield return (first, true, "primer digipeater de la ruta «" + o.KnownPath + "» (copia vista en APRS-IS)");
        yield return (o.Igate.ToUpperInvariant(), hops.Count == 0, "iGate «" + o.QConstruct + "» en APRS-IS" + (o.Via.Length > 0 ? " (" + o.Via + ")" : "") + (hops.Count == 0 ? ", sin saltos intermedios" : ", ruta «" + o.KnownPath + "»"));
    }

    private static int ScanTx(SqliteDb db, RecordStore store, string stationDbPath, OwnStationRef own, OwnPositions mine)
    {
        long mark = store.Mark("tx_ms"); long from = Math.Max(0, mark - 3_600_000L);          // margen: las copias de APRS-IS llegan despues de la emision
        var rows = db.Query("SELECT " + TxLogSql.Cols + " FROM tx_all WHERE stage='finished' AND COALESCE(requested_ms,updated_ms)>=? ORDER BY COALESCE(requested_ms,updated_ms)", from).Select(TxLogSql.Row).ToList();
        if (rows.Count == 0) return 0;
        SqliteDb? mon = null; try { var mp = MonitorStore.PathFor(stationDbPath); if (File.Exists(mp)) mon = SqliteDb.Open(mp, readOnly: true); } catch (SqliteException) { mon = null; }
        int n = 0;
        try
        {
            using var resolver = new ReceiverResolver(db, MonitorStore.PathFor(stationDbPath));
            foreach (var group in rows.Chunk(500))
            {
                var obs = TxTracking.Correlate(db, group, mon);
                foreach (var op in group)
                {
                    if (!obs.TryGetValue(op.OpId, out var list)) continue; bool repeat = op.Kind == "Digipeat"; long sent = op.PttOnMs ?? op.RequestedMs ?? op.UpdatedMs;
                    var me = mine.At(sent); if (me == null) continue;
                    foreach (var o in list)
                        foreach (var (call, direct, why) in ReceiversOf(o, repeat))
                        {
                            if (string.Equals(call, own.Call, StringComparison.OrdinalIgnoreCase)) continue;
                            var fix = resolver.Resolve(call, o.AtMs); if (fix == null) continue;
                            double km = ReceiverFix.DistanceM(me.Lat, me.Lon, fix.Lat, fix.Lon) / 1000.0;
                            store.Offer(new CoverageRecord(direct ? CoverageRecord.TxDirect : CoverageRecord.TxDigi, call, km, o.AtMs, fix.Lat, fix.Lon, fix.Kind, fix.AtMs, fix.Source,
                                me.Lat, me.Lon, me.Kind, me.AtMs, me.Source, op.Frame, (repeat ? "retransmisión mía · " : "emisión propia · ") + why, o.AtMs, o.AtMs)); n++;
                        }
                }
            }
        }
        finally { mon?.Dispose(); }
        store.SetMark("tx_ms", rows.Max(r => r.RequestedMs ?? r.UpdatedMs)); return n;
    }
}

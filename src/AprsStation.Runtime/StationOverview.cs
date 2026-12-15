using System.Globalization;
using System.Text;
using AprsStation.Core.Logbook;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

/// <summary>Cantidad de recepciones y las observaciones originales de la primera y la ultima.</summary>
public sealed record OvSpan(long Count, RegRow? First, RegRow? Last);
public sealed record OvHop(string Call, long Count, RegRow Last);
/// <summary>Un dato de la estacion tal como lo trae SU observacion mas reciente que lo contiene: la fecha y la fuente salen de <see cref="Row"/>.</summary>
public sealed record OvDatum(RegRow Row, IReadOnlyList<InsightRow> Rows);
/// <summary>Observacion que publico una definicion de telemetria aplicada (PARM, UNIT, EQNS o BITS). <see cref="Later"/>: se publico despues del informe.</summary>
public sealed record OvDefinition(string Kind, RegRow Row, bool Later);
/// <summary>Mensajes entre esta estacion y el indicativo. <see cref="LastRow"/> = observacion original del mas reciente, si se conserva.</summary>
public sealed record OvMessages(long Received, long Sent, long LastMs, bool LastIsIncoming, string LastTransport, RegRow? LastRow);
public sealed record OvQso(long Count, long LastMs, string Medium, RegRow? LastRow);

/// <summary>Ficha integral de UN indicativo con su SSID exacto, sobre el historial local conservado. Solo lectura; nada se completa ni se infiere: lo que no esta queda nulo.</summary>
public sealed record StationOverview(string Call, long? HistoryFromMs, int RetainPacketDays,
    OvSpan Rf, OvSpan Is, OvSpan RfDirect, OvSpan RfDigi, OvSpan RfUnknown, IReadOnlyList<OvHop> Digipeaters,
    OvSpan IsExternal, OvSpan IsDirect, OvSpan IsOwnCopy, OvSpan IsUnknown,
    OvDatum? Position, OvDatum? Status, OvDatum? Telemetry, IReadOnlyList<OvDefinition> Definitions, OvDatum? Weather, OvDatum? Equipment, AprsSymbol Symbol,
    OvMessages? Messages, OvQso? Qso)
{
    public bool IsEmpty => Rf.Count == 0 && Is.Count == 0 && Messages == null && Qso == null;
}

public static partial class RegistryReader
{
    private sealed class Span
    {
        private long _n; private RegRow? _first, _last;
        public void Add(RegRow r) { _n++; _last ??= r; _first = r; }          // las filas llegan de la mas reciente a la mas antigua
        public OvSpan Done() => new(_n, _first, _last);
    }

    private static RegRow RxRow(long id, long at, string medium, string source, string dest, string type, string path, string content)
    {
        bool rf = medium == "RF";
        return new RegRow("rx", id, Convert.ToString(id, CultureInfo.InvariantCulture)!, at, rf ? RegKind.RxRf : RegKind.RxIs, source, dest, type, path, rf ? "RF" : "APRS-IS", "Recibido", 0, content);
    }

    /// <summary>null si la base no se puede leer. El indicativo se compara completo: «QX1HH-1» no incluye «QX1HH» ni «QX1HH-9».</summary>
    public static StationOverview? Overview(string dbPath, string call, string? ownCall)
    {
        call = (call ?? "").Trim().ToUpperInvariant(); string own = (ownCall ?? "").Trim().ToUpperInvariant();
        if (call.Length == 0) return null;
        var ov = WithN(dbPath, db =>
        {
            Span rf = new(), ip = new(), direct = new(), digi = new(), unk = new(), ext = new(), isd = new(), copy = new(), isu = new();
            var hops = new Dictionary<string, (long N, RegRow Last)>(StringComparer.OrdinalIgnoreCase);
            OvDatum? pos = null, status = null, tel = null, equip = null, wx = null; AprsSymbol symbol = AprsSymbol.None;
            var seen = new HashSet<long>();          // el contenido de un paquete se interpreta una sola vez: en su recepcion mas reciente
            foreach (var r in db.Query("SELECT r.id,r.at_ms,r.medium,p.source,p.dest," + TypeSql("p.info") + ",r.path,p.info,p.id FROM packets p JOIN receptions r ON r.packet_id=p.id WHERE p.source=? ORDER BY r.at_ms DESC,r.id DESC", call))
            {
                string medium = (string)r[2]!, path = (string)r[6]!, dest = (string)r[4]!; var info = Encoding.Latin1.GetString((byte[])r[7]!);
                var row = RxRow((long)r[0]!, (long)r[1]!, medium, (string)r[3]!, dest, (string)r[5]!, path, info);
                var cls = ActivityOrigin.Classify(medium, path, own);
                if (medium == "RF")
                {
                    rf.Add(row); (cls == OriginClass.RfDirect ? direct : cls == OriginClass.RfDigi ? digi : unk).Add(row);
                    var route = RfRoute.Parse(path);
                    if (route.Kind != RouteKind.Indeterminate)
                        foreach (var h in route.Hops.Where(h => h.Call != null).Select(h => h.Call!).Distinct(StringComparer.OrdinalIgnoreCase))
                            hops[h] = hops.TryGetValue(h, out var v) ? (v.N + 1, v.Last) : (1, row);
                }
                else { ip.Add(row); (cls == OriginClass.ExternalRf ? ext : cls == OriginClass.IsDirect ? isd : cls == OriginClass.OwnGateCopy ? copy : isu).Add(row); }

                if (!seen.Add((long)r[8]!) || (pos != null && status != null && tel != null && equip != null && wx != null) || info.Length == 0) continue;
                var p = AprsPositionParser.Parse(dest, info);
                if (p?.ObjectName != null || info[0] is ';' or ')' or '}') continue;          // un objeto, item o paquete de terceros no describe al emisor
                var medium2 = medium == "RF" ? PacketMedium.Rf : PacketMedium.Internet;
                if (pos == null && p != null) { pos = new(row, PacketInsight.Content(dest, info, medium2).Where(x => x.Section == "Posición" && x.Key != "Símbolo").ToList()); symbol = AprsSymbol.Of(p.SymbolTable, p.SymbolCode); }
                if (status == null && info[0] == '>') status = new(row, PacketInsight.Content(dest, info, medium2).Where(x => x.Key == "Estado").ToList());
                if (equip == null && MicEInfo.Parse(dest, info) is { Device: not null } m) equip = new(row, new[] { new InsightRow("Equipo", "Equipo", m.Device + " (identificador «" + m.DeviceId + "»)") });
                if (wx == null && AprsWeather.Parse(dest, info) is { HasData: true })        // UNA sola observacion: nada se completa con otras
                {
                    var rows = PacketInsight.Content(dest, info, medium2).Where(x => x.Section == "Meteorología").ToList();
                    if (medium != "RF" && AprsWeather.CwopEntry(path) is { } cwop) rows.Add(new InsightRow("Meteorología", "Red CWOP", AprsWeather.CwopText(cwop), true));
                    wx = new(row, rows);
                }
                if (tel == null && info[0] != ':')
                {
                    bool report = AprsTelemetry.FromInfo(info) != null || AprsTelemetry.FromComment(p?.Comment) != null;
                    var defs = report ? Telemetry(dbPath, call, row.TimeMs).Defs : TelemetryDefinitions.None;
                    var rows = PacketInsight.Content(dest, info, medium2, defs).Where(x => x.Section == "Telemetría" && !x.Technical).ToList();
                    if (rows.Count > 0) tel = new(row, rows);
                }
            }
            var definitions = tel != null && (AprsTelemetry.FromInfo(tel.Row.Content) != null || AprsTelemetry.FromComment(AprsPositionParser.Parse(tel.Row.Dest, tel.Row.Content)?.Comment) != null)
                ? DefinitionRows(db, call, tel.Row.TimeMs) : new List<OvDefinition>();
            long? from = db.ScalarLong("SELECT MIN(at_ms) FROM receptions");
            var o = StoreOptions.FromDataDir(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dbPath)) ?? "");
            return new StationOverview(call, from, o.RetainPacketDays, rf.Done(), ip.Done(), direct.Done(), digi.Done(), unk.Done(),
                hops.Select(h => new OvHop(h.Key, h.Value.N, h.Value.Last)).OrderByDescending(h => h.Count).ThenBy(h => h.Call, StringComparer.Ordinal).ToList(),
                ext.Done(), isd.Done(), copy.Done(), isu.Done(), pos, status, tel, definitions, wx, equip, symbol, MessagesWith(db, call, own), null);
        });
        return ov == null ? null : ov with { Qso = QsoWith(dbPath, call, own) };
    }

    private static List<OvDefinition> DefinitionRows(SqliteDb db, string call, long atMs)
    {
        var l = new List<OvDefinition>(); string head = ":" + call.PadRight(9) + ":";
        foreach (var kind in new[] { "PARM.", "UNIT.", "EQNS.", "BITS." })
        {
            var p = db.Query("SELECT id,first_ms FROM packets WHERE source=? AND substr(CAST(info AS TEXT),1,16)=? ORDER BY (first_ms<=?) DESC, abs(first_ms-?) LIMIT 1", call, head + kind, atMs, atMs);   // la misma eleccion que Telemetry()
            if (p.Count == 0) continue;
            var r = db.Query("SELECT r.id,r.at_ms,r.medium,p.source,p.dest," + TypeSql("p.info") + ",r.path,CAST(p.info AS TEXT) FROM packets p JOIN receptions r ON r.packet_id=p.id WHERE p.id=? ORDER BY r.at_ms,r.id LIMIT 1", p[0][0]);
            if (r.Count > 0) l.Add(new(kind.TrimEnd('.'), RxRow((long)r[0][0]!, (long)r[0][1]!, (string)r[0][2]!, (string)r[0][3]!, (string)r[0][4]!, (string)r[0][5]!, (string)r[0][6]!, (string)r[0][7]!), (long)p[0][1]! > atMs));
        }
        return l;
    }

    private static OvMessages? MessagesWith(SqliteDb db, string call, string own)
    {
        if (string.Equals(call, own, StringComparison.OrdinalIgnoreCase)) return null;
        var n = db.Query("SELECT COALESCE(SUM(direction='IN'),0),COALESCE(SUM(direction='OUT'),0),COUNT(*) FROM messages WHERE peer=?", call);
        if (n.Count == 0 || (long)n[0][2]! == 0) return null;
        var last = db.Query("SELECT rowid,id,direction,text,transport,created_ms,msgno FROM messages WHERE peer=? ORDER BY created_ms DESC,rowid DESC LIMIT 1", call)[0];
        bool incoming = (string)last[2]! == "IN";
        return new OvMessages((long)n[0][0]!, (long)n[0][1]!, (long)last[5]!, incoming, (string)last[4]!,
            MessageRowOf(db, call, own, (long)last[0]!, (string)last[1]!, incoming, (string)last[3]!, (string)last[4]!, (long)last[5]!, last[6] as string));
    }

    /// <summary>La observacion original de un mensaje: la recepcion que lo trajo, el envio por APRS-IS o la transmision RF. null si ya no se conserva: no se sustituye por otra parecida.</summary>
    private static RegRow? MessageRowOf(SqliteDb db, string call, string own, long rowid, string id, bool incoming, string text, string transport, long atMs, string? msgNo)
    {
        const long Window = 600_000;
        string tail = text + (string.IsNullOrEmpty(msgNo) ? "" : "{" + msgNo);
        if (incoming)
        {
            if (own.Length == 0) return null; string head = ":" + own.PadRight(9) + ":" + tail;
            foreach (var r in db.Query("SELECT r.id,r.at_ms,r.medium,p.source,p.dest," + TypeSql("p.info") + ",r.path,CAST(p.info AS TEXT) FROM packets p JOIN receptions r ON r.packet_id=p.id WHERE p.source=? AND r.medium=? AND r.at_ms BETWEEN ? AND ? ORDER BY abs(r.at_ms-?)", call, transport, atMs - Window, atMs + Window, atMs))
                if (((string)r[7]!).StartsWith(head, StringComparison.Ordinal)) return RxRow((long)r[0]!, (long)r[1]!, (string)r[2]!, (string)r[3]!, (string)r[4]!, (string)r[5]!, (string)r[6]!, (string)r[7]!);
            return null;
        }
        if (transport == "IS") return new RegRow("msg", rowid, id, atMs, RegKind.TxIs, own, call, "Mensaje", "", "Local · APRS-IS", "Registrado", 3, text);
        string peerHead = ":" + call.PadRight(9) + ":" + tail;
        var tx = db.Query("SELECT rid,op_id,COALESCE(requested_ms,updated_ms),src,via,content FROM tx_all WHERE kind<>'Digipeat' AND COALESCE(requested_ms,updated_ms) BETWEEN ? AND ? ORDER BY abs(COALESCE(requested_ms,updated_ms)-?)", atMs - Window, atMs + Window, atMs);
        foreach (var x in tx)
            if (((string?)x[5] ?? "").StartsWith(peerHead, StringComparison.Ordinal)) return new RegRow("tx", (long)x[0]!, (string)x[1]!, (long)x[2]!, RegKind.TxRf, (string)x[3]!, call, "Mensaje", (string?)x[4] ?? "", "Local · RF", "Registrado", 3, (string)x[5]!);
        return null;
    }

    private static OvQso? QsoWith(string dbPath, string call, string own)
    {
        try
        {
            var book = LogbookStore.PathFor(dbPath); if (!File.Exists(book)) return null;
            using var db = SqliteDb.Open(book, readOnly: true);                   // solo lectura: abrir el libro por su clase recupera envios y escribe
            long n = db.ScalarLong("SELECT COUNT(*) FROM qso WHERE peer_full=?", call) ?? 0; if (n == 0) return null;
            var q = db.Query("SELECT id,start_ms,mode FROM qso WHERE peer_full=? ORDER BY start_ms DESC,id DESC LIMIT 1", call)[0];
            var m = db.Query("SELECT message_id,direction,text,medium,at_ms,msgno FROM qso_message WHERE qso_id=? ORDER BY at_ms DESC LIMIT 1", q[0]);
            RegRow? row = null; string medium = "";
            if (m.Count > 0)
            {
                medium = (string)m[0][3]!; using var st = Open(dbPath); var k = st.Query("SELECT rowid FROM messages WHERE id=?", m[0][0]);
                row = MessageRowOf(st, call, own, k.Count > 0 ? (long)k[0][0]! : -1, (string)m[0][0]!, (string)m[0][1]! == "IN", (string)m[0][2]!, medium, (long)m[0][4]!, m[0][5] as string);
                if (row?.Src == "msg" && k.Count == 0) row = null;
            }
            return new OvQso(n, (long)q[1]!, medium, row);
        }
        catch (Exception) { return null; }
    }
}

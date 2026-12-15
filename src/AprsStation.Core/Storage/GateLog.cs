using AprsStation.Core.Engine;

namespace AprsStation.Core.Storage;

/// <summary>Una fila de <c>gate_log</c>: el recorrido de UNA recepcion RF por el reenvio RF→APRS-IS. Enlaza con su paquete unico por <see cref="PacketId"/> (null si el paquete no llego a guardarse); no copia su informacion.</summary>
public sealed record GateRow(long Id, long? PacketId, long RfMs, string Source, string Route, GateStage Stage, string Reason, long? QueuedMs, long? WrittenMs, long? EndedMs)
{
    public static GateRow From(GateEntry e) => new(0, null, e.RfMs, e.Source, e.Route, e.Stage, e.Reason, e.QueuedMs, e.WrittenMs, e.EndedMs);
}

/// <summary>Totales persistidos del reenvio en un periodo. <c>Unique</c> = recepciones que no son duplicados; <c>Rf</c> = todas las recepciones evaluadas (unicas + duplicados). Lo que no tiene fila no se cuenta ni se inventa.</summary>
public sealed record GatePersisted(long Evaluated, long Unique, long Duplicates, long Rejected, long Queued, long Written, long NotWritten, long Undetermined);

/// <summary>Consultas de <c>gate_log</c> sobre una conexion ya abierta (las usan el almacen y el lector de solo lectura de la interfaz). Todas con limite duro y por indice (<c>rx_ms</c>, <c>packet_id</c>).</summary>
public static class GateQueries
{
    public const int MaxRows = 2000, MaxPerPacket = 100;
    private const string Cols = "id,packet_id,rx_ms,source,route,stage,reason,queued_ms,written_ms,ended_ms";

    private static GateRow Row(object?[] r) => new((long)r[0]!, r[1] as long?, (long)r[2]!, (string)r[3]!, (string)r[4]!, GateText.Parse((string)r[5]!), (string)r[6]!, r[7] as long?, r[8] as long?, r[9] as long?);

    /// <summary>Las ultimas decisiones que NO son duplicados desde <paramref name="sinceMs"/> (del mas reciente al mas antiguo): el estado de reenvio de cada paquete unico.</summary>
    public static List<GateRow> Recent(SqliteDb db, long sinceMs, int limit)
        => db.Query("SELECT " + Cols + " FROM gate_log WHERE rx_ms>=? AND stage<>'duplicate' ORDER BY rx_ms DESC, id DESC LIMIT ?", sinceMs, Math.Clamp(limit, 1, MaxRows)).Select(Row).ToList();

    /// <summary>Todo lo registrado de un paquete unico (incluidos los duplicados descartados), cronologico.</summary>
    public static List<GateRow> ForPacket(SqliteDb db, long packetId, int limit = MaxPerPacket)
    {
        var l = db.Query("SELECT " + Cols + " FROM gate_log WHERE packet_id=? ORDER BY rx_ms DESC, id DESC LIMIT ?", packetId, Math.Clamp(limit, 1, MaxPerPacket)).Select(Row).ToList(); l.Reverse(); return l;
    }

    public static GatePersisted Totals(SqliteDb db, long sinceMs)
    {
        var d = new Dictionary<string, long>();
        foreach (var r in db.Query("SELECT stage,COUNT(*) FROM gate_log WHERE rx_ms>=? GROUP BY stage", sinceMs)) d[(string)r[0]!] = (long)r[1]!;
        long G(string k) => d.GetValueOrDefault(k);
        long dup = G("duplicate"), uni = G("rejected") + G("queued") + G("written") + G("notwritten") + G("undetermined");
        return new GatePersisted(uni + dup, uni, dup, G("rejected"), G("queued"), G("written"), G("notwritten"), G("undetermined"));
    }
}

using System.Text;
using AprsStation.Core.Reporting;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

/// <summary>Los paquetes que una estacion emitio, leidos de la base (solo lectura), para el locator que PSK Reporter lleva de ella.</summary>
public static class PskStationPackets
{
    public static IReadOnlyList<PskOwnPacket> Read(string dbPath, string call, DateTimeOffset since)
    {
        if (!File.Exists(dbPath)) return Array.Empty<PskOwnPacket>();
        using var db = SqliteDb.Open(dbPath, readOnly: true);
        return db.Query("SELECT last_ms,source,dest,info FROM packets WHERE source=? AND last_ms>=? ORDER BY last_ms DESC LIMIT 2000", call.ToUpperInvariant(), since.ToUnixTimeMilliseconds())
            .Select(r => new PskOwnPacket(DateTimeOffset.FromUnixTimeMilliseconds((long)r[0]!), (string)r[1]!, (string)r[2]!, r[3] is byte[] b ? Encoding.Latin1.GetString(b) : r[3] as string ?? "")).ToList();
    }
}

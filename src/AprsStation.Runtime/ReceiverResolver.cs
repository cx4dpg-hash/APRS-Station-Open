using System.Text;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;

namespace AprsStation.Runtime;

/// <summary>Resuelve la posicion de una estacion receptora (digipeater o iGate) con la MEJOR evidencia local y siempre con su calidad, fecha y procedencia (<see cref="ReceiverFix"/>). Orden:
/// 1) posicion propia del perfil; 2) paquete de posicion de esa estacion a menos de 30 min de la observacion (historica); 3) estacion fija con posiciones coherentes (aproximada); 4) la unica posicion conocida de
/// esa estacion, anterior o posterior a la observacion (referencia); 5) la posicion que obtuvo el monitor de seguimiento (referencia). Solo se usan paquetes de ESA estacion con SSID exacto: otro SSID del mismo
/// indicativo no es la misma estacion y solo se menciona como pista (<see cref="SiblingHint"/>). Si nada lo respalda devuelve null: no se inventan coordenadas.</summary>
public sealed class ReceiverResolver : IDisposable
{
    private const long ContemporaryMs = 30 * 60_000L;
    private readonly SqliteDb _db; private readonly bool _ownsDb; private readonly SqliteDb? _monitor; private readonly Func<string, (double Lat, double Lon)?>? _known;
    private readonly Dictionary<string, ReceiverFix?> _cache = new();

    public ReceiverResolver(SqliteDb stationDb, string? monitorDbPath = null, Func<string, (double Lat, double Lon)?>? known = null, bool ownsDb = false)
    {
        _db = stationDb; _ownsDb = ownsDb; _known = known;
        try { if (!string.IsNullOrEmpty(monitorDbPath) && File.Exists(monitorDbPath)) _monitor = SqliteDb.Open(monitorDbPath, readOnly: true); } catch (Exception) { _monitor = null; }
    }

    /// <summary>Abre la base operativa SOLO para lectura y el monitor junto a ella. null si no hay base legible.</summary>
    public static ReceiverResolver? Open(string stationDbPath, Func<string, (double Lat, double Lon)?>? known = null)
    {
        try { if (!File.Exists(stationDbPath)) return null; return new ReceiverResolver(SqliteDb.Open(stationDbPath, readOnly: true), MonitorStore.PathFor(stationDbPath), known, true); }
        catch (Exception) { return null; }
    }

    private static ReceiverFix? FromPacket(object?[] r, string kind, string source)
    {
        long at = (long)r[2]!; var p = StationTrack.FromPacket(DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime, (string)r[0]!, Encoding.Latin1.GetString((byte[])r[1]!), "db");
        return p != null && ReceiverFix.Valid(p.Lat, p.Lon) ? new ReceiverFix(p.Lat, p.Lon, kind, at, source) : null;
    }

    public ReceiverFix? Resolve(string call, long atMs)
    {
        call = (call ?? "").Trim().ToUpperInvariant(); if (call.Length == 0) return null;
        string key = call + "|" + atMs / 600000; if (_cache.TryGetValue(key, out var hit)) return hit;
        ReceiverFix? res = null;
        try { var k = _known?.Invoke(call); if (k.HasValue && ReceiverFix.Valid(k.Value.Lat, k.Value.Lon)) res = new ReceiverFix(k.Value.Lat, k.Value.Lon, ReceiverFix.Own, atMs, ""); } catch (Exception) { res = null; }
        const string Types = HistoryReader.PositionTypesSql;
        if (res == null)
        {
            var near = _db.Query("SELECT p.dest,p.info,p.first_ms FROM packets p WHERE p.source=? AND p.last_ms>=? AND p.first_ms<=? AND " + Types + " ORDER BY abs(p.first_ms-?) LIMIT 1", call, atMs - ContemporaryMs, atMs + ContemporaryMs, atMs);
            if (near.Count > 0) res = FromPacket(near[0], ReceiverFix.Historical, "historial local (paquete de posición de " + call + ")");
        }
        if (res == null)
        {
            var all = _db.Query("SELECT p.dest,p.info,p.first_ms FROM packets p WHERE p.source=? AND " + Types + " ORDER BY abs(p.first_ms-?) LIMIT 40", call, atMs);
            var pts = new List<ReceiverFix>(); foreach (var r in all) { var f = FromPacket(r, "", ""); if (f != null) pts.Add(f); }
            if (pts.Count >= 2 && pts.All(q => ReceiverFix.DistanceM(pts[0].Lat, pts[0].Lon, q.Lat, q.Lon) < 300)) res = pts[0] with { Kind = ReceiverFix.Approximate, Source = "historial local (" + pts.Count + " paquetes de posición coherentes)" };
            else if (pts.Count == 1) res = pts[0] with { Kind = pts[0].AtMs > atMs ? ReceiverFix.After : ReceiverFix.Before, Source = "historial local (único paquete de posición de " + call + ")" };
        }
        if (res == null && _monitor != null)
        {
            try { var mp = MonitorStore.ReadPosition(_monitor, call); if (mp != null && ReceiverFix.Valid(mp.Lat, mp.Lon)) res = new ReceiverFix(mp.Lat, mp.Lon, mp.AtMs > atMs ? ReceiverFix.After : ReceiverFix.Before, mp.AtMs, "monitor de seguimiento: " + mp.Source); } catch (Exception) { res = null; }
        }
        _cache[key] = res; return res;
    }

    /// <summary>Otros SSID del mismo indicativo base con posicion en el historial (solo nombres): la pista corta que muestra la ficha.</summary>
    public string SiblingCalls(string call)
    {
        call = (call ?? "").Trim().ToUpperInvariant(); int d = call.IndexOf('-'); string b = d > 0 ? call.Substring(0, d) : call; if (b.Length < 3) return "";
        try
        {
            var l = new List<string>();
            foreach (var r in _db.Query("SELECT DISTINCT p.source FROM packets p WHERE p.source LIKE ? AND p.source<>? AND " + HistoryReader.PositionTypesSql + " LIMIT 4", b + "-%", call)) l.Add((string)r[0]!);
            return string.Join(", ", l);
        }
        catch (Exception) { return ""; }
    }

    /// <summary>Pista, NO evidencia: otras estaciones con el mismo indicativo base (otro SSID) que si tienen posicion en el historial. No se usa para dibujar enlaces ni calcular distancias.</summary>
    public string SiblingHint(string call)
    {
        call = (call ?? "").Trim().ToUpperInvariant(); int d = call.IndexOf('-'); string b = d > 0 ? call.Substring(0, d) : call; if (b.Length < 3) return "";
        try
        {
            var found = new List<string>();
            foreach (var r in _db.Query("SELECT DISTINCT p.source FROM packets p WHERE p.source LIKE ? AND p.source<>? LIMIT 6", b + "-%", call))
            {
                string other = (string)r[0]!;
                var q = _db.Query("SELECT p.dest,p.info,p.first_ms FROM packets p WHERE p.source=? AND " + HistoryReader.PositionTypesSql + " ORDER BY p.first_ms DESC LIMIT 1", other);
                if (q.Count > 0) { var f = FromPacket(q[0], "", ""); if (f != null) found.Add(other + " (" + f.Lat.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + ", " + f.Lon.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + " el " + ReceiverFix.DateText(f.AtMs) + ")"); }
            }
            return found.Count == 0 ? "" : "otra estación con el mismo indicativo base tiene posición: " + string.Join("; ", found) + ". No es esta estación: no se usa para enlaces ni distancias.";
        }
        catch (Exception) { return ""; }
    }

    public void Dispose() { try { _monitor?.Dispose(); } catch (Exception) { } if (_ownsDb) { try { _db.Dispose(); } catch (Exception) { } } }
}

using System.Globalization;

namespace AprsStation.Core.Position;

/// <summary>Texto de estado de la fuente de posicion para la interfaz. Solo formatea lo que informa la fuente: no decide nada ni inventa una posicion.
/// Una posicion que no es «actual» (caducada, sin fix, puerto perdido…) NUNCA se presenta como vigente: la ultima conocida se rotula «ultima valida» con su antigüedad.</summary>
public static class PositionText
{
    public sealed record Line(bool Ok, bool Warn, string Text);

    public static Line Describe(string sourceName, PositionResult r, DateTimeOffset now)
    {
        string last = r.LastKnown is { } k ? $" · última válida {Fmt(k.Latitude, k.Longitude)}" + (AgeOf(r, k, now) is { } a ? $" hace {Age(a)}" : "") : "";
        switch (r.State)
        {
            case PositionState.Available:
                var f = r.Fix!; return new Line(true, false, $"{sourceName} · posición válida {Fmt(f.Latitude, f.Longitude)}" + (r.AgeSeconds is double s && sourceName.StartsWith("gps", StringComparison.Ordinal) ? $" · antigüedad {Age(s)}" : "") + (f.Satellites is int n ? $" · {n} sat." : ""));
            case PositionState.Stale: return new Line(false, true, $"{sourceName} · posición caducada (no se publica){last}");
            case PositionState.NoFix: return new Line(false, true, $"{sourceName} · sin fix del receptor (no se publica){last}");
            case PositionState.NoData: return new Line(false, true, $"{sourceName} · puerto abierto, aún sin sentencias NMEA válidas");
            case PositionState.Disconnected: return new Line(false, true, $"{sourceName} · puerto no disponible: {r.Reason}{last}");
            case PositionState.Conflict: return new Line(false, true, $"{sourceName} · {r.Reason}");
            case PositionState.Invalid: return new Line(false, true, $"{sourceName} · datos incoherentes: {r.Reason}{last}");
            default: return new Line(false, false, "Sin fuente de posición: no se publica ninguna posición");
        }
    }

    private static double? AgeOf(PositionResult r, GpsFix k, DateTimeOffset now) => r.AgeSeconds ?? Math.Max(0, (now - k.ReceivedAt).TotalSeconds);
    private static string Fmt(double lat, double lon) => lat.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.00000", CultureInfo.InvariantCulture);
    public static string Age(double seconds) => seconds < 90 ? Math.Max(0, (int)Math.Round(seconds)) + " s" : seconds < 5400 ? (int)Math.Round(seconds / 60) + " min" : (int)Math.Round(seconds / 3600) + " h";
}

using System.Globalization;

namespace AprsStation.Core.Weather;

/// <summary>Region geografica cuadrada (grados) cubierta por un mapa de nubosidad. Se ajusta a una grilla de 2° para que distintos recorridos reutilicen la cache.
/// Depende solo de la zona que se observa, nunca de la forma del recorrido dentro de ella.</summary>
public sealed record WeatherRegion(double LatMin, double LonMin, double Span, int Cells = 512)
{
    public double LatMax => LatMin + Span;
    public double LonMax => LonMin + Span;
    public string Key => string.Format(CultureInfo.InvariantCulture, "{0:+000;-000}{1:+000;-000}s{2:00}c{3}", LatMin, LonMin, Span, Cells);
    public bool Contains(double lat, double lon, double margin = 0) => lat >= LatMin + margin && lat <= LatMax - margin && lon >= LonMin + margin && lon <= LonMax - margin;

    public const double MinSpan = 8, MaxSpan = 16;

    /// <summary>Region para un recorrido: si cabe en 16° se usa una sola (centrada en su extension); si es mayor, una de 8° alrededor de la posicion que se esta viendo.</summary>
    public static WeatherRegion For(IReadOnlyCollection<(double Lat, double Lon)> track, double lat, double lon)
    {
        if (track.Count > 0)
        {
            double a = track.Min(p => p.Lat), b = track.Max(p => p.Lat), c = track.Min(p => p.Lon), d = track.Max(p => p.Lon);
            double need = Math.Max(b - a, d - c) + 3;
            if (need <= MaxSpan) { var r = Around((a + b) / 2, (c + d) / 2, Math.Max(MinSpan, Math.Ceiling(need / 2) * 2)); if (r.Contains(lat, lon, 1)) return r; }
        }
        return Around(lat, lon, MinSpan);
    }

    private static WeatherRegion Around(double lat, double lon, double span)
    {
        double cLat = Math.Round(lat / 2) * 2, cLon = Math.Round(lon / 2) * 2;
        return new WeatherRegion(Math.Clamp(cLat - span / 2, -90, 90 - span), cLon - span / 2, span);
    }
}

/// <summary>Resumen de un mapa derivado, con lo que es observacion, lo que es estimacion y la incertidumbre.</summary>
/// <remarks>Cover, Low, Mid, High: fraccion de la region con nube; NoHeight: nube con altura vecina (estimada); Unknown: sin informacion (ni nube ni cielo despejado); LowQuality: alturas que el proveedor marca dudosas.</remarks>
public sealed record WeatherStats(double Cover, double Low, double Mid, double High, double NoHeight, double LowQuality, int TopP10, int TopP50, int TopP90, int ThicknessMedian, double Unknown = 0);

/// <summary>Un mapa derivado guardado en la cache.</summary>
public sealed record WeatherMap(DateTime SlotUtc, string Satellite, WeatherRegion Region, string File, WeatherStats Stats, long DownloadedBytes, DateTime CreatedUtc);

public enum WeatherState { Ready, Unavailable, Offline, Error }

/// <summary>Resultado de pedir un instante: el mapa o el motivo por el que no hay meteorologia (nunca se inventa).</summary>
public sealed record WeatherResult(DateTime SlotUtc, WeatherState State, WeatherMap? Map, string Reason, bool FromCache);

/// <summary>Satelite GOES-East segun la fecha y su zona de cobertura util.</summary>
public static class GoesCoverage
{
    public static readonly DateTime Goes19From = new(2025, 4, 7, 15, 0, 0, DateTimeKind.Utc);
    public static string Satellite(DateTime utc) => utc >= Goes19From ? "goes19" : "goes16";
    public const double Longitude = -75.0;
    /// <summary>Distancia angular al punto bajo el satelite: mas alla de ~65° la vista es demasiado oblicua.</summary>
    public static bool Covers(double lat, double lon) => Math.Acos(Math.Clamp(Math.Cos(lat * Math.PI / 180) * Math.Cos((lon - Longitude) * Math.PI / 180), -1, 1)) * 180 / Math.PI <= 65;
}

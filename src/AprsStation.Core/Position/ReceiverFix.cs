using System.Globalization;

namespace AprsStation.Core.Position;

/// <summary>Posicion de una estacion RECEPTORA (digipeater, iGate) con su calidad, su fecha y su procedencia. Nada se infiere: <see cref="Kind"/> dice que tan cerca esta de la observacion que se explica.
/// «propia» = posicion del perfil de esta estacion; «historica» = paquete de posicion de esa estacion a menos de 30 min de la observacion (la unica contemporanea comprobada); «aproximada» = estacion fija con posiciones
/// coherentes de otro momento; «anterior» / «posterior» = UNICA posicion conocida, registrada antes / despues de la observacion (referencia: no es la de ese instante).</summary>
public sealed record ReceiverFix(double Lat, double Lon, string Kind, long AtMs, string Source)
{
    public const string Own = "propia", Historical = "historica", Approximate = "aproximada", Before = "anterior", After = "posterior";

    /// <summary>Orden de calidad: una posicion mejor nunca se reemplaza por una peor.</summary>
    public static int Rank(string? kind) => kind switch { Own => 5, Historical => 4, Approximate => 3, Before => 2, After => 1, _ => 0 };

    /// <summary>Solo las posiciones propia e historica corresponden al momento de la observacion; las demas son referencias.</summary>
    public bool IsContemporary => Kind is Own or Historical;

    public static string DateText(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>Texto de la calidad (la primera palabra es la clase: la usan el Visor 3D y las tarjetas). <paramref name="observedMs"/> = hora de la observacion que se explica.</summary>
    public static string Describe(string? kind, long atMs, string? source = null)
    {
        string when = atMs > 0 ? DateText(atMs) : "fecha no registrada", src = string.IsNullOrWhiteSpace(source) ? "" : " · " + source;
        return kind switch
        {
            Own => "acreditada: posición propia del perfil" + src,
            Historical => "acreditada: paquete de posición de esa estación a menos de 30 min de la observación (" + when + ")" + src,
            Approximate => "aproximada: estación fija con posiciones coherentes de otro momento, última " + when + " (no contemporánea)" + src,
            Before => "anterior: única posición conocida, registrada el " + when + ", antes de la observación (referencia, no contemporánea)" + src,
            After => "posterior: única posición conocida, registrada el " + when + ", después de la observación (referencia, no contemporánea)" + src,
            _ => "sin clasificar" + src
        };
    }

    /// <summary>Clase corta para mostrar: historica / aproximada / referencia anterior / referencia posterior.</summary>
    public static string Label(string? kind) => kind switch
    {
        Own or Historical => "histórica", Approximate => "aproximada", Before => "referencia anterior", After => "referencia posterior", _ => "sin posición"
    };

    public static double DistanceM(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371008.8; double p1 = lat1 * Math.PI / 180, p2 = lat2 * Math.PI / 180, dp = p2 - p1, dl = (lon2 - lon1) * Math.PI / 180;
        double a = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    public static bool Valid(double lat, double lon) => !double.IsNaN(lat) && !double.IsNaN(lon) && lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180 && !(lat == 0 && lon == 0);
}

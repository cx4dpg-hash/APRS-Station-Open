using AprsStation.Core.Position;

namespace AprsStation.Core.Reporting;

/// <summary>Un paquete emitido por una estacion, tal como se oyo o se conserva: de aqui sale su locator.</summary>
public sealed record PskOwnPacket(DateTimeOffset At, string Source, string Destination, string Info);

/// <summary>Locator de la estacion ESCUCHADA. Solo sale de posiciones que ella misma emitio (indicativo con SSID exacto como origen): nunca de objetos, items ni paquetes de terceros, y nunca del origen
/// de una trama que ella repitio. Sin una posicion valida y sin ambiguedad no hay locator: se informa vacio.</summary>
public static class PskSenderLocator
{
    /// <summary>Antiguedad maxima de una posicion guardada.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);
    /// <summary>Cifras ocultas admitidas (2 = redondeo al minuto: no cambia de forma apreciable el locator de 6 caracteres).</summary>
    public const int MaxAmbiguity = 2;

    /// <summary>El locator de la posicion que el paquete declara para su propio emisor, o vacio.</summary>
    public static string FromPacket(string destination, string info)
    {
        var p = AprsPositionParser.Parse(destination, info);
        return p == null || p.ObjectName != null || p.Ambiguity > MaxAmbiguity ? "" : PskReceiver.Maidenhead(p.Latitude, p.Longitude);
    }

    /// <summary>El unico locator que dan sus posiciones de las ultimas 24 horas. Si no hay ninguna o no coinciden (se movio), vacio.</summary>
    public static string Resolve(string call, IEnumerable<PskOwnPacket> packets, DateTimeOffset now)
    {
        var who = PskReporterRules.Norm(call); string found = "";
        foreach (var p in packets)
        {
            if (PskReporterRules.Norm(p.Source) != who || now - p.At > MaxAge) continue;
            var l = FromPacket(p.Destination, p.Info); if (l.Length == 0) continue;
            if (found.Length > 0 && found != l) return "";
            found = l;
        }
        return found;
    }
}

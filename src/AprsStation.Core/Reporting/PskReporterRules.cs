using System.Globalization;
using AprsStation.Core.Engine;
using AprsStation.Core.Position;

namespace AprsStation.Core.Reporting;

// PSK Reporter: reglas, limites, codificador y sesion de envio (real o prueba local).
// Alcance aprobado el 03/12/2026 (envio real autorizado el 04/12/2026): docs/07-DESARROLLO/investigaciones.md, «Integracion con PSK Reporter».

/// <summary>Que estacion se informaria como escuchada, o por que no se informa ninguna.</summary>
public sealed record HeardStation(string? Call, bool ViaDigipeater, string Reason);

/// <summary>Decide la estacion ESCUCHADA POR RADIO a partir de una recepcion RF en vivo: la que emitio lo que esta estacion oyo. Nunca atribuye al origen una recepcion repetida.</summary>
public static class PskReporterRules
{
    public static HeardStation Select(RfPacket p, string ownCall)
    {
        HeardStation No(string why) => new(null, false, why);
        string own = Norm(ownCall), source = Norm(p.Source);
        if (own.Length == 0) return No("sin indicativo propio");
        if (p.Origin != "RF" && p.Origin != "KISS") return No("no es una recepción RF en vivo");
        if (p.Meta?.FixBits != null) return No("trama con bits corregidos");
        if (source == own) return No("transmisión propia o copia repetida de ella");
        foreach (var token in p.Path)
        {
            var t = token.TrimEnd('*').Trim().ToUpperInvariant();
            if (t is "TCPIP" or "TCPXX" or "NOGATE" or "RFONLY") return No("la ruta lleva " + t);
        }
        var path = string.Join(",", p.Path);
        var route = RfRoute.Parse(path);
        if (route.Kind == RouteKind.Indeterminate) return No("ruta indeterminada");
        if (PacketInsight.Route(path, PacketMedium.Rf).Any(x => x.Key == "Recorrido inferido")) return No("la ruta tiene saltos solo inferidos");
        bool direct = route.Kind == RouteKind.Direct;
        var heard = direct ? source : route.Hops[route.Hops.Count - 1].Call;
        if (heard == null) return No("el último salto es un alias sin indicativo");
        heard = Norm(heard);
        if (heard == own) return No("retransmisión propia");
        if (!RfRoute.IsStation(heard)) return No("indicativo sin forma de estación");
        return new HeardStation(heard, !direct, direct ? "oída directamente" : "último digipeater identificado");
    }

    internal static string Norm(string? call) => (call ?? "").Trim().TrimEnd('*').ToUpperInvariant();
}

/// <summary>Datos de esta estacion que el protocolo exige. Sin indicativo, posicion fija o frecuencia no hay receptor y no se informa nada.</summary>
public sealed record PskReceiver(string Callsign, string Locator, string Software, uint FrequencyHz)
{
    public static PskReceiver? TryCreate(string? callsign, double? latitude, double? longitude, double? frequencyMhz, string softwareVersion, out string reason)
    {
        var call = PskReporterRules.Norm(callsign);
        if (!RfRoute.IsStation(call)) { reason = "falta un indicativo válido"; return null; }
        if (latitude is not double la || longitude is not double lo || !(la >= -90 && la <= 90) || !(lo >= -180 && lo <= 180) || (la == 0 && lo == 0)) { reason = "falta la posición fija"; return null; }
        if (frequencyMhz is not double f || !(f > 0 && f < 4000)) { reason = "falta la frecuencia configurada"; return null; }
        reason = "";
        return new PskReceiver(call, Maidenhead(la, lo), "APRS Station " + softwareVersion, (uint)Math.Round(f * 1_000_000));
    }

    /// <summary>El receptor de un perfil: indicativo con SSID, posicion FIJA de la propia estacion y la frecuencia configurada (no es una medicion). Con GPS o sin ubicacion no hay receptor.</summary>
    public static PskReceiver? From(Model.Profile p, string softwareVersion, out string reason)
    {
        var l = p.Station.Location; bool fixedPosition = l.Mode == Model.LocationMode.Fixed;
        return TryCreate(p.Station.FullCallsign, fixedPosition ? l.Latitude : null, fixedPosition ? l.Longitude : null, p.Radio.FrequencyMhz > 0 ? p.Radio.FrequencyMhz : null, softwareVersion, out reason);
    }

    /// <summary>Locator Maidenhead de 6 caracteres («GF15vc»).</summary>
    public static string Maidenhead(double latitude, double longitude)
    {
        double x = Math.Clamp(longitude + 180, 0, 359.999999), y = Math.Clamp(latitude + 90, 0, 179.999999);
        return string.Create(CultureInfo.InvariantCulture, $"{(char)('A' + (int)(x / 20))}{(char)('A' + (int)(y / 10))}{(int)(x % 20 / 2)}{(int)(y % 10)}{(char)('a' + (int)(x % 2 * 12))}{(char)('a' + (int)(y % 1 * 24))}");
    }

    /// <summary>Banda para la clave de repeticion: la de aficionado si se conoce; si no, el MHz entero.</summary>
    public static string Band(uint hz) => hz switch { >= 144_000_000 and <= 148_000_000 => "2m", >= 420_000_000 and <= 450_000_000 => "70cm", _ => (hz / 1_000_000).ToString(CultureInfo.InvariantCulture) + " MHz" };
}
